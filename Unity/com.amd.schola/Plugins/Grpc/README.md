# Grpc.Core (Editor-only)

Managed and native libraries for Unity-hosted `GymService` (`GrpcTrainingServer`).
These binaries are tracked in git (see `.gitignore` exceptions); `.meta` files alone are not enough for CI or Package Manager.

| Package | Version |
| --- | --- |
| Google.Protobuf | 3.28.3 |
| Grpc.Core / Grpc.Core.Api | 2.46.6 (last Grpc.Core release) |

Native `grpc_csharp_ext` binaries are enabled for the **Editor** on Windows x64, Linux x64/arm64, and macOS x64. There is no osx-arm64 binary in Grpc.Core 2.46.6; on Apple Silicon run the Unity Editor under **Rosetta**, or use a linux/windows host for `--direct` smoke tests.

Player / IL2CPP support is out of scope for this first drop. The TCP `TrainingServer` path remains the default for demos. `AMD.Schola.Training.Grpc` and `AMD.Schola.Training.Generated` are Editor-only assemblies so player builds do not require these plugins.
