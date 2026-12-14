# How claudefm works

The Claude FM stream shows a coloured pixel-art crab in a black-and-white scene drawn with small characters.
claudefm draws the two differently.
It draws the crab with solid blocks so its shape stays sharp, and it picks the scene's characters with a small neural network.
The sound sets the timing of every frame.

These pages explain why each part of claudefm works the way it does.
For options and keys, see [usage](../usage.md).
For common tasks, see the [how-to guides](../how-to.md).
To build, see [CONTRIBUTING.md](../../CONTRIBUTING.md), and to retrain the models, see [tools/README.md](../../tools/README.md).

## From stream to screen

```mermaid
flowchart LR
    subgraph decoder ["Video decoder thread"]
        decode["Decode"] --> crab["Read the crab"] --> scene["Analyse the scene"] --> draw["Draw the crab's blocks"]
    end
    draw --> frames[("FrameQueue")]
    frames --> loop["Main loop"]
    loop --> stage["Stage"] --> renderer["TerminalRenderer"]
    decode -. "panel" .-> title["NowPlaying thread"]
    title -. "title" .-> loop
    audio["Audio decoder thread"] --> audioq[("Audio queue")] --> feeder["Audio feeder thread"] --> device["Sound device"]
    device -. "clock" .-> loop
```

YouTube sends video and audio separately, so each has its own decoder thread.
Local files use one thread for both.
The video thread does most of the work and puts each finished frame in `FrameQueue`.
The position of the sound device sets the clock, and the main loop takes a frame when the clock reaches its time.
`Stage` handles video, the wall and zen mode, and `TerminalRenderer` writes only the cells that changed.
Once a second the video decoder hands the now-playing panel to a `NowPlaying` thread, which reads the track title.

## The parts

- [Playback](playback.md): how video and sound stay in step.
- [Decoding and the view](decoding.md): how video is decoded, scaled to the crab and framed in the terminal.
- [The scene](scene.md): how the background becomes characters.
- [The crab](crab.md): how the crab keeps its pixel-art look.
- [The title](title.md): how the track title is read from the video.
- [The terminal](terminal.md): how frames reach the screen and how views change.
- [Zen mode](zen.md): how the stored meditation loop works and how it is built.
- [Performance](performance.md): how claudefm keeps CPU use low.
