# Grpc.Core (Editor-only)

Managed and native libraries for Unity-hosted `GymService` (`GrpcTrainingServer`).

| Package | Version |
| --- | --- |
| Google.Protobuf | 3.28.3 |
| Grpc.Core / Grpc.Core.Api | 2.46.6 (last Grpc.Core release) |

Native `grpc_csharp_ext` binaries are enabled for the **Editor** on Windows x64, Linux x64/arm64, and macOS x64. There is no osx-arm64 binary in Grpc.Core 2.46.6; on Apple Silicon use Rosetta or wait for a later runtime.

Player / IL2CPP support is out of scope for this first drop. The TCP `TrainingServer` path remains the default for demos.
