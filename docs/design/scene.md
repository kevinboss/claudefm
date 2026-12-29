# The scene

Everything around the crab is black and white: hatching, characters, lines and textures on a light or dark background.
`AsciiAnalyzer` turns each terminal cell of the scene into one character or into quarter blocks.
The crab is handled separately (see [the crab](crab.md)).
Where the crab stands, scene analysis fills in what was behind it.

## Sampling that moves with the scenery

Many Claude FM scenes scroll sideways, for example the ground under the walking crab.
The scenery moves anywhere from a fraction of a pixel to several pixels per frame.
If each cell always looked at the same spot, a fine texture would sit differently inside the cell in every frame, and its characters would keep changing.

`ScrollFollow` moves what each row looks at along with the scrolling scenery.
Characters stay put while the layer moves and shift by one column when the layer has travelled a full cell.
Fewer cells change per frame, so the picture is calmer and less data goes to the terminal.

Layers in the background scroll at different speeds, so `ScrollFollow` measures the speed of each row of cells separately.
It compares the row with how it looked many frames earlier and finds how far it has moved.
Measuring over a long gap keeps a small measuring error from turning into a visible speed error.

A row with little texture, such as empty sky, keeps its last speed.
A row that cannot be measured reliably, such as shimmering water, is treated as standing still.

## Rows that move together

All rows of one layer scroll at the same speed, but each measurement is a little off in its own way.
If every row followed its own measurement, rows of the same layer would drift apart and move by one cell on different frames.
That would tear the textures sideways.

Neighbouring rows with nearly the same speed therefore form a group.
The group moves at the average speed of its rows, so the whole layer steps together.
A row joins after several frames at a steady speed, and leaves when its speed changes.
Sloped ground, where the speed changes from row to row, stays ungrouped.
Very slow groups count as standing still.

## Overlapping layers

When two layers share a row, for example dark grass blades in front of slower stripes, the measurement picks one of them.
It sometimes picks the weaker layer or the crab, which does not move.

To stop a row from breaking away, each row also tries the speeds of nearby groups.
A row that fits no group takes a nearby group's speed if that explains the row almost as well.
A row that already belongs to a group changes group only when the other one fits clearly better for several frames in a row.

## From pixels to samples

claudefm shrinks the frame directly to cell samples, starting each row of cells at its own scroll position.
Every sample row inside one cell row uses the same position so a cell is never sheared.
Converting only these samples to RGB is much cheaper than converting the whole cropped frame.

## Paper and ink

The stream's scenes look like ink on paper.
In claudefm, paper means the brightest background shade and ink means the darkest stroke shade.
`AsciiAnalyzer` takes the paper colour from the brightest few percent of the grey samples and the ink colour from the darkest few percent.
It ignores coloured samples, so a bright crab in a night scene does not change the paper colour.
It also ignores samples under the crab, so a bright prop such as a plane's wing cannot distort the paper colour during a fade.

When a scene fades to flat grey, paper and ink move towards each other.
`AsciiAnalyzer` keeps them a minimum distance apart, so flat grey stays background and does not turn into false strokes.

Paper and ink normally change slowly, so compression noise cannot move them.
They jump to the new values at once when brightness changes sharply, which means a scene cut or a fast fade.

## Scene cuts

When paper or ink jumps, `AsciiAnalyzer` treats the frame as a scene cut.
Fast fades count as cuts too.
A cut makes claudefm forget what it knew about the old scene: the remembered cell state, the background stored behind the crab and the scroll speeds.
The next crab reading also rechecks its grid.

The crab reader keeps its last reading, because a fade mistaken for a cut would otherwise throw it away just when the crab is hardest to find.

## Dark and light scenes

In a light scene, the paper is the background and dark pixels are strokes.
In a dark scene, the ink is the background and bright pixels are strokes.
`AsciiAnalyzer` decides which kind of scene it has from the middle brightness of the grey samples.
It uses two different limits for switching, so a fade through mid-grey does not make it flip back and forth.

## What each cell becomes

A cell becomes empty background when even its strongest stroke is faint.
Otherwise `GlyphNet` classifies the cell from its samples and neighbours as a solid or partial block shape or a character.
Block cells are drawn in one colour when solid or split into two colours with quarter blocks (or half blocks in `half` mode), keeping solid silhouettes and bands sharp while isolated dots stay characters.
Character cells take the colour of their stroke, so dim background layers stay dim.

When a cell's samples and scene settings have hardly changed, `AsciiAnalyzer` reuses the cached character and colours instead of drawing the cell again.

## Characters

`GlyphNet` is a small neural network that reads each cell together with its neighbours.
The stream's own characters are wider than a terminal cell, so one cell holds only part of a stroke.
Judged alone, a piece of `\` looks like `o`, `X` or `[`, and hatching turns into noise.
Reading the neighbouring cells keeps zigzags as `/\/\`, dashed lines as `───` and dotted rows as dots.

Dark scenes are inverted before entering `GlyphNet`, so light and dark scenes share one ink-on-paper polarity and solid dark shapes cannot be confused with dark background.

claudefm ships two `GlyphNet` models, one per block-drawing tier:

- `quadrants`: for terminals that render quarter blocks (`▘` to `▟`);
- `half`: for terminals whose fonts miss or misalign the 1- and 3-quadrant blocks, using only half blocks (`▀` and `▄`) when drawing blocks and training `GlyphNet` to choose characters instead of 1- and 3-quadrant shapes.

Both models choose from the same output set (a block class, Unicode symbols and ASCII, with no digits and no letters besides `o` and `X`).
The stream's characters are too small to tell apart, and letters inside dense hatching look like mistakes.

A cell keeps its previous character or block choice as long as that choice scores almost as well as the best one, which stops flicker.

The network tends to score a space highest on ambiguous cells, so spaces get a small penalty.

A cell next to coloured pixel art becomes blocks unless the character's shape from `ascii.json` matches its samples clearly better, since both blocks and a character can fit there.

## Why the character network is trained this way

The training data are small pieces of recorded clips, each labelled with the character that best matches the stream.
Two people labelling from scratch often choose differently.
Labels made by correcting the player's own output under fixed rules for dots and strokes on cell borders agree much better, so they take priority where they exist.
Unclear cells, such as solid dark ones or dots on a column border, are left out of training.

There are too few labelled pieces to train the small network directly without losing quality.
So a larger network learns from the labelled pieces first.
The small network then learns to copy the larger one's scores on every cell of every recorded frame.
It comes close to the larger network and needs far less CPU.

For the retraining commands, see [tools/glyphs/README.md](../../tools/glyphs/README.md).

## The scene behind the crab

Scene analysis does not see the crab or the cells right around it (see [the crab](crab.md#what-the-scene-analysis-leaves-out)).
Filling that hole with plain background would leave visible gaps next to cells the crab only partly covers, so the player puts scenery there.

`SceneRecall` puts back the scenery that was there.
In most clips the scenery moves past the crab, so what is behind it now was in view a moment earlier.
`SceneRecall` remembers the scenery around the crab and lines each cell row up with the previous frame.
It tries shifts of up to two cells either way and takes the one where the samples visible in both frames match best.
The remembered row moves by that shift, and the samples visible now update their positions in that row.
A hidden sample takes its remembered value.
When no shift matches a row closely, as after a cut or a zoom, `SceneRecall` clears that row's memory.

Samples within a cell sideways or just above and below the crab are never remembered, because video compression smears the crab's colours into them.
Scenery that scrolls under the crab was remembered earlier, while it was farther away.

`SceneFill` continues the scenery around the crab where `SceneRecall` has no remembered samples, as when the crab moves along with the scenery or right after a cut.
In each row of samples, `SceneFill` fills the hidden run by repeating a visible strip from beside it.
A row with no strip of a cell's width on either side gets plain background.

The strip comes from the side the scenery scrolls in from, since that is what moves in behind the crab next.
A row that stands still takes the side with more room.

The strip starts a cell away from the hidden area when the visible run is at least two cells wide, because video compression smears the crab's colours into nearby samples.
Copying those samples would paint coloured fringes along the crab's outline.

`SceneFill` finds the strip's repeat period and repeats it across the run, lined up with the picture's columns.
A hatched or tiled background then carries on in step and stays put while the crab moves.

`FillHold` stops characters in the filled area from popping in and out, which scene analysis would otherwise do because even a good fill changes from frame to frame as the strip beside the crab changes.
It keeps each filled cell's character from the previous frame and moves it along with the scenery whenever a row jumps by a whole cell.
A character stays for at most half a second and is then read fresh.
Without that limit, a character read once from compression smear next to the crab would stay for as long as the cell is filled, such as rows of `#` under a climbing plane.
The limit is in seconds, not frames, because the analysis rate changes with `--fps` and with how fast the machine is.

When the view slides by whole cells, `SceneRecall` and `SceneFill` shift their remembered state along with it.
On those slides, claudefm clears `FillHold` so stale characters do not trail behind a moving crab.

A scene cut or any other view move clears all three, so an old scene never shows through.
