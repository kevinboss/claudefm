# How-to guides

For the full list of options and keys, see [usage.md](usage.md).

## How to play another stream or a local file

Pass the stream or file path as the only positional argument:

```bash
claudefm 'https://www.youtube.com/watch?v=<id>'   # another YouTube live stream
claudefm <id>                                      # the same, by video id
claudefm ~/Music/set.mkv                           # a local file
claudefm 'https://example.com/live/master.m3u8'    # an HLS playlist
```

Quote URLs that contain `?` or `&` so your shell does not interpret them.

A local file plays once and exits when its sound ends.

With any input other than Claude FM, the box never shows a track title, and the framing may crop other video oddly.
See [The box in the corner](usage.md#the-box-in-the-corner).

## How to play when YouTube blocks your network

When claudefm stops with `YouTube is blocking requests from this network for now`, try one of these:

1. Sign in to YouTube with a device code:

   ```bash
   claudefm login
   ```

   Consider using a spare Google account before signing in.
   Open the link claudefm prints, enter the code, and then start claudefm again.
2. Wait and start claudefm again later.
   Don't restart it over and over: more requests from the same address can keep the block in place.
3. Play from another network, such as a phone hotspot, or disconnect the VPN.

## How to run claudefm over SSH

Install claudefm on the remote machine and start it with `ssh -t`, which gives it a terminal:

```bash
ssh -t host claudefm --fps 10
```

Lowering `--fps` reduces the traffic over the connection (see [CPU and bandwidth](usage.md#cpu-and-bandwidth)).
Sound plays on the remote machine.

## How to hide the title bar in Windows Terminal

Windows Terminal draws its own title bar, so the `b` key does not remove it.
Launch claudefm in Windows Terminal's focus mode instead:

```powershell
wt --focus --size 80,24 claudefm
```

## How to lower CPU use

Try any of these:

1. Shrink the terminal window or increase its font size.
   CPU use grows with the number of cells.
2. Draw fewer frames per second:

   ```bash
   claudefm --fps 10
   ```

3. Use hardware video decoding.
   On Linux, install the VA-API driver for your graphics chip (such as `intel-media-driver` on Intel or Mesa on AMD) and omit `--software-decoding`.
4. Press `z` for zen mode when you only want the music and a minimal display.

See [CPU and bandwidth](usage.md#cpu-and-bandwidth) for how frame rate and hardware decoding affect load.

## How to use other FFmpeg libraries

claudefm works with any build of FFmpeg 9 that provides shared libraries.

1. Find the folder claudefm loads FFmpeg from:

   ```bash
   claudefm --version
   ```

2. Quit claudefm, then replace the five shared libraries in that folder (`avcodec`, `avformat`, `avutil`, `swresample` and `swscale`) with your own builds, keeping their existing file names.
3. Run `claudefm --version` again to verify the loaded FFmpeg version.

Each new claudefm build unpacks into a fresh folder, so repeat these steps after updating claudefm.
