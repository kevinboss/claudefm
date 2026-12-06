# Contributing

How to build claudefm.
To understand how claudefm works, see [docs/design](docs/design/README.md).

## Prerequisites

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- For `build.sh`: `curl`, `tar` and `xz`, plus `unzip` when building for Windows.
  `build.ps1` uses the `curl.exe` and `tar.exe` shipped with Windows.
- For `dotnet run` on Linux: the system FFmpeg 9 shared libraries and PulseAudio or PipeWire.

## Building

Run from source during development on Linux:

```bash
dotnet run --project src -- --fps 10
```

Development builds do not bundle FFmpeg and load the system libraries instead.
On Windows, use a release build.

To make a release build, run `./build.sh` on Linux or in Git Bash, or `./build.ps1` in PowerShell.
The first run downloads the FFmpeg 9.1 LGPL shared libraries from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) into `native/`.
The output is a single self-contained executable: `dist/linux-x64/claudefm` or `dist/win-x64/claudefm.exe`.
Pass `--all` to `build.sh` or `-All` to `build.ps1` to build both platforms.

Release builds unpack their libraries on first start (see [FFmpeg](docs/usage.md#ffmpeg)).
Both build scripts delete libraries unpacked by earlier builds.

## Pull requests

Keep each pull request to one topic.
State what it changes on screen, in CPU use or in terminal output.

## Repository layout

- `src/`: the player.
  - `Program.cs`: CLI entry point.
  - `PlayCommand.cs`: playback options.
  - `Player.cs`: main loop, keys, focus and reconnecting.
  - `StreamSource.cs`: YouTube live stream resolution and HLS selection.
  - `MediaDecoder.cs`: decoding threads and frame pipeline.
  - `FFmpegLoader.cs`: FFmpeg library loading.
  - `FrameQueue.cs`: finished video frame queue.
  - `PacketQueue.cs`: packet read-ahead queue.
  - `AnalysisRate.cs`: adaptive analysed frame rate.
  - `AudioOutput.cs`: PulseAudio and waveOut playback and audio clock.
  - `CrabTracker.cs`: crab tracking and view cropping.
  - `ScrollFollow.cs`: per-row scroll tracking and resampling.
  - `EdgeFill.cs`: margin strip fill.
  - `CrabSprite.cs`: rule-based crab reading and block drawing.
  - `PixelArt.cs`: fallback coloured-cell drawing.
  - `CrabNet.cs`: crab square network.
  - `crab.bin`: crab network weights.
  - `AsciiAnalyzer.cs`: scene analysis and cell selection.
  - `GlyphNet.cs`: scene character network.
  - `glyphs.bin`: character network weights.
  - `SceneMemory.cs`: background memory behind the crab.
  - `CellGrid.cs`: whole-cell shifting during panning.
  - `Par.cs`: single-core and multi-core loop switching.
  - `Pixels.cs`: SIMD pixel helpers.
  - `NowPlaying.cs`: title ticker reader.
  - `TerminalRenderer.cs`: diffed terminal output and corner box.
  - `Wall.cs`: wall, dissolves and stage.
  - `VolumeStore.cs`: saved volume file.
  - `WindowPin.cs`: always-on-top and border toggling.
  - `ascii.json`: generated scene character templates.
  - `ticker.json`: generated title ticker templates.
  - `ClaudeFm.csproj`: .NET project file.
- `docs/`: [usage](docs/usage.md), [how-to](docs/how-to.md) and [design](docs/design/README.md).
- `build.sh`, `build.ps1`: release build scripts.
- `native/`, `dist/`: build outputs (not committed).
