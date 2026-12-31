# Playback

## The stream

YouTube serves live streams as HLS, a playlist of video versions at different sizes plus a separate audio track.
`StreamSource` reads that playlist and picks the smallest video that is at least 1080 pixels tall, or the largest one if none reaches 1080 pixels, together with its audio.
At 1080p, one crab pixel is about five video pixels wide.
That is enough for the crab reader to find the pixel grid, and a larger video would only cost more to decode.

`StreamSource` gets the playlist URL anonymously when no account is saved, or with a saved OAuth2 token when `auth.json` is present.

Without a saved account, `StreamSource` gets the playlist URL through `YoutubeExplode`.
If YouTube rejects a request with a bot check, `StreamSource` makes up to three attempts with a fresh cookie-free `HttpClient` each time so the rejected session does not carry over.

When `claudefm login` has saved an OAuth2 token in `auth.json`, `YouTubeAuth` requests the playlist URL from YouTube's InnerTube player API as the `ANDROID_VR` client with that token.
If the access token is expired or returns unauthorized, `YouTubeAuth` refreshes it and `AuthStore` saves the updated token to `auth.json`.

Live stream URLs expire and connections drop.
If the very first connection fails, `Player` exits with an error, because retrying a broken input would never end.
After a stream has played, a dropped connection triggers a fresh attempt after a short wait, and the wall stays on screen meanwhile (see [the terminal](terminal.md#connecting-and-reconnecting)).

## Reading ahead

HLS delivers media in short pieces, and a single download can stall for a while.
If the decoder fetched them itself, every slow download would stop frame analysis while the audio kept playing.

Each `MediaDecoder` therefore has a separate thread that downloads up to 3 seconds ahead of the decoder into a `PacketQueue`.
Downloading and analysis overlap, so short network stalls do not empty the frame queue.
If the decoder still falls behind, it skips the analysis of late frames until it catches up.

## The sound is the clock

Video has to match what the listener hears, so the sound device's position in the audio sets the clock.
`AudioOutput.Clock` takes the time of the last audio handed to the device and subtracts the audio the device has not played yet.
A frame is shown when that clock reaches its time.
Video and audio can start counting at different times.
If the gap is large, `Player` measures it once per connection.

On Linux, `PulseAudioOutput` uses the PulseAudio interface, which PipeWire also provides.
PulseAudio guesses the playback position between its own updates.
With the default update rate the guess drifts and jumps, and frames show up unevenly.
claudefm asks for frequent updates so the corrections stay small.

On Windows, `WinMmAudioOutput` uses `waveOut` and asks it for the playback position.
Some drivers report that position wrongly.
In that case the clock counts finished `waveOut` buffers instead.

## The audio queue

The sound device holds only about 200 ms of audio.
That keeps the volume and mute keys responsive, because `AudioOutput` applies them as audio moves into the device.
200 ms is too short to cover a slow download, so `AudioOutput` also keeps up to 3 seconds of decoded sound in its own queue and feeds the device from a separate thread.

Local files need no audio queue.
One thread decodes both audio and video, and `FrameQueue` drops its oldest frame when it is full, so video never holds up the audio.

## When the sound output fails

A sound device can fail during playback, for example when PipeWire restarts or a headset is unplugged.
For a live stream, `Player` reopens the default output and reconnects.
If that fails 5 times in a row without any audio playing in between, claudefm quits with an error.
A local file quits at the first failure.

The audio thread never waits forever, so a stuck driver cannot hang claudefm on shutdown.
On Windows, the output treats the device as failed when no `waveOut` buffer finishes for a couple of seconds.

A local file ends when it has been read to the end and the device has played the remaining audio.

## Keeping frames on time

The audio clock moves in small steps, and in larger ones on the Windows fallback.
Timing frames straight from it would space them unevenly.
`Player` instead runs its own stopwatch and nudges it gently towards `AudioOutput.Clock`.
After a big jump, such as an audio restart, it catches up at once.
`MediaDecoder` uses this smoothed clock to decide when a frame is late.

Between frames, the main loop sleeps and wakes when there is something to do.

## Focus

When the terminal loses focus, nobody is watching the video, so `MediaDecoder` stops decoding video while the audio plays on.
For a separate video stream, the video decoder keeps reading the download at normal speed so it stays in step with the audio.
When focus returns, video resumes at the next keyframe, a full frame that does not depend on earlier ones.

## The analysed frame rate

Analysing a frame costs more as the terminal gets larger.
If analysis keeps taking longer than the time between frames, even on several cores (see [performance](performance.md)), video falls behind audio and loses frames in bursts.

Instead, `AnalysisRate` lowers the analysed rate to two thirds, half or a third of `--fps`.
The picture updates less often, but every frame arrives on time.
The rate drops when analysis takes longer than the frame interval, or when frames are barely finishing in time.
It rises again when the faster rate would leave a comfortable margin.
A short wait at startup and between changes stops it from flipping back and forth.

A single late frame is decoded so later frames can still be decoded from it, but it is not analysed.

`AnalysisRate` needs the audio clock.
`claudefm test` has no audio, so it analyses every frame at the configured rate.

## Threads

Each thread waits on only one thing, so a slow download, heavy analysis or a blocked audio write holds up just its own stage (see [from stream to screen](README.md#from-stream-to-screen)).
The input thread changes volume and mute itself, so those keys work even when the main loop is busy.
The title thread is covered in [the title](title.md).
