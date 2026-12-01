# Grpc.Core (Editor-only)

Managed and native libraries for Unity-hosted `GymService` (`GrpcTrainingServer`), the only training transport.
These binaries are tracked in git (see `.gitignore` exceptions); `.meta` files alone are not enough for CI or Package Manager.

| Package | Version |
| --- | --- |
| Google.Protobuf | 3.28.3 |
| Grpc.Core / Grpc.Core.Api | 2.46.6 (last Grpc.Core release) |

Native `grpc_csharp_ext` binaries are enabled for the **Editor** on Windows x64, Linux x64/arm64, and macOS x64. There is no osx-arm64 binary in Grpc.Core 2.46.6; on Apple Silicon run the Unity Editor under **Rosetta**, or use a linux/windows host for training.

Inside Unity, Grpc.Core loads the native library with `DllImport("grpc_csharp_ext")`, so each file keeps that base name (`libgrpc_csharp_ext.so`, `libgrpc_csharp_ext.dylib`, `grpc_csharp_ext.dll`) rather than the NuGet `.x64` / `.arm64` names. The platform folders and the CPU setting in each `.meta` keep the two Linux builds apart.

Player / IL2CPP support is out of scope for this first drop. `AMD.Schola.Training.Grpc` and `AMD.Schola.Training.Generated` are Editor-only assemblies, so player builds do not require these plugins and do not include a training server.
