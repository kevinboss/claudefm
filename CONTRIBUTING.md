# Contributing

How to build claudefm.

## Prerequisites

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- For `build.sh`: `curl`, `tar` and `xz`, plus `unzip` when building for Windows.
  `build.ps1` uses the `curl.exe` and `tar.exe` shipped with Windows.
- For `dotnet run` on Linux: the system FFmpeg 9 shared libraries.

## Building

Run from source during development on Linux:

```bash
dotnet run --project src -- --version
```

Development builds do not bundle FFmpeg and load the system libraries instead.
On Windows, use a release build.

To make a release build, run `./build.sh` on Linux or in Git Bash, or `./build.ps1` in PowerShell.
The first run downloads the FFmpeg 9.1 LGPL shared libraries from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) into `native/`.
The output is a single self-contained executable: `dist/linux-x64/claudefm` or `dist/win-x64/claudefm.exe`.
Pass `--all` to `build.sh` or `-All` to `build.ps1` to build both platforms.

Release builds unpack their libraries on first start (see [FFmpeg](docs/usage.md#ffmpeg)).
Both build scripts delete libraries unpacked by earlier builds.

## Repository layout

- `src/`: the player.
  - `Program.cs`: CLI entry point.
  - `FFmpegLoader.cs`: FFmpeg library loading.
  - `ClaudeFm.csproj`: .NET project file.
- `docs/`: [usage](docs/usage.md) and [how-to](docs/how-to.md).
- `build.sh`, `build.ps1`: release build scripts.
- `native/`, `dist/`: build outputs (not committed).
