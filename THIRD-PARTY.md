# Third-party notices

claudefm itself is licensed under the [GPL-3.0](LICENSE).
This file lists what claudefm ships or is built from that is not its own.

## The crab artwork

claudefm is an unofficial fan project.
It is not affiliated with, endorsed by or connected to Anthropic or the Claude FM stream.

The crab in zen mode (`src/zen.bin`), the icon (`src/claudefm.ico`, `docs/icon.png`, `docs/icon-512.png`, `docs/social-preview.png`, `packaging/linux/claudefm.png`) and the demo (`docs/claudefm-demo.gif`) are derived from the artwork of the Claude FM stream.
That artwork belongs to its owners and is not covered by the GPL.
If you own it and want it removed, open an issue and it will be.

## FFmpeg

The release executables contain unmodified shared libraries of [FFmpeg](https://ffmpeg.org) 9.1 (`libavcodec`, `libavformat`, `libavutil`, `libswresample`, `libswscale`), built by [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds) in its LGPL variant.
They are licensed under the GNU Lesser General Public License 3.0 or later.
Its text ships next to the executable as `LICENSE.ffmpeg.txt`.

The source is the FFmpeg release tag [n9.1](https://git.ffmpeg.org/gitweb/ffmpeg.git/tag/refs/tags/n9.1), and the build scripts are in [BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds).
claudefm loads the libraries at run time, so you can replace them with your own build.
See [docs/how-to.md](docs/how-to.md#how-to-use-other-ffmpeg-libraries).

## .NET and NuGet packages

The release executables bundle the .NET runtime and these packages, all under the MIT licence:

- [.NET](https://github.com/dotnet/runtime)
- [FFmpeg.AutoGen](https://github.com/Ruslan-B/FFmpeg.AutoGen)
- [YoutubeExplode](https://github.com/Tyrrrz/YoutubeExplode)
- [Spectre.Console](https://github.com/spectreconsole/spectre.console)

## Fonts

claudefm ships no fonts.
Two data files were made by rendering characters of a font and storing the result as pixel templates:

- `src/ticker.json` from [IBM Plex Mono](https://github.com/IBM/plex), under the [SIL Open Font License 1.1](https://openfontlicense.org).
- `src/ascii.json` from [DejaVu Sans Mono](https://dejavu-fonts.github.io), under the [DejaVu fonts licence](https://dejavu-fonts.github.io/License.html).
