// Copyright (c) 2026 Advanced Micro Devices, Inc. All Rights Reserved.

using UnityEditor;

namespace AMD.Schola.Training.Editor
{
    /// <summary>
    /// Inspector for TrainingServer. Greys out the script settings until Run Script On Play is
    /// ticked and only shows the fields for the chosen script and Python environment, the way
    /// Unreal's EditCondition and EditConditionHides do on the gRPC Gym Connector.
    /// </summary>
    [CustomEditor(typeof(TrainingServer))]
    public sealed class TrainingServerEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();

            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Environment"));
            EditorGUILayout.PropertyField(
                serializedObject.FindProperty("m_MultiAgentEnvironment")
            );
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Port"));
            EditorGUILayout.PropertyField(serializedObject.FindProperty("m_RequestTimeoutSeconds"));

            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Script Settings", EditorStyles.boldLabel);

            var runScript = serializedObject.FindProperty("m_RunScriptOnPlay");
            EditorGUILayout.PropertyField(runScript);

            using (new EditorGUI.DisabledScope(!runScript.boolValue))
            using (new EditorGUI.IndentLevelScope())
            {
                TrainingScriptSettingsDrawer.Draw(
                    serializedObject.FindProperty("m_ScriptSettings")
                );
            }

            serializedObject.ApplyModifiedProperties();
        }
    }
}
