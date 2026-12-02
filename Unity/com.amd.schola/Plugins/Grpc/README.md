# Grpc.Core (Editor-only)

Managed and native libraries for Unity-hosted `GymService` (`GrpcTrainingServer`), the only training transport.
These binaries are tracked in git (see `.gitignore` exceptions); `.meta` files alone are not enough for CI or Package Manager.

| Package | Version |
| --- | --- |
| Google.Protobuf | 3.28.3 |
| Grpc.Core / Grpc.Core.Api | 2.46.6 (last Grpc.Core release) |
| System.Runtime.CompilerServices.Unsafe | 6.0.0 (Google.Protobuf dependency, netstandard2.0) |

Native `grpc_csharp_ext` binaries are enabled for the **Editor** on Windows x64, Linux x64, and macOS x64. There is no osx-arm64 binary in Grpc.Core 2.46.6; on Apple Silicon run the Unity Editor under **Rosetta**, or use a linux/windows host for training.

Inside Unity, Grpc.Core loads the native library with `DllImport("grpc_csharp_ext")`, so each file keeps that base name (`libgrpc_csharp_ext.so`, `libgrpc_csharp_ext.dylib`, `grpc_csharp_ext.dll`) rather than the NuGet `.x64` names. Unity allows only one Editor plugin per name, so add at most one binary per OS (Linux arm64 is left out for that reason).

Player / IL2CPP support is out of scope for this first drop. `AMD.Schola.Training.Grpc` uses the `UNITY_EDITOR` define constraint so it is excluded from players while its `GrpcTrainingServer` MonoBehaviour remains attachable in Editor scenes. An `includePlatforms: ["Editor"]` assembly marks MonoBehaviours as editor scripts and prevents attaching them. `AMD.Schola.Training.Generated` is Editor-only, so player builds do not require these plugins and do not include a training server.

The Unsafe binary comes from the official NuGet `System.Runtime.CompilerServices.Unsafe` 6.0.0 package, `lib/netstandard2.0`, verified against NuGet's SHA512 package hash. Its PluginImporter is enabled only for the Editor, matching the other managed gRPC dependencies. Without it, Unity refuses to load Google.Protobuf and the training assemblies, and Test Runner can silently omit the training tests.
