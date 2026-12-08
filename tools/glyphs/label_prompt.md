# Labelling crops of an ASCII-art video for a terminal renderer

Each crop is an image `<id>.png` in the crops folder (`glyphs/` in the clips repository): an enlarged piece of a video frame
whose scenery is drawn with small text characters (on light paper, or light characters on a dark
background), sometimes with solid dark areas and pixel-art objects.

The image is 384 x 384 pixels and shows a grid of 24 columns x 12 rows of terminal cells, marked
with thin pink lines. Each cell is 16 pixels wide and 32 pixels tall: cell (col, row) covers
x = 16*col .. 16*col+15 and y = 32*row .. 32*row+31. The video's own characters are about 1.7 cells
wide, so they do not line up with the cells.

## Task

For every cell, choose the one character that, drawn in a terminal at that cell's size, best
reproduces what the viewer sees in that cell, so that the 24 x 12 characters together look like the
crop: lines continue as lines, textures keep their rhythm, empty areas stay empty.

Allowed characters, and nothing else: space and

    . , : ; ' ` " - _ = + * ^ ~ / \ | ( ) < > [ ] ! # ░ ▒ ─ ≡ • ■ o X

Letters and digits are not allowed even where the video shows them; draw a digit or letter with the
closest allowed shape (a round one with o, a crossed one with X or #, an upright one with |).

Guidance:
- Empty paper or empty background: space.
- A horizontal stroke through the middle: ─ (long) or - (short); near the bottom: _ ; near the top: ` or ' or ^ or "
- Diagonal strokes: / and \ ; vertical strokes: | ; two horizontal strokes: = ; three: ≡
- Small dot: . (low) or • (middle); small round shape: o ; crossing strokes: X or +
- Dense or very dark cells: # or ■ ; even grey texture: ░ (light) or ▒ (medium)

`<id>_player.txt` holds what the player drew for the same 12 x 24 cells. It is often wrong:
it loses lines and textures. Use it only for orientation.
Exception: wherever it has a block character (any of ▀ ▄ ▌ ▐ ▖ ▗ ▘ ▝ ▙ ▛ ▜ ▟ ▚ ▞ █), keep exactly that
character in that cell; those cells are drawn separately.

Work through every row and every cell carefully, looking at the image. Do not copy the player's
characters; label from the image. Take your time: a careful label of every cell matters more than speed.

## Output

For each crop write exactly 12 lines of exactly 24 characters, nothing else, to the output path
given in your task, with the Write tool. Then read the file back and check that every line has
exactly 24 characters; fix it if not.
