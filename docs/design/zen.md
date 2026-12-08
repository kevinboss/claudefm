# Zen mode

In zen mode, the live video is replaced by a stored animation of the crab meditating under a tree, and the stream's sound plays on.
The animation comes from the stream's own meditation scene and is built into the program as `zen.bin`.

## Why a stored loop

Playing a stored loop takes almost no CPU.
In zen mode, `MediaDecoder` throws video away without decoding it, the same way it does when the terminal loses focus.
The main loop wakes only when the next frame is due.

The meditation scene repeats in under half a minute, because the crab only breathes in every few seconds while its legs stay folded.
One full cycle is therefore small enough to build into the program.

## Drawing the loop

`ZenLoop.Draw` draws each square as the upper or lower half of a cell, the same size as in normal video.
Empty squares show the terminal's own background, so the crab sits directly on it instead of on the stream's paper colour.

The crab is centred with a small margin above and below.
If the terminal is too small for it, `ZenLoop.Draw` shrinks it by the smallest whole number that makes it fit.
Each new block gets the colour most of its old squares had.

Zen mode starts and ends through the walls, like any other change of view (see [the terminal](terminal.md)).

## The file

`zen.bin` holds a colour list and then the frames, where each run of equal squares is stored once.
Neighbouring squares are often the same colour or empty, so this makes the file small.
The byte layout is in [CONTRIBUTING.md](../../CONTRIBUTING.md#zen-loop).

## Making the loop

`claudefm zen` builds `zen.bin` from a recording of the meditation scene, using the player's own decoder and crab reader, so the zen crab looks like the live one.
The command and its options are in [CONTRIBUTING.md](../../CONTRIBUTING.md#zen-loop).

Played back directly, live readings would flicker, because they have small errors from frame to frame.
The recording also shows scenery and light paper through gaps such as the arm holes.
`ZenCommand` keeps only the crab and the squares joined to it.
It clears the paper gaps so the terminal background shows through, and it groups the frames into a few clean poses.
Because it aligns frames by their place in the video, the crab must stay in one spot during the recording.

To make the animation loop cleanly without a jump, `ZenCommand` looks for the shortest repeat in the pose sequence and cuts the loop where the end matches the start most closely.
The recording needs at least two full repeats for that to work.
