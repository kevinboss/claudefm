# Privacy policy

`claudefm` plays streams and local media files on your machine and collects no telemetry or analytics.

## Data accessed and processed

When you run commands, `claudefm` reads only the inputs, credentials, and environment values needed to carry out those commands:

- Stream and media inputs: When you play the default Claude FM stream, another YouTube stream, an HLS playlist, or another media URL, `claudefm` fetches stream metadata from YouTube (when resolving a YouTube stream) and media playlists or segments from the hosts listed in the stream.
When you pass a local media file (other than an `.m3u8` playlist pointing to remote URLs), `claudefm` reads that file from disk without network connections.
- YouTube OAuth sign-in: `claudefm login` runs the Google/YouTube OAuth2 device-code flow (`youtube.com/o/oauth2/device/code` and `youtube.com/o/oauth2/token`).
When you are signed in, playback reads the saved token from disk, refreshes it via `youtube.com/o/oauth2/token` when expired, fetches visitor data from `www.youtube.com/sw.js_data`, and resolves YouTube streams through YouTube's InnerTube API (`youtubei.googleapis.com`).
`claudefm logout` sends your saved refresh token to `oauth2.googleapis.com/revoke`.
- Terminal and desktop environment: `claudefm` reads terminal environment variables (`TERM`, `WT_SESSION`, `TERM_PROGRAM`, `ConEmuPID`, and `ANSICON`) to pick glyph rendering, and on Linux reads `XDG_CURRENT_DESKTOP`, `KDE_FULL_SESSION`, `XDG_RUNTIME_DIR`, and `XDG_CACHE_HOME` for KDE Plasma window controls.

## Saved files and local state

`claudefm` writes files or keeps state only on your own machine:

- Decoded frames and playback state: `claudefm` decodes and renders video frames, audio samples, and terminal cells in memory during playback and discards them as playback advances or exits.
- OAuth credentials: `claudefm login` saves your YouTube OAuth access and refresh tokens to `~/.config/claudefm/auth.json` on Linux or `%APPDATA%\claudefm\auth.json` on Windows, and playback updates that file when refreshing an expired token.
- Volume preference: Volume changes are saved to `~/.config/claudefm/volume` on Linux or `%APPDATA%\claudefm\volume` on Windows.
- Self-contained runtime cache: Single-file release builds unpack .NET and FFmpeg libraries into `~/.net/claudefm/` on Linux or `%TEMP%\.net\claudefm\` on Windows.
- KDE Plasma window scripts: Running `claudefm` or toggling keep-on-top (`t`) or borderless (`b`) under KDE Plasma writes KWin scripts into `$XDG_RUNTIME_DIR/claudefm/`, `$XDG_CACHE_HOME/claudefm/`, or `~/.cache/claudefm/`.
- Optional timing logs: Passing `--stats <path>` writes per-frame timing figures in CSV format to the path you supply.

## Retention and deletion

- Playback state clears when `claudefm` exits.
- `claudefm logout` revokes your saved OAuth refresh token with Google and deletes `auth.json`.
You can also revoke access at [Google account permissions](https://myaccount.google.com/permissions).
- Remove `~/.config/claudefm` on Linux or `%APPDATA%\claudefm` on Windows to clear saved OAuth credentials and volume settings.
- Remove `~/.net/claudefm/` on Linux or `%TEMP%\.net\claudefm\` on Windows to clear unpacked runtime libraries.
- Delete any `--stats` CSV outputs or KDE Plasma script folders (`$XDG_RUNTIME_DIR/claudefm/`, `$XDG_CACHE_HOME/claudefm/`, or `~/.cache/claudefm/`) yourself.

## Network, telemetry, and sharing

`claudefm` sends or shares no data with the author or any other party outside the stream and OAuth requests listed above.
