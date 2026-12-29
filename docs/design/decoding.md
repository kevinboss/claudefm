# Decoding and the view

## Decoding every frame, drawing fewer

Claude FM streams at 30 frames per second, while claudefm draws 15 by default (see [usage](../usage.md#command-line) for `--fps`).
The decoder still has to decode all 30, because most frames in compressed video only store what changed since the one before.

Decoding 1080p video on the CPU keeps it busy all the time.
`MediaDecoder` therefore uses the graphics chip to decode when FFmpeg supports it (see [hardware decoding](../usage.md#hardware-decoding)), and copies only the frames it analyses into main memory.
If hardware decoding keeps failing, it falls back to the CPU for the rest of the session and notes the switch in `--stats`.

## Pixel formats

Hardware and software decoders hand back the same picture in different memory layouts.
claudefm converts both, so the colours and the input of the two neural networks are the same whichever decoder ran.

## A scale set by the crab's pixels

The crab is pixel art.
Shrinking it by an arbitrary factor blurs its edges and makes its pixels shimmer when it moves.
`CrabSpriteReader` measures the size of one crab pixel from the crab itself, and `CrabTracker` scales the view so that one crab pixel is one terminal column.

Once the crab's pixel size is known, claudefm treats a cell as twice as tall as it is wide, so each cell is two crab pixels high.
Each crab pixel is drawn as two quarter blocks side by side, which keeps the crab's proportions right.
Quarter blocks (`▘`, `▝`, `▖`, `▗` and their combinations) divide a terminal cell into a two-by-two grid and exist in almost every terminal font.
Finer block characters such as sextants are missing from many fonts and do not divide a square pixel evenly.

Until it has measured the crab's pixel size, claudefm scales the video so the full width spans a fixed number of columns, adjusted to the shape of the terminal's cells.

## The part of the picture shown

`CrabTracker` selects a cropped view around the crab when the full frame does not fit in the terminal.
At this scale the full frame is wider than most terminals.

`CrabTracker` looks for the crab's coral hue and picks the two-dimensional group of cells with the most matching pixels, so larger props in other colours or smaller patches elsewhere do not pull the view off the crab.

When the view is cropped, it stays still while the crab moves within a small deadzone around the view's centre.
Once the crab leaves that deadzone, the view snaps onto the crab and follows it directly.
When the crab stays near one spot and settles, the deadzone turns back on.

The view holds its current cell position until the crab moves well past halfway to the next cell, so sub-cell jitter in the crab reading does not make the scene twitch.

The view always moves in whole cells.
When it moves, `CellGrid` moves everything remembered about each cell by the same amount, so the scene slides without flickering.
Cells that come in at the edge start fresh.
Three things reset this memory: reaching the edge of the video, resizing the terminal and realigning the grid line described below.

A crab wider than the terminal is cut off at the edges.

## The grid line

The view moves in whole cells counted from a line that follows the crab's own pixel grid.
A crab that stands still then lines up with whole columns and half rows.
If cells were counted from the corner of the frame, the crab would sit a fraction of a cell off.
Rounding to blocks would then shift it and leave a thin strip of background along one side.

The first good crab reading sets the line.
It moves only after a scene cut, and only when the crab's grid is clearly off the old line.
A walking crab therefore never pulls the view by fractions of a cell.
It is drawn at the nearest whole block, like any other moving pixel art.

## Filling the edges

A terminal window rarely has the same shape as the cropped frame.
`EdgeFill` fills the leftover strips at the sides or top and bottom by repeating a narrow band from the outer edge of the picture.
Each row is shifted sideways by a fixed amount that depends only on the row number.
That hides the repeating pattern and does not flicker between frames.
