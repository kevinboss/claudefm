# Usage

## Command line

```
claudefm [input] [options]
claudefm login
claudefm logout
```

`input` can be:

- omitted, to play the Claude FM live stream;
- the video id or URL of another YouTube live stream;
- a local media file;
- the path or URL of an HLS playlist (`.m3u8`);
- another media URL that FFmpeg can open directly.

| Option | Effect |
| --- | --- |
| `--fps <N>` | Frames drawn per second, from 1 to 60. Default: 15. Claude FM streams at 30 fps, so values above 30 change nothing for it. |
| `--glyphs <SET>` | Block-drawing tier: `auto`, `quadrants` or `half`. Default: `auto` (`half` on macOS Terminal.app, the Linux console and the legacy Windows console; `quadrants` elsewhere). |
| `--software-decoding` | Decode video on the CPU instead of the graphics chip. See [Hardware decoding](#hardware-decoding). |
| `--stats <FILE>` | Log per-frame timing statistics as CSV to `FILE`. See [tools/README.md](../tools/README.md#timing-statistics) for the columns and analysis script. |
| `-h`, `--help` | Show options and exit. |
| `-v`, `--version` | Print the claudefm version, the FFmpeg version and the folder FFmpeg was loaded from. |

| Command | Effect |
| --- | --- |
| `login` | Sign in to YouTube with a device code and save the OAuth token for playback. |
| `logout` | Revoke and delete the saved YouTube OAuth token. |

Live streams run until you quit.
A local file exits with code 0 once its sound has finished playing.

If the first connection fails before any video or sound has played, claudefm quits immediately instead of retrying.
Once a live stream has played, claudefm waits 3 seconds after a dropped connection and reconnects.

claudefm exits with code 1 and prints an error when:

- the first connection fails;
- a local file cannot be read to the end;
- the FFmpeg libraries or sound output cannot be opened;
- the sound output fails 5 times in a row without playing sound in between, or fails once while playing a local file.

## Keys

Letter keys are case-insensitive.

| Key | Effect |
| --- | --- |
| `q`, Ctrl+C | Quit. |
| `+`, `=` | Raise volume by 5%. |
| `-`, `_` | Lower volume by 5%. |
| `m` | Mute or unmute. |
| `z` | Turn [zen mode](#zen-mode) on or off. |
| `t` | Keep the terminal window on top of other windows, or stop. Works on Windows and under KDE Plasma. |
| `b` | Remove the terminal window's frame and title bar, or restore them. Works under KDE Plasma. |
| `d` | Show or hide a line of timing figures above the box in the corner. |

`t` and `b` act on the focused window.
Under KDE Plasma they need `dbus-send`, and `t` also needs `journalctl`.
Without `journalctl`, the box may show the wrong label for `t`.

Windows Terminal draws its own title bar, so `b` is not available on Windows.
See [How to hide the title bar in Windows Terminal](how-to.md#how-to-hide-the-title-bar-in-windows-terminal) for an alternative.

## The box in the corner

The box in the top right corner normally has two lines:

- The first line shows the track title prefixed with `♫`, or a status message while connecting or reconnecting.
  In a very narrow terminal, this line is omitted and long text is shortened with `…`.
- The second line shows the volume and active keys, for example:

```
volume 80% +/- | mute | top | border | zen | quit
```

Labels change with the state: `unmute` when muted, `bottom` when the window is kept on top and `unzen` in zen mode.
`top` and `border` appear only on systems that support them.
Pressing `d` adds a third line of timing figures above the first line.

claudefm reads the track title from the now-playing panel in the Claude FM video and hides that panel.
Until it has read the title, the box shows animated dots.
With any stream other than Claude FM, the box never shows a title and keeps showing dots.

## What the screen shows

### The picture

claudefm frames the view around the crab, so a larger window or a smaller font shows more of the scene.
A terminal roughly 400 columns wide shows the full width of the 1080p stream.

The view stays still while the crab shifts slightly.
Once the crab moves further, the view locks onto the crab until the crab settles again.

When the terminal is wider or taller than the picture, claudefm fills the extra strips from the picture's outer edge.
See [Decoding and the view](design/decoding.md) and [The scene](design/scene.md) for how the picture is built.

### Startup

Until the first frame is ready, the screen shows the wall and the box shows `Connecting...`.
The wall is a shimmering pattern of grey hatching characters.

### Reconnecting

When a live stream drops after playing, the wall returns and the box shows why the connection was lost.
claudefm waits 3 seconds and reconnects, and the picture returns once frames arrive again.

When the sound output fails, for example after PipeWire restarts or a headset is unplugged, claudefm reopens the default output and reconnects to the stream.
The box reports this while it reconnects.

### Zen mode

Pressing `z` replaces the video with a looping animation of the meditating crab on the terminal's own background, fading through the wall.
The crab is scaled down when the window is too small.

In zen mode, video decoding stops while the sound keeps playing, and the box shows only the volume and keys.
Pressing `z` again returns to the video through the wall once fresh video frames arrive.

### Focus

While the terminal window is unfocused, claudefm stops decoding and drawing video while the sound keeps playing.
Video resumes when the window regains focus.

This requires a terminal that sends focus reports, as most modern terminals do.
In a terminal that does not send them, the video never stops.
Terminals report focus, not visibility, so a visible unfocused window also pauses the video.

On Linux, focus reports reach claudefm as the keys `F3` (focus lost) and `PageUp` (focus regained), so pressing them also pauses and resumes the video.

### Resizing

When the terminal changes size, claudefm switches immediately to the wall at the new size until the first frame at that size is ready.
In zen mode it shows the dark wall.

## Files

| File | Purpose |
| --- | --- |
| `~/.config/claudefm/volume` on Linux, `%APPDATA%\claudefm\volume` on Windows | Saved volume between runs. claudefm always starts unmuted. |
| `~/.config/claudefm/auth.json` on Linux, `%APPDATA%\claudefm\auth.json` on Windows | Saved YouTube OAuth token from `claudefm login`. |
| `~/.net/claudefm/` on Linux, `%TEMP%\.net\claudefm\` on Windows | Unpacked .NET runtime and FFmpeg libraries for self-contained builds, one folder per build. See [FFmpeg](#ffmpeg). |
| `$XDG_RUNTIME_DIR/claudefm/`, `$XDG_CACHE_HOME/claudefm/` or `~/.cache/claudefm/` | Small KWin scripts for `t` and `b`, under KDE Plasma only. |
| Path given to `--stats` | Per-frame timing log in CSV format. |

## Hardware decoding

claudefm uses the graphics chip's video decoder when FFmpeg can open one.
It tries these in order and takes the first that works:

- Linux: VA-API, then NVDEC;
- Windows: D3D11VA, NVDEC, then DXVA2.

If none works, if hardware decoding repeatedly fails during a session, or if you pass `--software-decoding`, FFmpeg decodes on the CPU.

## CPU and bandwidth

CPU use grows with the number of terminal cells and the `--fps` setting.
The default is 15 frames per second.
Hardware decoding takes video decoding off the CPU.

claudefm writes only changed cells, so calm scenes send less terminal output than fast-scrolling ones.

When the CPU cannot keep up with `--fps`, claudefm analyses fewer frames: two thirds, half or a third of `--fps`.
At the default of 15 frames per second, that is 10, 7.5 or 5 frames per second.

See [How to lower CPU use](how-to.md#how-to-lower-cpu-use) to cut CPU and terminal traffic, and [Performance](design/performance.md) for how claudefm manages CPU load.

## FFmpeg

The self-contained executables include unmodified FFmpeg 9.1 shared libraries under the LGPL 3.0 or later.
See [THIRD-PARTY.md](../THIRD-PARTY.md#ffmpeg).
On first start, claudefm unpacks them under `~/.net/claudefm/` on Linux or `%TEMP%\.net\claudefm\` on Windows.
`claudefm --version` prints the exact folder.

claudefm works with other builds of FFmpeg 9 as well.
See [How to use other FFmpeg libraries](how-to.md#how-to-use-other-ffmpeg-libraries) to replace them.

## Limits

- Each cell has one foreground colour and one background colour.
  Where three or more crab colours meet in one cell, only two appear.
- The stream's own hatching is finer than a terminal cell, so claudefm approximates it with characters.
