# The terminal

## Sending only what changed

Sending every cell of the screen 15 times a second would overwhelm slow terminals and SSH links.
`TerminalRenderer` remembers what is on screen in a `ScreenCache` and sends a cell only when its character or colour changed.
It ignores the small colour changes that video compression causes, which keeps the data volume low (see [CPU and bandwidth](../usage.md#cpu-and-bandwidth)).

After a slow fade, ignoring small changes could leave cells slightly off their final colour.
In every frame, `TerminalRenderer` therefore rechecks one part of the screen more strictly, and the part moves on each time.
Soon after a fade ends, every cell is within 8 of its final colour.

Every change in the crab's box, in this frame or the last, is sent.
Its shades, such as the outline of an arm held over its body, lie closer together than the colour difference the renderer ignores.
Ignoring small changes there would leave the old outline on screen after the arm moves.

The walls, zen mode and the transitions between them are drawn without video, so every change there is sent too.
A fade moves each cell by less than the ignored difference per frame, so ignoring small changes would leave rows behind as stripes until the strict recheck reached them.

The renderer also keeps its output short, for example by redrawing a small gap of unchanged cells when that is shorter than moving the cursor.

Each frame is written in one piece between the markers for synchronized updates (`CSI ? 2026 h` and `CSI ? 2026 l`).
Terminals that support them, such as Windows Terminal, Konsole and kitty, draw the whole frame at once.
Other terminals ignore the markers.

## Cell size and leaving cleanly

`TerminalRenderer` asks the operating system how tall a cell is compared with its width.
If that fails or gives an odd answer, it assumes twice as tall as wide.
The ratio keeps the picture in proportion until the crab's pixel size is known (see [decoding](decoding.md)).
It also puts the box in the corner at the same visual distance from the top and from the right.

When claudefm quits, however it ends (Ctrl+C, `SIGTERM`, `SIGHUP` or a crash), `TerminalRenderer.Restore` gives the terminal back to the shell: it leaves the alternate screen, shows the cursor again and turns off focus reporting.

## The wall

Sometimes there is no live picture: while connecting, after a dropped connection and right after a resize.
A blank screen would look broken, so `Stage` shows a shimmering wall of the stream's hatching characters in a few shades of grey.
A few cells change in every step, which shows that claudefm is alive and costs almost no data.

`Stage` has a light wall for video and a dark wall for zen mode.
The light wall takes the paper and ink colours of the latest video frame, and light paper with dark ink before the first frame, so the change to video looks smooth.
The dark wall uses the terminal's own background with dim grey characters, so zen mode looks right on any background.

## Layers and transitions

The screen shows one of four layers: `Video`, `Zen`, `Wall` (light) or `DarkWall`.
The main loop gives `Stage` the newest frame for each layer in use and says which layer should be shown.
`Stage` handles every change between them.

Switching between video and zen mode always goes through the walls: first to the old layer's wall, then to the other wall, then to the new layer.
The change from light to dark happens on the plain wall, because it would be jarring over live video.

```mermaid
stateDiagram-v2
    direction LR
    state "Light wall" as Wall
    state "Dark wall" as DarkWall
    state "Zen loop" as Zen
    [*] --> Wall
    Wall --> Video: dissolve
    Video --> Wall: dissolve
    Wall --> DarkWall: fade
    DarkWall --> Wall: fade
    DarkWall --> Zen: dissolve
    Zen --> DarkWall: dissolve
```

A layer replaces its wall only once a fresh frame has arrived for it after it was asked for.
This stops an old video frame, from before zen mode or before a dropped connection, from flashing up.

Most changes use `Dissolve`: each cell switches from the old layer to the new one at its own random moment, and both layers keep moving underneath.
The change between the light and dark walls uses `Fade` instead, because a dissolve between light and dark would scatter harsh cells over the screen.
`Fade` changes the colours of all cells together over 2.5 seconds, slowly at the start and the end, and switches the characters at random moments.
At the wall's 15 frames a second, the screen's brightness then changes by only a few levels per frame.
Letting each cell fade its colour at its own moment shows as visible noise on the flat wall.

At startup, `TerminalRenderer` asks the terminal for its background colour (OSC 11) and waits up to 300 ms for the answer, before the key loop starts reading.
`Fade` blends towards that colour, so the fade to the dark wall ends exactly where zen mode starts.
A terminal that does not answer gets black, which is close to most dark themes.
The key loop skips an answer that arrives too late, so its letters do not count as keys.

## Resizing

After a resize the old picture no longer fits the screen.
`Stage` switches to the wall at once at the new size and dissolves into the right layer as soon as a frame of that size arrives.

## Connecting and reconnecting

While connecting or reconnecting, the wall stays on screen.
The box in the corner shows `Connecting...` or the error message instead of the track title.

## Focus

When the terminal loses focus, `Stage` stops the wall's shimmer and leaves the layer as it is until focus returns.
