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

5. Train the teacher network:

   ```bash
   python3 tools/glyphs/train.py DUMPS CLIPS/glyphs teacher.pt [HELD]
   ```

   `HELD` is an optional comma-separated list of crop ids to hold out for validation.
   Without it, an eighth of the crops are held out.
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
See [The scene](../../docs/design/scene.md) for why training uses two networks.
