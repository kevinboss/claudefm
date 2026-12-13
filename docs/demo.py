#!/usr/bin/env python3
import argparse, fcntl, os, pty, select, signal, struct, subprocess, sys, tempfile, termios, time

import pyte
from PIL import Image, ImageChops, ImageDraw, ImageFont, ImageStat

COLS, ROWS, CW, CH = 160, 45, 8, 16
SKIP, KEEP, FPS = 4.0, 8.0, 10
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


def loop(thumbs):
    """
    Returns the first frame and the frame count of the window whose frame after the last is closest to its first.
    Saturation counts four times as much as brightness so the match includes the colourful crab as well as the grey scene.
    """
    best = (float("inf"), 0, len(thumbs))
    for count in range(int(SHORTEST * FPS), int(LONGEST * FPS) + 1):
        for first in range(len(thumbs) - count):
            (la, sa), (lb, sb) = thumbs[first], thumbs[first + count]
            diff = (ImageStat.Stat(ImageChops.difference(la, lb)).mean[0]
                    + 4 * ImageStat.Stat(ImageChops.difference(sa, sb)).mean[0])
            if diff < best[0]:
                best = (diff, first, count)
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
        at, thumbs = 0, []
        for k in range(int(span * FPS)):
            t = SKIP + k / FPS
            while at < len(pieces) and pieces[at][0] <= t:
                stream.feed(pieces[at][1])
                at += 1
            img = draw(screen, font)
            img.save(f"{tmp}/{k:04d}.png")
            small = img.resize((COLS * 2, ROWS * 2), Image.BILINEAR)
            thumbs.append((small.convert("L"), small.convert("HSV").getchannel("S")))
        first, count = 0, len(thumbs)
        if a.loop:
            first, count = loop(thumbs)
            print(f"loop from {first / FPS:.1f} s, {count / FPS:.1f} s long")
        subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-framerate", str(FPS), "-start_number", str(first),
                        "-i", f"{tmp}/%04d.png", "-frames:v", str(count),
                        "-vf", "split[a][b];[a]palettegen=max_colors=128[p];[b][p]paletteuse=dither=none",
                        a.out], check=True)
    print(a.out, os.path.getsize(a.out) // 1024, "KiB")


if __name__ == "__main__":
    sys.exit(main())
