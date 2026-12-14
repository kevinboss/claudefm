# Tools

The scripts that train claudefm's networks and rebuild its generated files.
They need the Python packages listed under [Prerequisites](../CONTRIBUTING.md#prerequisites).
In the commands below, `CLIPS` stands for the folder of test recordings and `claudefm` for a release build or `dotnet run -c Release --project src --`, as in [CONTRIBUTING.md](../CONTRIBUTING.md).

- [Crab tools](crab/README.md): the crab's reference frames and `src/crab.bin`.
- [Character network tools](glyphs/README.md): the labelled crops and `src/glyphs.bin`.
- [Timing statistics](#timing-statistics): `stats.py` and `record-stats.ps1`.
- [Zen loop](#zen-loop): `src/zen.bin`, made by `claudefm zen`.
- [Character templates and ticker font](#character-templates-and-ticker-font): `ascii_templates.py`, `ticker_templates.py` and `ticker_learn.py`.
- [Icon](#icon): `icon.py`.
- [Demo GIF](#demo-gif): `docs/demo.py`.

`scenes.py` and `sheet.py` belong to the render test and are described in [CONTRIBUTING.md](../CONTRIBUTING.md#render-test).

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

It finds the repeating period in that range and writes one period to `src/zen.bin`.
Pass `-o PATH` to write another file.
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

Value `0` is an empty square.
Values `1` to `P` index the palette.
`ZenLoop.Read` rejects files that violate this layout or have trailing bytes.

## Character templates and ticker font

`src/ascii.json` stores the scene character shapes and `src/ticker.json` stores the title ticker font.

- `python3 tools/ascii_templates.py` renders `src/ascii.json` from DejaVu Sans Mono.
  If you edit `CHARS` in that script, retrain the [character network](glyphs/README.md) afterwards.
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

Without `input`, it records the live stream.
Pass a recording for reproducible output.
With `--loop` it captures 15 seconds after the 4-second skip and keeps the 5 to 10 seconds whose following frame matches the first frame best, so the GIF loops without a visible jump.
It requires `pyte` and `Pillow`, and plays sound while recording.

The current GIF is `boat-rowing.ts` from the maintainer's `CLIPS`, recorded with `--loop`.
