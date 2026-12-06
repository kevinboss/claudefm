# How claudefm works

The Claude FM stream shows a coloured pixel-art crab in a black-and-white scene drawn with small characters.
claudefm draws the two differently.
It draws the crab with solid blocks so its shape stays sharp, and it picks the scene's characters with a small neural network.

These pages explain why each part of claudefm works the way it does.
For options, see [usage](../usage.md).
For common tasks, see the [how-to guides](../how-to.md).
To build claudefm, see [CONTRIBUTING.md](../../CONTRIBUTING.md).

## The parts

- [The scene](scene.md): how the background becomes characters.
- [The crab](crab.md): how the crab keeps its pixel-art look.
- [The title](title.md): how the track title is read from the video.
