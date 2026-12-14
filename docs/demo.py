#!/usr/bin/env python3
"""Records the Linux release build in a pseudo-terminal and writes the demo GIF, docs/claudefm-demo.gif by default.

Usage: demo.py [input] [--out FILE] [--loop]

Run it from the repository root after ./build.sh. Without input it records the live stream. With --loop it keeps the
part of the capture that loops without a visible jump.
"""
import argparse, fcntl, os, pty, select, signal, struct, subprocess, sys, tempfile, termios, time

import pyte
from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageStat

COLS, ROWS, CW, CH = 160, 45, 8, 16
SKIP, KEEP, FPS = 4.0, 8.0, 15
END_UPDATE = b"\x1b[?2026l"
SPAN, SHORTEST, LONGEST = 15.0, 5.0, 10.0
FONT = "/usr/share/fonts/TTF/DejaVuSansMono.ttf"


def record(args, seconds):
    """Runs claudefm and returns its output with the time each piece arrived."""
    pid, fd = pty.fork()
    if pid == 0:
        os.environ.update(TERM="xterm-256color", COLORTERM="truecolor")
        os.execv("dist/linux-x64/claudefm", ["claudefm", *args])
    fcntl.ioctl(fd, termios.TIOCSWINSZ, struct.pack("HHHH", ROWS, COLS, 0, 0))
    pieces, start = [], time.time()
    while time.time() - start < seconds:
        if select.select([fd], [], [], 0.1)[0]:
            try:
                pieces.append((time.time() - start, os.read(fd, 1 << 20)))
            except OSError:
                break
    os.write(fd, b"q")
    time.sleep(0.5)
    try:
        os.kill(pid, signal.SIGKILL)
    except ProcessLookupError:
        pass
    return pieces


def colour(c, default):
    """Converts a pyte colour name (hex RRGGBB or "default") to an RGB tuple, or returns default."""
    if c == "default":
        return default
    try:
        return tuple(int(c[i:i + 2], 16) for i in (0, 2, 4))
    except ValueError:
        return default


def draw(screen, font):
    """Draws a pyte screen as an RGB image, with quarter blocks drawn as exact rectangles."""
    img = Image.new("RGB", (COLS * CW, ROWS * CH))
    d = ImageDraw.Draw(img)
    for y in range(ROWS):
        for x in range(COLS):
            c = screen.buffer[y][x]
            fg, bg = colour(c.fg, (200, 200, 200)), colour(c.bg, (0, 0, 0))
            if c.reverse:
                fg, bg = bg, fg
            d.rectangle([x * CW, y * CH, x * CW + CW - 1, y * CH + CH - 1], fill=bg)
            cp = ord(c.data[0]) if c.data else 32
            quad = {0x2598: 1, 0x259D: 2, 0x2580: 3, 0x2596: 4, 0x258C: 5, 0x259E: 6, 0x259B: 7, 0x2597: 8,
                    0x259A: 9, 0x2590: 10, 0x259C: 11, 0x2584: 12, 0x2599: 13, 0x259F: 14, 0x2588: 15}.get(cp)
            if quad is not None:
                for i in range(4):
                    if quad >> i & 1:
                        qx, qy = i % 2, i // 2
                        d.rectangle([x * CW + qx * CW // 2, y * CH + qy * CH // 2,
                                     x * CW + (qx + 1) * CW // 2 - 1, y * CH + (qy + 1) * CH // 2 - 1], fill=fg)
            elif c.data.strip():
                d.text((x * CW, y * CH + 1), c.data, fill=fg, font=font)
    return img


def loop(times, thumbs):
    """
    Returns the first frame and the frame count of the window whose frame after the last is closest to its first.
    Saturation counts four times as much as brightness so the match includes the colourful crab as well as the grey scene.
    """
    best = (float("inf"), 0, len(thumbs) - 1)
    for first in range(len(thumbs)):
        for end in range(first + 1, len(thumbs)):
            length = times[end] - times[first]
            if length < SHORTEST:
                continue
            if length > LONGEST:
                break
            (la, sa), (lb, sb) = thumbs[first], thumbs[end]
            diff = (ImageStat.Stat(ImageChops.difference(la, lb)).mean[0]
                    + 4 * ImageStat.Stat(ImageChops.difference(sa, sb)).mean[0])
            if diff < best[0]:
                best = (diff, first, end - first)
    return best[1], best[2]


def main():
    p = argparse.ArgumentParser()
    p.add_argument("input", nargs="?")
    p.add_argument("--out", default="docs/claudefm-demo.gif")
    p.add_argument("--loop", action="store_true",
                   help=f"capture {SPAN:g} s and keep the {SHORTEST:g} to {LONGEST:g} s whose following frame is closest to the first")
    a = p.parse_args()
    args = ([a.input] if a.input else []) + []
    span = SPAN if a.loop else KEEP
    pieces = record(args, SKIP + span + 1)

    font = ImageFont.truetype(FONT, 13)
    screen = pyte.Screen(COLS, ROWS)
    stream = pyte.ByteStream(screen)
    with tempfile.TemporaryDirectory() as tmp:
        times, thumbs = [], []
        for t, data in pieces:
            if t > SKIP + span:
                break
            parts = data.split(END_UPDATE)
            for i, part in enumerate(parts):
                stream.feed(part if i == len(parts) - 1 else part + END_UPDATE)
                if i == len(parts) - 1 or t < SKIP:
                    continue
                img = draw(screen, font)
                img.save(f"{tmp}/{len(times):04d}.png")
                small = img.resize((COLS * 2, ROWS * 2), Image.BILINEAR)
                thumbs.append((small.convert("L"), small.convert("HSV").getchannel("S")))
                times.append(t)
        first, count = 0, len(times) - 1
        if a.loop:
            first, count = loop(times, thumbs)
            print(f"loop from {times[first] - SKIP:.1f} s, {times[first + count] - times[first]:.1f} s long")
        os.mkdir(f"{tmp}/gif")
        shown = 0
        for k in range(first, first + count):
            for _ in range(max(1, round((times[k + 1] - times[k]) * FPS))):
                os.symlink(f"{tmp}/{k:04d}.png", f"{tmp}/gif/{shown:04d}.png")
                shown += 1
        subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-framerate", str(FPS), "-i", f"{tmp}/gif/%04d.png",
                        "-vf", "split[a][b];[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=none",
                        a.out], check=True)
        print(f"{count} frames, {count / (times[first + count] - times[first]):.1f} per second")
    print(a.out, os.path.getsize(a.out) // 1024, "KiB")


if __name__ == "__main__":
    sys.exit(main())
