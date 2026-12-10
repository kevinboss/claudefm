#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"

FFMPEG_TAG=n9.1
BASE=https://github.com/BtbN/FFmpeg-Builds/releases/download/latest
LIBS=(avutil swresample swscale avcodec avformat)

fetch_linux() {
  local dest=native/linux-x64/ffmpeg
  [[ -d $dest && -f native/linux-x64/LICENSE.ffmpeg.txt ]] && return
  local tmp; tmp=$(mktemp -d)
  local members=("*/LICENSE.txt")
  for l in "${LIBS[@]}"; do members+=("*/lib/lib$l.so.*.*.*"); done
  curl -fsSL "$BASE/ffmpeg-$FFMPEG_TAG-latest-linux64-lgpl-shared-${FFMPEG_TAG#n}.tar.xz" | tar xJ -C "$tmp" --wildcards "${members[@]}"
  mkdir -p "$dest"
  for l in "${LIBS[@]}"; do
    local f; f=$(find "$tmp" -name "lib$l.so.*" -type f | head -1)
    local soname; soname=$(basename "$f" | sed -E 's/^(lib[a-z]+\.so\.[0-9]+).*/\1/')
    cp "$f" "$dest/$soname"
  done
  cp "$(find "$tmp" -name LICENSE.txt | head -1)" native/linux-x64/LICENSE.ffmpeg.txt
  rm -rf "$tmp"
}

fetch_windows() {
  local dest=native/win-x64/ffmpeg
  [[ -d $dest && -f native/win-x64/LICENSE.ffmpeg.txt ]] && return
  local tmp; tmp=$(mktemp -d)
  curl -fsSL -o "$tmp/ff.zip" "$BASE/ffmpeg-$FFMPEG_TAG-latest-win64-lgpl-shared-${FFMPEG_TAG#n}.zip"
  unzip -q "$tmp/ff.zip" -d "$tmp"
  mkdir -p "$dest"
  for l in "${LIBS[@]}"; do
    cp "$(find "$tmp" -name "$l-*.dll" | head -1)" "$dest/"
  done
  cp "$(find "$tmp" -name LICENSE.txt | head -1)" native/win-x64/LICENSE.ffmpeg.txt
  rm -rf "$tmp"
}

case "$(uname -s)" in
  MINGW*|MSYS*|CYGWIN*) rids=(win-x64) ;;
  *) rids=(linux-x64) ;;
esac
[[ ${1:-} == --all ]] && rids=(linux-x64 win-x64)

outputs=()
for rid in "${rids[@]}"; do
  if [[ $rid == linux-x64 ]]; then
    fetch_linux
    outputs+=(dist/linux-x64/claudefm)
  else
    fetch_windows
    outputs+=(dist/win-x64/claudefm.exe)
  fi
  dotnet publish src/ClaudeFm.csproj -c Release -r "$rid" -o "dist/$rid" --nologo -v q ${VERSION:+-p:Version="$VERSION"}
  cp LICENSE THIRD-PARTY.md "dist/$rid/"
  cp "native/$rid/LICENSE.ffmpeg.txt" "dist/$rid/"
done
rm -rf -- "$HOME/.net/claudefm"
ls -lh "${outputs[@]}"
