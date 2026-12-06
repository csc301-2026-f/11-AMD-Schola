// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace AMD.Schola
{
    /// <summary>
    /// Agent that defines observation/action spaces from sensors and actuators,
    /// aggregates Observe into a DictPoint, and fans out Act to actuators.
    /// Sensors and actuators are any MonoBehaviour components implementing
    /// <see cref="ISensor"/> or <see cref="IActuator"/>.
    /// </summary>
    public sealed class ScholaAgent : MonoBehaviour, IAgent
    {
        // Unity cannot serialize interface-typed lists. The field names must not change, so
        // scenes saved with the earlier PositionSensor / TranslateActuator lists still load.
        [SerializeField, Tooltip("Components implementing ISensor.")]
        List<MonoBehaviour> m_Sensors = new List<MonoBehaviour>();

        [SerializeField, Tooltip("Components implementing IActuator.")]
        List<MonoBehaviour> m_Actuators = new List<MonoBehaviour>();

        /// <summary>
        /// Assigned sensors in order. Empty or destroyed slots are <c>null</c>.
        /// </summary>
        /// <exception cref="InvalidOperationException">A slot holds a component that is not an <see cref="ISensor"/>.</exception>
        public IReadOnlyList<ISensor> Sensors => Resolve<ISensor>(m_Sensors, nameof(Sensors));

        /// <summary>
        /// Assigned actuators in order. Empty or destroyed slots are <c>null</c>.
        /// </summary>
        /// <exception cref="InvalidOperationException">A slot holds a component that is not an <see cref="IActuator"/>.</exception>
        public IReadOnlyList<IActuator> Actuators =>
            Resolve<IActuator>(m_Actuators, nameof(Actuators));

        /// <exception cref="ArgumentException">A sensor is not a MonoBehaviour.</exception>
        public void SetSensors(IEnumerable<ISensor> sensors)
        {
            m_Sensors = ToComponents(sensors, nameof(sensors));
        }

        /// <exception cref="ArgumentException">An actuator is not a MonoBehaviour.</exception>
        public void SetActuators(IEnumerable<IActuator> actuators)
        {
            m_Actuators = ToComponents(actuators, nameof(actuators));
        }

        /// <summary>
        /// Builds the published observation space from attached sensors (DictSpace of sensor spaces).
        /// </summary>
        public Space Define()
        {
            var dictSpace = new DictSpace();
            foreach (var sensor in Sensors)
            {
                if (sensor == null)
                {
                    continue;
                }

                dictSpace.Spaces[sensor.ObservationKey] = sensor.GetObservationSpace();
            }

            return dictSpace;
        }

        /// <summary>
        /// Builds the published action space from attached actuators (DictSpace of actuator spaces).
        /// Duplicate <see cref="IActuator.ActionKey"/> values warn and last-write-wins.
        /// </summary>
        public Space DefineActionSpace()
        {
            var dictSpace = new DictSpace();
            foreach (var actuator in Actuators)
            {
                if (actuator == null)
                {
                    continue;
                }

                if (dictSpace.Spaces.ContainsKey(actuator.ActionKey))
                {
                    Debug.LogWarning(
                        $"Duplicate action key '{actuator.ActionKey}' on {nameof(ScholaAgent)} '{name}'; later actuator overwrites the earlier action space entry.",
                        this
                    );
                }

                dictSpace.Spaces[actuator.ActionKey] = actuator.GetActionSpace();
            }

            return dictSpace;
        }

        /// <summary>
        /// Collects current observations from attached sensors into a DictPoint.
        /// </summary>
        public Point Observe()
        {
            var dictPoint = new DictPoint();
            foreach (var sensor in Sensors)
            {
                if (sensor == null)
                {
                    continue;
                }

                dictPoint.Points[sensor.ObservationKey] = sensor.CollectObservations();
            }

            return dictPoint;
        }

        /// <summary>
        /// Checks that <paramref name="action"/> is a <see cref="DictPoint"/> whose keys and
        /// payloads match every attached actuator. Does not move anything.
        /// </summary>
        public void ValidateAction(Point action)
        {
            ValidateAction(action, Actuators);
        }

        /// <summary>
        /// Applies a DictPoint action to attached actuators keyed by <see cref="IActuator.ActionKey"/>.
        /// Keys and payloads are checked before any actuator is applied so a bad action leaves the scene unchanged.
        /// </summary>
        public void Act(Point action)
        {
            var actuators = Actuators;
            ValidateAction(action, actuators);

            var dictPoint = (DictPoint)action;
            foreach (var actuator in actuators)
            {
                if (actuator == null)
                {
                    continue;
                }

                actuator.TakeAction(dictPoint.Points[actuator.ActionKey]);
            }
        }

        void OnValidate()
        {
            var error =
                FindTypeError<ISensor>(m_Sensors, nameof(Sensors))
                ?? FindTypeError<IActuator>(m_Actuators, nameof(Actuators));
            if (error != null)
            {
                Debug.LogWarning(error, this);
            }
        }

        void ValidateAction(Point action, IReadOnlyList<IActuator> actuators)
        {
            var dictPoint = RequireDictPoint(action);

            foreach (var actuator in actuators)
            {
                if (actuator == null)
                {
                    continue;
                }

                if (
                    !dictPoint.Points.TryGetValue(actuator.ActionKey, out var nested)
                    || nested == null
                )
                {
                    throw new ArgumentException(
                        $"Missing action key '{actuator.ActionKey}'; expected keys: {FormatExpectedActionKeys(actuators)}.",
                        nameof(action)
                    );
                }
            }

            foreach (var actuator in actuators)
            {
                if (actuator == null)
                {
                    continue;
                }

                actuator.ValidateAction(dictPoint.Points[actuator.ActionKey]);
            }
        }

        List<T> Resolve<T>(List<MonoBehaviour> components, string listName)
            where T : class
        {
            var error = FindTypeError<T>(components, listName);
            if (error != null)
            {
                throw new InvalidOperationException(error);
            }

            var resolved = new List<T>();
            if (components == null)
            {
                return resolved;
            }

            foreach (var component in components)
            {
                // Unity's == also treats destroyed components as null.
                resolved.Add(component == null ? null : (T)(object)component);
            }

            return resolved;
        }

        string FindTypeError<T>(List<MonoBehaviour> components, string listName)
            where T : class
        {
            if (components == null)
            {
                return null;
            }

            foreach (var component in components)
            {
                if (component != null && !(component is T))
                {
                    return $"{nameof(ScholaAgent)} '{name}' {listName} has '{component.name}' ({component.GetType().Name}), which does not implement {typeof(T).Name}.";
                }
            }

            return null;
        }

        static List<MonoBehaviour> ToComponents<T>(IEnumerable<T> items, string paramName)
            where T : class
        {
            if (items == null)
            {
                throw new ArgumentNullException(paramName);
            }

            var components = new List<MonoBehaviour>();
            foreach (var item in items)
            {
                if (item == null)
                {
                    components.Add(null);
                    continue;
                }

                if (!(item is MonoBehaviour component))
                {
                    throw new ArgumentException(
                        $"{typeof(T).Name} {item.GetType().Name} must be a MonoBehaviour so it can be saved on {nameof(ScholaAgent)}.",
                        paramName
                    );
                }

                components.Add(component);
            }

            return components;
        }

        static DictPoint RequireDictPoint(Point action)
        {
            if (action == null)
            {
                throw new ArgumentNullException(nameof(action));
            }

            if (!(action is DictPoint dictPoint))
            {
                throw new ArgumentException(
                    $"Expected {nameof(DictPoint)}, got {action.GetType().Name}.",
                    nameof(action)
                );
            }

            return dictPoint;
        }

        static string FormatExpectedActionKeys(IReadOnlyList<IActuator> actuators)
        {
            var builder = new StringBuilder();
            foreach (var actuator in actuators)
            {
                if (actuator == null)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append(", ");
                }

                builder.Append(actuator.ActionKey);
            }

            return builder.Length > 0 ? builder.ToString() : "(none)";
        }
    }
}
