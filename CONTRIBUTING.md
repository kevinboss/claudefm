# Contributing

How to build claudefm, run the tests and rebuild the generated files: the two networks, the zen loop, the character templates, the icon and the demo GIF.
To understand how claudefm works, see [docs/design](docs/design/README.md).

## Prerequisites

- The [.NET 10 SDK](https://dotnet.microsoft.com/download).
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
- `--dump DIR`: save every frame's samples, cells, crop and crab reading for the training tools below.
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

## Character network

`src/glyphs.bin` is the small network that picks scene characters.
It is distilled from a larger teacher network trained on labelled crops in `CLIPS/glyphs/`, with the teacher saved at `CLIPS/glyphs/teacher.bin`.
All scripts live in `tools/glyphs/`.
To retrain only the small network, jump to step 6 and pass `CLIPS/glyphs/teacher.bin`.

1. Dump the test clips and any extra run clips that crops reference:

   ```bash
   claudefm test --size 120x34 --dump DUMPS
   claudefm test CLIPS/runs --size 120x34 --dump DUMPS
   ```

2. Cut new crops.
   Each is `24x12` cells and shows the enlarged stream frame with cell grid lines and the player's current characters:

   ```bash
   python3 tools/glyphs/crops.py DUMPS CLIPS/glyphs COUNT SEED PREFIX
   ```

3. Label the crops.
   Have an agent correct the player's characters according to `tools/glyphs/correct_prompt.md` and save `<id>_O.txt`.
   Give each agent about five crops at a time, or quality slips.
   Older crops, labelled from scratch, follow `tools/glyphs/label_prompt.md` (`<id>_A.txt`, `<id>_B.txt`, ...).

   Where a crop has corrected labels (`_O.txt` or `_T.txt`), training uses only those.
4. For scratch labels on dark crops, run `autolabel.py`.
   It redraws the dots, dashes and vertical strokes from the pixel shapes and writes a `.auto` file beside each label.
   Training prefers these files:

   ```bash
   python3 tools/glyphs/autolabel.py DUMPS CLIPS/glyphs
   ```

5. Train the teacher network:

   ```bash
   python3 tools/glyphs/train.py DUMPS CLIPS/glyphs teacher.pt [HELD]
   ```

   `HELD` is an optional comma-separated list of crop ids to hold out for validation; without it, an eighth of the crops are held out.
6. Distil the small student network on every frame of the dumps (`teacher.pt` can also be `CLIPS/glyphs/teacher.bin`):

   ```bash
   python3 tools/glyphs/distill.py DUMPS teacher.pt glyphs.pt
   ```

7. Export both networks:

   ```bash
   python3 tools/glyphs/export.py glyphs.pt src/glyphs.bin
   python3 tools/glyphs/export.py teacher.pt CLIPS/glyphs/teacher.bin
   ```

After exporting, run `claudefm test`, inspect the contact sheets and update `tests/baseline.json`.
See [The scene](docs/design/scene.md) for why training uses two networks.

## Crab reference frames

The render test measures how stable the crab is from frame to frame.
To check accuracy against the stream or train `CrabNet`, build the offline reference frames in `CLIPS/crab/` using the tools in `tools/crab/`.
Each JSON file stores the crab's pixel grid and square colours for every frame of a clip.

To rebuild the reference frames:

1. Run `gold.py`:

   ```bash
   python3 tools/crab/gold.py CLIPS CLIPS/crab
   python3 tools/crab/gold.py CLIPS/runs CLIPS/crab/runs
   ```

   When `gold.py` misclassifies a clip, add hand corrections in `tools/crab/corrections/<clip>.json` (for example, excluding background that never belongs to the crab).
   The docstring at the top of `tools/crab/gold.py` documents every correction key.
2. Render check sheets showing the stream, reference squares and grid overlay, and inspect them:

   ```bash
   python3 tools/crab/gold_sheet.py CLIPS CLIPS/crab DIR
   ```

To score the player's drawn crab against the reference frames:

```bash
claudefm test --size 120x34 --dump DUMPS
python3 tools/crab/measure.py DUMPS CLIPS/crab CLIPS
```

Per clip, `measure.py` reports:

- missed and miscoloured squares;
- stray blocks around the crab;
- flicker;
- position offset;
- colour noise on flat areas;
- missing thin parts, such as a fishing line.

Pass `--from-share 0.8` to score only the last 20% of each clip, `--size` for another window size and `--diag` to separate errors from square reading, placement and two-colour cell reduction.

## Crab network

`src/crab.bin` holds the network that decides the squares around the crab, on the grid the rule-based reader finds.
Build the reference frames first.
Training and evaluation scripts (`sqnet.py`, `evalsq.py`, `render_sq.py`) require a CUDA GPU.

1. Sample the stream around the crab on every reference frame:

   ```bash
   python3 tools/crab/squares.py CLIPS CLIPS/crab DATA
   python3 tools/crab/squares.py CLIPS/runs CLIPS/crab/runs DATA/runs
   ```

2. Train the network on the ten test clips and any extra run clips in `DATA/runs/`.
   `--thin 2` weights thin parts double, `--ring` also weights the background squares next to them double, and `--smooth 3` penalises colour noise across flat areas:

   ```bash
   python3 tools/crab/sqnet.py DATA net.pt --s 8 --width 16 --layers 3 \
       --steps 150000 --extra 'DATA/runs/*.npz' --thin 2 --ring --smooth 3
   ```

   Pass `--hold-out` to train on only the first 80% of each clip for quick experiments.
   See the docstring of `tools/crab/sqnet.py` for all flags.

   Train four to six `--seed` values, export each one and keep the one that passes `claudefm test` with the lowest metrics overall.
   Runs with different seeds differ about as much as a change to the training data does, and about every second run breaks one clip in the render test, such as flicker on cycling or a dropped crab on boat-rowing.
   So a single run cannot show whether a change to the data helped.
3. Evaluate the trained network against the reference using the player's own grid, crop and colour hold:

   ```bash
   claudefm test --size 120x34,58x55 --dump DUMPS
   python3 tools/crab/evalsq.py DUMPS CLIPS/crab CLIPS CLIP,CLIP,... \
       --grid reader --crop --thin --net new=net.pt:hold
   ```

   Pass `--size 58x55` for the narrower layout and `--from 480` to score only frames held out by `--hold-out`.
   Three helper tools sit alongside it:

   - `tools/crab/table.py` averages `evalsq.py` output across clips;
   - `tools/crab/render_sq.py` renders side-by-side frame comparisons;
   - `tools/crab/bench.py` benchmarks networks on one CPU thread.
4. Export the network:

   ```bash
   python3 tools/crab/export.py net.pt src/crab.bin
   ```

Then run `claudefm test` and `measure.py` on fresh dumps.
See [The crab](docs/design/crab.md) for what the network handles and where errors remain.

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

## Character templates and ticker font

`src/ascii.json` stores the scene character shapes and `src/ticker.json` stores the title ticker font.

- `python3 tools/ascii_templates.py` renders `src/ascii.json` from DejaVu Sans Mono.
  If you edit `CHARS` in that script, retrain the character network afterwards.
- `python3 tools/ticker_templates.py IBMPlexMono-Medium.ttf` renders `src/ticker.json` from [IBM Plex Mono Medium](https://github.com/google/fonts/tree/main/ofl/ibmplexmono), blurred to match the stream.
- `python3 tools/ticker_learn.py rec.gray "Title  " [...]` refines templates in `src/ticker.json` from real ticker recordings.
  Extract each raw greyscale recording from a 1080p clip with:

  ```bash
  ffmpeg -i rec.ts -vf "fps=10,crop=520:82:1360:28,format=gray" -f rawvideo rec.gray
  ```

  Pass each recording paired with its exact title, including the two spaces between repeats.
  Only characters seen at least three times are updated.

## Icon

The icon is the meditating crab from the first frame of `src/zen.bin` wearing headphones.
`python3 tools/icon.py` generates `src/claudefm.ico` (embedded in the Windows executable), `docs/icon.png`, `docs/icon-512.png`, `docs/social-preview.png` and `packaging/linux/claudefm.png`.
The 16 px icon is hand-drawn in the script.
Pass `--preview DIR` to write every size and a contact sheet to `DIR`.

## Demo GIF

`docs/demo.py` runs the Linux release build (`dist/linux-x64/claudefm`) in a pseudo-terminal and writes `docs/claudefm-demo.gif`.
It captures every frame claudefm draws with its timing, so the GIF matches the terminal.
Run it from the repository root after `./build.sh`:

```bash
python3 docs/demo.py [input] [--out FILE] [--loop]
```

Without `input` it records the live stream; pass a recording for reproducible output.
With `--loop` it captures 15 seconds after the 4-second skip and keeps the 5 to 10 seconds whose following frame matches the first frame best, so the GIF loops without a visible jump.
It requires `pyte` and `Pillow`, and plays sound while recording.

The current GIF is `boat-rowing.ts` from the maintainer's `CLIPS`, recorded with `--loop`.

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
  - `ShadePalette.cs`: the crab's shades that the network's colours snap to.
  - `crab.bin`: crab network weights.
  - `AsciiAnalyzer.cs`: scene analysis and cell selection.
  - `GlyphNet.cs`: scene character network.
  - `glyphs.bin`: character network weights.
  - `SceneRecall.cs`: remembered scenery put back behind the crab.
  - `SceneFill.cs`: scenery repeated behind the crab.
  - `FillHold.cs`: steady characters in the filled area.
  - `CellGrid.cs`: whole-cell shifting during panning.
  - `Par.cs`: single-core and multi-core loop switching.
  - `Pixels.cs`: SIMD pixel helpers.
  - `NowPlaying.cs`: title ticker reader.
  - `TerminalRenderer.cs`: diffed terminal output and corner box.
  - `ScreenCache.cs`: what the terminal shows and which cells to send.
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
  - `claudefm.ico`: Windows application icon.
  - `ClaudeFm.csproj`: .NET project file.
- `tools/`: template, sheet, clip, stats and icon scripts.
  - `tools/glyphs/`: character network labelling and training scripts.
  - `tools/crab/`: crab reference and network training scripts.
- `tests/ClaudeFm.Tests/`: unit tests.
- `tests/baseline.json`: render test baseline.
- `docs/`: [usage](docs/usage.md), [how-to](docs/how-to.md), [design](docs/design/README.md), demo GIF and icons.
- `packaging/linux/`: Linux desktop entry and icon.
- `build.sh`, `build.ps1`: release build scripts.
- `native/`, `dist/`: build outputs (not committed).
