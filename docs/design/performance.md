# Performance

claudefm is meant to stay open for hours next to other work, so low CPU use matters more than finishing each frame as fast as possible.
[CPU and bandwidth](../usage.md#cpu-and-bandwidth) shows what drives CPU use and terminal traffic.
[Playback](playback.md#the-analysed-frame-rate) explains how claudefm lowers the frame rate when even several cores cannot keep up.

## One core while it keeps up

Frame analysis runs on the video decoder thread.
Most of its stages work on rows that do not depend on each other, so `Par` can spread them over several threads.

Using several threads for every frame costs more CPU in total and gains little.
Some parts cannot be split, and waking the threads several times per frame adds work.
Once a frame is ready on time, being ready sooner gains nothing.

`Par` therefore uses one thread as long as that is fast enough.
It averages the estimated one-core time of recent frames and compares it with the time between frames (`--fps`).
When the estimate gets close to that time, `Par` spreads the work over up to four threads, keeping one core free on machines with more than two.
When the estimate falls below half the frame time, `Par` goes back to one thread.
The gap between the two limits keeps it from switching back and forth.

One thread or several give exactly the same frames.
Each row is calculated on its own, and the totals for the whole frame are summed in the same fixed ranges either way.

## Allocations

Decoding, resizing, the neural networks and drawing all reuse their memory from frame to frame.
Allocating new memory in every frame would cause pauses in playback, because .NET would stop to clean it up.
