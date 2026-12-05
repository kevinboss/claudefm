# Usage

## Command line

```
claudefm --version
```

| Option | Effect |
| --- | --- |
| `-v`, `--version` | Print the claudefm version, the FFmpeg version and the folder FFmpeg was loaded from. |

## Files

| File | Purpose |
| --- | --- |
| `~/.net/claudefm/` on Linux, `%TEMP%\.net\claudefm\` on Windows | Unpacked .NET runtime and FFmpeg libraries for self-contained builds, one folder per build. See [FFmpeg](#ffmpeg). |

## FFmpeg

The self-contained executables include unmodified FFmpeg 9.1 shared libraries under the LGPL 2.1 or later.
On first start, claudefm unpacks them under `~/.net/claudefm/` on Linux or `%TEMP%\.net\claudefm\` on Windows.
`claudefm --version` prints the exact folder.

claudefm works with other builds of FFmpeg 9 as well.
See [How to use other FFmpeg libraries](how-to.md#how-to-use-other-ffmpeg-libraries) to replace them.
