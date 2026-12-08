# Correcting the player's characters for crops of an ASCII-art video

Read `tools/glyphs/label_prompt.md` first: it describes the crops (`<id>.png`, 24 x 12 cells of 16 x 32 pixels
with a pink grid), the allowed characters and what each one stands for. This task differs in one way: instead of
labelling from scratch, you correct what the player drew.

## Task

`<id>_player.txt` holds the player's characters for the crop's 12 x 24 cells. For every cell, look at the image
and decide whether the player's character is the best allowed character for what the viewer sees in that cell,
so that the 24 x 12 characters together look like the crop: lines continue as lines, textures keep their rhythm,
empty areas stay empty. Keep it where it is right; replace it where another character fits clearly better.

- Go row by row, cell by cell, through all 12 rows. Look at the cell and its neighbours in the image before
  deciding. Every row needs this check: a row may stay as the player drew it only after you compared each of its
  cells with the image. Leaving rows unchecked makes the label useless, because the network would learn its own
  errors back.
- The player is often wrong in dense areas: rows of the stream's own characters (■ ≡ / < X #) are often drawn as a
  solid run of ■ or #. Look at what the image shows there and pick the characters that reproduce the pattern.
- Typical errors to look for: lines broken into unrelated characters, rows of dashes or dots with gaps or
  wrong characters, zigzags that lose their rhythm, faint strokes drawn as empty, empty paper drawn as a
  character, the wrong slant (/ for \), and a dot drawn at the wrong height (. low, • middle).
- Block characters (▀ ▄ ▌ ▐ ▖ ▗ ▘ ▝ ▙ ▛ ▜ ▟ ▚ ▞ █) stay exactly as they are: those cells are drawn separately. The
  same holds for every cell inside coloured pixel art (the crab, its props, a campfire): keep whatever the player has
  there, even a space, and label only the black, white and grey scenery around it.
- Conventions, so all labels agree: a dot or stroke cut by a row boundary is `.` or `_` in the upper row and `` ` ``
  in the lower row; a big round dot is `o`, a small one `•`, a low one `.`; two dots stacked in one cell are `:`.
  Solid dark background behind light marks is a space; a solid dark object on light paper is `■` or `#`.
- The Write tool strips trailing spaces; pad every line back to 24 characters (for example with a short Python step).
- Only the allowed characters; no letters or digits.
- Take your time: a careful check of every cell matters more than speed.

## Output

For each crop write exactly 12 lines of exactly 24 characters, nothing else, to the output path given in your
task, with the Write tool. Then read the file back and check that every line has exactly 24 characters; fix it
if not.
