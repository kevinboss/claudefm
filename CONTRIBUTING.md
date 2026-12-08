# Contributing

How to build claudefm, run the tests and rebuild the zen loop.
To understand how claudefm works, see [docs/design](docs/design/README.md).

## Prerequisites

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
- For `build.sh`: `curl`, `tar` and `xz`, plus `unzip` when building for Windows.
  `build.ps1` uses the `curl.exe` and `tar.exe` shipped with Windows.
- For `dotnet run` and `dotnet test` on Linux: the system FFmpeg 9 shared libraries and PulseAudio or PipeWire.
- Python 3 with `numpy` and `Pillow` for the scripts in `tools/`:
  - `ffmpeg` on `PATH` for scripts that read recordings.
- Scripts that render text (`sheet.py`) expect DejaVu Sans Mono at `/usr/share/fonts/TTF/DejaVuSansMono.ttf`.
- A folder of test recordings for the render test.
  The maintainer's recordings are not public, because they contain frames of someone else's stream.
  Record your own with `claudefm record` (see [Recording new clips](#recording-new-clips)) and point `CLAUDEFM_CLIPS` at the folder:

```bash
mkdir ../claudefm-clips
claudefm record ../claudefm-clips/loop1.ts
export CLAUDEFM_CLIPS=../claudefm-clips
```

`tests/baseline.json` holds the values for the maintainer's recordings.
With your own, run `claudefm test --update` once before your change to measure a baseline of your own, and leave that change to `tests/baseline.json` out of your commit.

In the commands below, `CLIPS` stands for that folder and `claudefm` for a release build or `dotnet run -c Release --project src --`.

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

## Unit tests

```bash
dotnet test
```

The unit tests need the system FFmpeg 9 shared libraries, because `ResampleTests` loads FFmpeg.
They do not need the private recordings.
They cover the two networks, `ScrollFollow.Resample`, `zen.bin` and panning.

## Render test

The render test runs every recording through the full video pipeline without a terminal or audio output and scores the drawn crab.
Run it before and after changes to the picture:

```bash
dotnet run -c Release --project src -- test
```

Each clip runs at `58x55` and `120x34` cells.
The results are printed next to the values in `tests/baseline.json`, green when better and red when worse.
The run fails when a metric other than `ms` worsens by more than 10%.
`ms` only warns, in yellow, at 30%.

### Metrics

Every metric except `ms` skips the start of each clip:

- `held`: percentage of frames where no crab grid was read (a clip without a crab reports 100).
- `flicker`: percentage of squares around the crab that change from frame to frame.
  Stream animation contributes too, so compare only against baseline.
- `wobble`: percentage of crab-coloured cells that change between frames.
- `ghost`: cells per frame next to the drawn crab showing a crab colour outside the crab.
- `halo`: cells per frame where the scene behind the crab fell back to the plain background colour.
- `dropout`: how often a part of the crab, such as a stick or page, drops out and reappears.
- `ms`: process CPU time per frame, decoding included.

### Options

- `--only NAME`: run only clips whose file name contains `NAME`.
- `--size 58x55`: override the terminal sizes (comma-separated).
- `--update`: write the measured values to `tests/baseline.json`.
  Use this when a change improves the output or when adding a clip or size, and commit `tests/baseline.json` with your change.
- `--sheets DIR`: save 12 frames from the middle of each clip and size as JSON.
  Run `python3 tools/sheet.py DIR --clips CLIPS` to render one PNG contact sheet per clip and size with the source frame first.
- `--dump DIR`: save every frame's samples, cells, crop and crab reading.
  Dumping slows the run, so `ms` is not comparable to baseline.

The command exits with 2 when it cannot run (for example, missing clips or baseline file) and with 1 when a metric regresses, a clip has no baseline entry or a clip fails to decode.

### Recording new clips

`claudefm record FILE.ts` saves 20 seconds of the 1080p video without audio and without re-encoding.
Pass `--seconds N` for another length, `--input` for another stream and `--from-start` to begin at the oldest segment still in the live playlist.

Claude FM plays a loop of a few minutes and switches loops through the day.
To cut four clips from a new loop, record more than one full loop and run `scenes.py`:

```bash
dotnet run --project src -- record long.ts --seconds 210
python3 tools/scenes.py long.ts CLIPS
```

`scenes.py` skips cutting if `CLIPS` already holds a recording of that loop.

## Timing statistics

To diagnose late or dropped frames:

1. Run `claudefm --stats run.csv`.
   It writes rows for every analysed frame (`A`), drawn frame (`D`), one-second summary (`S`) and event (`E`, such as a resize or rate change).
   Comment lines at the top list the columns.
2. Summarise the log with `python3 tools/stats.py run.csv`.
   It prints timing distributions and lists the gaps between drawn frames that are longer than 100 ms, with the events before each.
   `--gap MS` sets the gap length, `--window SECONDS` how far back to look and `--max N` how many gaps to list.

While claudefm runs, press `d` to toggle a live timing line above the box in the corner.

On Windows, `tools\record-stats.ps1` does the same in one step.
It builds claudefm, runs it with `--stats` and any extra arguments you pass, and commits the CSV and a `.txt` file of terminal and system details to the `stats` branch of a git repository of your own.
It uses `claudefm-clips` next to this repository unless you pass `-Clips PATH`, and clones it from `-ClipsUrl URL` when the folder is missing.
The script pushes the branch when the repository has a remote.

## Zen loop

`src/zen.bin` holds the crab animation looped in zen mode.
`claudefm zen` extracts it from `CLIPS/zen/meditate.ts`, a recording of the crab meditating under the tree:

```bash
dotnet run -c Release --project src -- zen CLIPS/zen/meditate.ts --from 2 --seconds 90
```

It finds the repeating period in that range and writes one period to `src/zen.bin`; `-o PATH` writes another file.
Give it a range covering at least two full periods (the meditating crab repeats in under half a minute).
Check the printed summary: it lists the poses, the loop span and the seam difference between the end and the start.

To prepare a new recording, cut it from a longer `claudefm record` clip with `ffmpeg -c copy`.

### File format

`zen.bin` stores a palette followed by run-length encoded frames.
Multi-byte fields are little-endian:

| Field | Size |
| --- | --- |
| `ZEN1` | 4 bytes |
| palette size P (1 to 255) | 1 byte |
| palette (RGB) | 3 bytes per colour |
| width and height in squares, frame count | 2 bytes each |
| frames per second | 1 byte |
| each frame, squares in row order | pairs of run length (1 to 255) and value |

Value `0` is an empty square; `1` to `P` index the palette.
`ZenLoop.Read` rejects files that violate this layout or have trailing bytes.

## Pull requests

Keep each pull request to one topic.
State what it changes on screen, in CPU use or in terminal output.
For changes that affect the picture or rendering, include `claudefm test` output from before and after.

## Repository layout

- `src/`: the player and hidden developer commands.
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
  - `Wall.cs`: light and dark walls, dissolves, fades and stage.
  - `ZenLoop.cs`: zen mode loop loader and renderer.
  - `zen.bin`: embedded zen mode loop.
  - `Stats.cs`: `--stats` CSV logging and the `d` timing line.
  - `VolumeStore.cs`: saved volume file.
  - `WindowPin.cs`: always-on-top and border toggling.
  - `TestCommand.cs`: hidden `test` command.
  - `RenderTest.cs`: render test runner and metrics.
  - `RecordCommand.cs`: hidden `record` command.
  - `ZenCommand.cs`: hidden `zen` command.
  - `ascii.json`: generated scene character templates.
  - `ticker.json`: generated title ticker templates.
  - `ClaudeFm.csproj`: .NET project file.
- `tools/`: sheet, clip and stats scripts.
- `tests/ClaudeFm.Tests/`: unit tests.
- `tests/baseline.json`: render test baseline.
- `docs/`: [usage](docs/usage.md), [how-to](docs/how-to.md) and [design](docs/design/README.md).
- `build.sh`, `build.ps1`: release build scripts.
- `native/`, `dist/`: build outputs (not committed).
