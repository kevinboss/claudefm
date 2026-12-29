# The crab

claudefm keeps the crab as pixel art.
It scales the view so one crab pixel is one terminal column wide and half a row high.
Treated like the black-and-white scene, the crab would blur and wobble in every frame.
So claudefm finds the crab's pixel grid and draws each solid square of it, one crab pixel, as quarter blocks in its own colour.

```mermaid
flowchart TD
    tracker["CrabTracker finds coloured pixels"] --> section["Section around the crab, full resolution, RGB"]
    section --> grid{"Grid found from<br/>pixel edges?"}
    grid -->|yes| rules["CrabSpriteReader finds solid<br/>squares and colour groups"]
    grid -->|no| follow{"Last reading matches<br/>at a nearby shift?"}
    follow -->|yes| rules
    follow -->|no| hold["Hold last squares, shifted with<br/>the crab, up to SpriteHold frames"]
    rules --> enough{"Enough coloured<br/>squares?"}
    enough -->|no| hold
    enough -->|yes| net["CrabNet decides the squares<br/>around the crab"]
    net --> draw["CrabDraw places squares on<br/>cells and blocks and draws them"]
    hold --> draw
    hold -->|"after SpriteHold frames"| pixelart["PixelArt draws coloured cells<br/>from their samples"]
```

## Finding the crab

`CrabTracker` finds the crab by its coral colour on a small copy of each frame.
Apart from the crab and its props, the stream is black, white and grey.
Filtering for that coral hue keeps larger props in other colours, such as red props, from pulling the view away from the crab.

`CrabTracker` skips the top-right corner where the now-playing panel sits.
It groups adjacent cells that contain matching pixels in two dimensions and takes the group with the most matching pixels.
It computes the crab's centre from the average of the pixels in that group and finds the outline box from their trimmed span.

`CrabTracker` keeps no template picture of the crab.
It finds the crab from the current frame alone.

## Reading the squares

`CrabSpriteReader` reads the area around the crab at full size.
Fixed rules find the pixel grid and a first set of solid squares.
Near the crab, `CrabNet` then makes the final call for each square (see [the crab network](#the-crab-network)).

### The grid

Where two neighbouring pixels of the crab clearly differ, the edge of a crab pixel lies between them.
These edges repeat at the size of one crab pixel, so the reader tries different sizes and positions and keeps the grid that fits them best.
The crab's outline against the background helps too, since a crab of one flat colour has few edges inside.

A grid with cells twice as big also fits every second edge and can score slightly higher, which would cut the crab's detail in half.
The search therefore prefers the half-size grid when it scores nearly as well.
It also stays close to the previous size and learns a new size only from clear readings, so one blurred frame cannot rescale the view.

### Solid squares

A grid cell is a solid square when all its pixels have the same colour and that colour differs from the paper.
Motion and compression smear the edges of moving squares, so the check is more forgiving where the previous frame had a square of the same colour.
The stream's text characters never fill a square evenly, so they stay part of the scene.

The rules find solid squares anywhere in the view: the crab, props it holds or rides (such as a campfire, boat or plane) and solid scenery such as dark ground.
Scenery squares that touch nothing else are kept only in larger groups, so a dense character does not turn into a block by accident.

Each square gets the middle colour of its centre pixels, which avoids the blurred edges.
Similar colours are merged so compression noise does not split one shade into several.
A colour close to one from the previous frame keeps that exact value, so a crab that stands still does not change.

### Following the last reading

On some frames no clear grid shows up, for example when a crab of one flat colour is blurred during a fade.
`CrabSpriteReader` then looks for the previous reading a little to either side of the crab's new position.
If it fits well, the reader uses that grid for the current frame.
It does this only for a reading up to one second old.

If that fails too, `MediaDecoder` keeps the previous `CrabSprite` and moves it along with the crab for up to 15 analysed frames.
After that, `PixelArt` takes over (see [without a grid](#without-a-grid)).

## What the scene analysis leaves out

Scene analysis does not see the crab's squares, so nothing is drawn twice.
It also skips the cells right around the crab and anything attached to it, such as a plane's white wing.
Compression smears the crab's colours into those cells, and scene analysis would turn the smear into stray characters.
Solid scenery farther away stays visible so it keeps its edges.
`SceneRecall` and `SceneFill` fill the hidden area, and `FillHold` keeps its characters steady (see [the scene behind the crab](scene.md#the-scene-behind-the-crab)).

While held squares stand in for a missing reading, all coloured spots around the crab are hidden from scene analysis too, so moving legs are not drawn twice next to the held crab.

## The crab network

The fixed rules do worst where it shows most: blurred edges in motion, moving legs and props, and edges where compression mixes the crab's colours into the hatching.
Near the crab, `CrabNet` replaces their decisions.

`CrabNet` works on the grid that `CrabSpriteReader` already found.
For each square near the coloured squares, it looks at the squares around it and predicts whether the square is solid and which colour it has.
Working square by square keeps the model small.
It also gives thousands of training examples from each frame, and it copes with props it has never seen, as long as they sit on the pixel grid.

Two rules keep `CrabNet`'s output steady.
A square needs a high chance of being solid to appear and stays until that chance falls far lower, so edges do not flicker.
Its colour is drawn in one of the crab's shades, which `ShadePalette` learns from the predicted colours of the last frames.
A predicted colour joins the nearest shade within 12 of it, so the noise in the predictions neither mottles a flat body nor leaves half-faded squares where an outline was.
The gap is that small because the outline of an arm in front of the body differs from the body by only about 20, and a wider gap would merge the two.
A square switches to another shade only when its colour lies clearly nearer that one, so a colour halfway between body and outline does not flip every frame.

`CrabNet` keeps colourless squares the fixed rules find right next to its own squares, as long as it gives them at least a small chance of being crab.
The training data holds few thin props without colour, such as a fishing line, so `CrabNet` can miss them.
Without the check, light dots of a dark scene that touch the crab, such as the sea's dots at a boat's tip, would pop in and out as the crab moves.

`CrabSpriteReader` drops colourless squares in the paper colour that touch no coloured square, once they outnumber the coloured ones.
When a scene fades to flat grey, `CrabNet` can take the flat background for solid squares.

A coloured square that the fixed rules find and `CrabNet` rejects still counts as a smeared edge and is hidden from scene analysis, so its blurred colours do not become scene characters.

## Why the crab network is trained this way

`CrabNet` learns from reference frames made offline from whole recordings.
Looking at a whole clip, the reference tool can settle on one pixel size for each stretch with the same zoom and smooth the colours across neighbouring frames.
That gives cleaner targets than a live reader could.
Hand corrections fix what is left (see [crab reference frames](../../tools/crab/README.md#reference-frames)).

Thin details such as sticks and fishing lines cover few squares but are easy to see, so they count double in training.
The price is an occasional stray block, and the gain is fewer missing lines.
The background squares right next to thin parts count double too, which keeps hands and sticks from growing a fringe of crab colour into the scene.
Training also penalises neighbouring squares that differ in colour where the reference has one colour, which keeps flat areas even.

It is still weakest on thin parts without colour in rare poses, where the fixed rules step in, and on the exhaust behind the plane.
For retraining steps, see [tools/crab/README.md](../../tools/crab/README.md#network).

## Drawing the squares in place

`CrabDraw` paints the crab over the finished scene.
A square is one column wide and half a cell high, so `CrabDraw` places the crab on whole columns and half rows.
Each cell then holds one column of squares in at most two colours, which quarter blocks can show cleanly.
Half columns would put two columns and up to four colours in one cell.

The crab is positioned by the middle of its solid body (`BodyMiddle`).
Thin parts such as a fishing rod do not count, and small size errors do not add up far from the body.
The crab keeps its last position until it has moved well past the midpoint, so a borderline reading does not make it jitter.

The crab does not follow the scene's scrolling.
If it did, a crab sitting still in a boat on scrolling water would drift away and jump back every few seconds.

When the crab covers only some quarters of a cell, the other quarters get the scene's background colour there.
In a cell the scene drew as solid blocks, they get whichever of the two block colours is closer to the picture.
When three or more colours meet in a cell, `CrabDraw` keeps the two that lose the least.
It weighs brightness more, so a black eye merges with a dark outline instead of the pink body.

## Without a grid

When no grid can be read and the held squares have run out, for example when the crab is half off screen or during a transition, `PixelArt` draws each coloured cell straight from the picture.
Each quarter takes its typical colour, but dark detail wins if it fills enough of the quarter, so the eyes stay visible.
Colourless quarters with a lot of variation are scene characters, so they get the background colour, which avoids grey fringes around the crab.
