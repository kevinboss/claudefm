# Contributing

How to build claudefm, run the tests and send a change.
To retrain the networks or rebuild the generated files, see [tools/README.md](tools/README.md).
To understand how claudefm works, see [docs/design](docs/design/README.md).

## Prerequisites

- The [.NET 11 SDK](https://dotnet.microsoft.com/download/dotnet/11.0), the version `global.json` pins.
- For `build.sh`: `curl`, `tar` and `xz`, plus `unzip` when building for Windows.
  `build.ps1` uses the `curl.exe` and `tar.exe` shipped with Windows.
- For `dotnet run` and `dotnet test` on Linux: the system FFmpeg 9 shared libraries and PulseAudio or PipeWire.
- Python 3 with `numpy` and `Pillow` for the scripts in `tools/`:
  - `scipy` for the network scripts and `tools/ticker_templates.py`;
  - PyTorch for training;
  - a CUDA GPU for `sqnet.py`, `evalsq.py` and `render_sq.py`;
  - `ffmpeg` and `ffprobe` on `PATH` for scripts that read recordings.
- Scripts that render text (`ascii_templates.py`, `sheet.py`, `docs/demo.py`) expect DejaVu Sans Mono at `/usr/share/fonts/TTF/DejaVuSansMono.ttf`.
- A folder of test recordings for the render test and all model training.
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

## Building and testing

### Building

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

### Unit tests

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
- `wobble`: percentage of crab-coloured cells that change between frames while the video under them stays the same, so the crab's own animation does not count.
- `ghost`: cells per frame next to the drawn crab showing a crab colour outside the crab.
- `halo`: cells per frame where the scene behind the crab fell back to the plain background colour.
- `dropout`: how often a part of the crab, such as a stick or page, drops out and reappears within a second.
  A part that stays away longer, such as a prop the crab puts down, does not count as a dropout.
- `leftover`: cells per frame within 4 cells of the drawn crab that show a character or colour where the video is flat, such as characters kept behind the crab for too long.
  On the boat clips it also counts sea dots the fill continues below the boat, so compare only against the baseline.
- `stale`: percentage of cells in the crab's box where the terminal would still show an older picture, because the renderer skipped a small change (see [Sending only what changed](docs/design/terminal.md#sending-only-what-changed)).
- `ms`: process CPU time per frame, decoding included.

### Options

- `--only NAME`: run only clips whose file name contains `NAME`.
- `--size 58x55`: override the terminal sizes (comma-separated).
- `--update`: write the measured values to `tests/baseline.json`.
  Use this when a change improves the output or when adding a clip or size, and commit `tests/baseline.json` with your change.
- `--sheets DIR`: save 12 frames from the middle of each clip and size as JSON.
  Run `python3 tools/sheet.py DIR --clips CLIPS` to render one PNG contact sheet per clip and size with the source frame first.
- `--dump DIR`: save every frame's samples, cells, crop and crab reading for the [training tools](tools/README.md).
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

## Networks and generated files

The crab network, the character network, the zen loop, the character templates, the ticker font, the icon and the demo GIF are generated by the scripts in `tools/`.
[tools/README.md](tools/README.md) describes how to rebuild each one, with the two networks in [tools/crab](tools/crab/README.md) and [tools/glyphs](tools/glyphs/README.md).

## Repository layout

- `src/`: the player and hidden developer commands.
  [docs/design](docs/design/README.md) explains how its parts fit together.
- `tools/`: template, sheet, clip, stats and icon scripts ([README](tools/README.md)).
  - `tools/glyphs/`: character network labelling and training scripts ([README](tools/glyphs/README.md)).
  - `tools/crab/`: crab reference and network training scripts ([README](tools/crab/README.md)).
- `tests/ClaudeFm.Tests/`: unit tests.
- `tests/baseline.json`: render test baseline.
- `docs/`: [usage](docs/usage.md), [how-to](docs/how-to.md), [design](docs/design/README.md), demo GIF and icons.
- `packaging/linux/`: Linux desktop entry and icon.
- `build.sh`, `build.ps1`: release build scripts.
- `native/`, `dist/`: build outputs (not committed).

## Releases

Publishing a GitHub release runs `.github/workflows/publish.yaml`.
It runs the checks of `ci.yml` first, the unit tests included.
Then it builds self-contained binaries for `linux-x64` (a `.tar.gz`) and `win-x64` (a `.zip` and a standalone `claudefm.exe`), stamped with the version from the release tag.
It attaches those builds and a `SHA256SUMS` file to the release.
Once the builds are attached, `winget.yml` submits the Windows build to winget and `aur.yml` updates the `claudefm-bin` package in the AUR.
The Scoop manifest in the maple bucket picks up the new release by itself.

## Pull requests

Keep each pull request to one topic.
State what it changes on screen, in CPU use or in terminal output.
For changes that affect the picture or rendering, include `claudefm test` output from before and after.
