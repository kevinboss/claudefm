<h1 align="center">claudefm</h1>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-512BD4?logo=dotnet&logoColor=white" alt=".NET">
</p>

> This project is developed largely by AI agents, directed by a human who sets the goals and makes the decisions.
> A human reviews the changes and checks the results, but does not read every line.

## Install

There are no prebuilt releases yet, so build claudefm from source with the .NET 10 SDK.
On Linux, you also need `curl`, `tar` and `xz`:

```bash
./build.sh
```

On Windows, run `./build.ps1` in PowerShell.
It uses Windows' built-in `curl` and `tar`, so it needs only the .NET 10 SDK.

The build produces a single executable with .NET and FFmpeg bundled inside: `dist/linux-x64/claudefm` on Linux, `dist/win-x64/claudefm.exe` on Windows.
Copy it somewhere on your `PATH`.

## Licence

claudefm is licensed under the [GPL-3.0](LICENSE).
The built executables contain unmodified FFmpeg 9.1 shared libraries from [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds), licensed under the LGPL 2.1 or later.
claudefm loads them at run time so you can replace them; see [docs/usage.md](docs/usage.md#ffmpeg).

## How to contribute

See [CONTRIBUTING.md](CONTRIBUTING.md) to build claudefm, and [docs/design](docs/design/README.md) for how claudefm turns the stream into terminal characters.
