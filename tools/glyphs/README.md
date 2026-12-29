# Character network tools

The scripts that label crops and train `src/glyphs.bin`, the small network that picks scene characters.
They need the Python packages listed under [Prerequisites](../../CONTRIBUTING.md#prerequisites).
In the commands below, `CLIPS` stands for the folder of test recordings and `claudefm` for a release build or `dotnet run -c Release --project src --`, as in [CONTRIBUTING.md](../../CONTRIBUTING.md).

`src/glyphs.bin` is distilled from a larger teacher network trained on labelled crops in `CLIPS/glyphs/`, with the teacher saved at `CLIPS/glyphs/teacher.bin`.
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

5. Train a teacher network for each tier (`quadrants` and `half`):

   ```bash
   python3 tools/glyphs/train.py --tier quadrants DUMPS CLIPS/glyphs teacher.pt [HELD]
   ```

   `HELD` is an optional comma-separated list of crop ids to hold out for validation.
   Without it, an eighth of the crops are held out.
6. Distil a small student network for each tier on every frame of the dumps:

   ```bash
   python3 tools/glyphs/distill.py --tier quadrants DUMPS teacher.pt glyphs.pt
   ```

   `DUMPS` accepts comma-separated folders, and `teacher.pt` can also be an exported `.bin`.

7. Export both student networks (`src/glyphs.bin` and `src/glyphs-half.bin`) and save the `quadrants` teacher:

   ```bash
   python3 tools/glyphs/export.py --tier quadrants glyphs.pt src/glyphs.bin
   python3 tools/glyphs/export.py --tier quadrants teacher.pt CLIPS/glyphs/teacher.bin
   ```

After exporting, run `claudefm test`, inspect the contact sheets and update `tests/baseline.json`.
See [The scene](../../docs/design/scene.md) for why training uses two networks.
