# How-to guides

For the full list of options, see [usage.md](usage.md).

## How to use other FFmpeg libraries

claudefm works with any build of FFmpeg 9 that provides shared libraries.

1. Find the folder claudefm loads FFmpeg from:

   ```bash
   claudefm --version
   ```

2. Replace the five shared libraries in that folder (`avcodec`, `avformat`, `avutil`, `swresample` and `swscale`) with your own builds, keeping their existing file names.
3. Run `claudefm --version` again to verify the loaded FFmpeg version.

Each new claudefm build unpacks into a fresh folder, so repeat these steps after updating claudefm.
