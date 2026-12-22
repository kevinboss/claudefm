# Crab tools

The scripts that build the crab's reference frames and train `src/crab.bin`, the network that decides the squares around the crab.
They need the Python packages and the CUDA GPU listed under [Prerequisites](../../CONTRIBUTING.md#prerequisites).
In the commands below, `CLIPS` stands for the folder of test recordings and `claudefm` for a release build or `dotnet run -c Release --project src --`, as in [CONTRIBUTING.md](../../CONTRIBUTING.md).

## Reference frames

To check the crab's accuracy against the stream or to train `CrabNet`, build the offline reference frames in `CLIPS/crab/`.
The render test alone only measures how stable the crab is from frame to frame.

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

## Network

`src/crab.bin` holds the network that decides the squares around the crab, on the grid the rule-based reader finds.
Build the reference frames first.
Training and evaluation scripts (`sqnet.py`, `evalsq.py`, `render_sq.py`) require a CUDA GPU.

1. Sample the stream around the crab on every reference frame:

   ```bash
   python3 tools/crab/squares.py CLIPS CLIPS/crab DATA
   python3 tools/crab/squares.py CLIPS/runs CLIPS/crab/runs DATA/runs
   ```

2. Train the network on the thirteen test clips and any extra run clips in `DATA/runs/`.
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
See [The crab](../../docs/design/crab.md) for what the network handles and where errors remain.
