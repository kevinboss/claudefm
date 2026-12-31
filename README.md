<p align="center">
  <img src="docs/icon.png" width="128" alt="claudefm icon">
</p>

<h1 align="center">claudefm</h1>

<p align="center">
  Play the Claude FM lofi music stream in your terminal, with the video drawn as coloured pixel art.
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-512BD4?logo=dotnet&logoColor=white" alt=".NET">
  <img src="https://img.shields.io/badge/Claude-D97757?logo=claude&logoColor=white" alt="Claude">
  <a href="https://github.com/kevinboss/maple"><img src="https://img.shields.io/scoop/v/claudefm?bucket=https://github.com/kevinboss/maple" alt="Scoop"></a>
  <a href="https://aur.archlinux.org/packages/claudefm-bin"><img src="https://img.shields.io/aur/version/claudefm-bin?label=AUR" alt="AUR"></a>
  <a href="https://github.com/kevinboss/claudefm/actions/workflows/ci.yml"><img src="https://img.shields.io/github/actions/workflow/status/kevinboss/claudefm/ci.yml?label=CI" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/github/license/kevinboss/claudefm" alt="License"></a>
  <a href="https://github.com/kevinboss/heartbeat"><img src="https://raw.githubusercontent.com/kevinboss/heartbeat/main/badges/kevinboss_claudefm.svg" alt="Heartbeat"></a>
</p>

> I build this project with AI coding tools. I own the design, read selected parts of the implementation, and test every change thoroughly before it ships.

> claudefm is an unofficial fan project, not affiliated with Anthropic or the Claude FM stream.
> The crab artwork belongs to its owners.
> See [THIRD-PARTY.md](THIRD-PARTY.md).

<p align="center">
  <img src="docs/claudefm-demo.gif" alt="claudefm demo">
</p>

A terminal CLI player for the Claude FM lofi stream.
claudefm reads the live YouTube stream and converts each frame into coloured ASCII and ANSI pixel art in your terminal.

## Install

On Arch Linux, install [claudefm-bin](https://aur.archlinux.org/packages/claudefm-bin) from the AUR:

```bash
paru -S claudefm-bin
```

On Windows, install it with Scoop:

```powershell
scoop bucket add maple 'https://github.com/kevinboss/maple.git'
scoop install claudefm
```

Or with winget, once the package is approved in [winget-pkgs](https://github.com/microsoft/winget-pkgs/pull/503035):

```powershell
winget install kevinboss.claudefm
```

On other Linux distributions, download `claudefm-v<version>-linux-x64.tar.gz` from the [releases](https://github.com/kevinboss/claudefm/releases), unpack it and copy `claudefm` somewhere on your `PATH`.
The releases also hold a bare `claudefm.exe` for Windows and `SHA256SUMS` to check the downloads.
Every build is a single executable with .NET and FFmpeg bundled inside.

To run claudefm, you need a truecolor terminal (Windows Terminal or any recent Linux terminal).
On Linux, sound goes through PulseAudio or PipeWire.

## Build from source

You need the .NET 11 SDK.
On Linux, you also need `curl`, `tar` and `xz`:

```bash
./build.sh
```

On Windows, run `./build.ps1` in PowerShell.
It uses Windows' built-in `curl` and `tar`, so it needs only the .NET 11 SDK.

The build writes `dist/linux-x64/claudefm` on Linux and `dist/win-x64/claudefm.exe` on Windows, with the licence files next to it.

## Quick start

```bash
claudefm
```

This starts the Claude FM live stream.
Press `+` or `=` and `-` or `_` to change the volume, `m` to mute, `z` for zen mode and `q` to quit.

To play another YouTube live stream, a local file or an HLS playlist, pass it as the argument:

```bash
claudefm 'https://www.youtube.com/watch?v=<id>'
claudefm music.mp4
```

To use less CPU, lower the frame rate (the default is 15 frames per second):

```bash
claudefm --fps 10
```

See [docs/how-to.md](docs/how-to.md) for guides on SSH, hiding the Windows Terminal title bar, lowering CPU use and swapping FFmpeg libraries.
See [docs/usage.md](docs/usage.md) for every option, key and screen state, and [PRIVACY.md](PRIVACY.md) for how network requests and local files are handled.

## Licence

Copyright (C) 2026 Kevin Boss.
claudefm is licensed under the [GPL-3.0](LICENSE).
The built executables contain unmodified FFmpeg 9.1 shared libraries from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds), licensed under the LGPL 3.0 or later.
claudefm loads them at run time so you can replace them; see [docs/usage.md](docs/usage.md#ffmpeg).
[THIRD-PARTY.md](THIRD-PARTY.md) lists everything claudefm bundles or is built from, including the crab artwork, which is not under the GPL.

## How to contribute

See [CONTRIBUTING.md](CONTRIBUTING.md) to build and test, [tools/README.md](tools/README.md) to retrain the models, and [docs/design](docs/design/README.md) for how claudefm turns the stream into terminal characters.
