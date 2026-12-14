#!/usr/bin/env python3
"""Draws a contact sheet PNG beside every JSON file that `claudefm test --sheets DIR` saved.

Usage: sheet.py DIR [--clips CLIPS]

With --clips, each sheet starts with the source frame taken from CLIPS/<clip>.ts.
"""
import argparse, glob, json, os, subprocess, tempfile

from PIL import Image, ImageDraw, ImageFont

CW, CH = 8, 16
FONT = "/usr/share/fonts/TTF/DejaVuSansMono.ttf"
QUAD = {0x2598: 1, 0x259D: 2, 0x2580: 3, 0x2596: 4, 0x258C: 5, 0x259E: 6, 0x259B: 7, 0x2597: 8,
        0x259A: 9, 0x2590: 10, 0x259C: 11, 0x2584: 12, 0x2599: 13, 0x259F: 14, 0x2588: 15}


def rgb(v):
    """Splits a packed 0xRRGGBB colour into an RGB tuple."""
    return (v >> 16 & 255, v >> 8 & 255, v & 255)


def draw(frame, cols, rows, font, box):
    """Draws one frame of cells, quarter blocks as exact rectangles, cropped to the crab and a margin when box is set."""
    img = Image.new("RGB", (cols * CW, rows * CH))
    d = ImageDraw.Draw(img)
    for y in range(rows):
        for x in range(cols):
            o = y * cols + x
            ch, fg, bg = frame["chars"][o], rgb(frame["fg"][o]), rgb(frame["bg"][o])
            d.rectangle([x * CW, y * CH, x * CW + CW - 1, y * CH + CH - 1], fill=bg)
            q = QUAD.get(ch)
            if q is not None:
                for i in range(4):
                    if q >> i & 1:
                        qx, qy = i % 2, i // 2
                        d.rectangle([x * CW + qx * CW // 2, y * CH + qy * CH // 2,
                                     x * CW + (qx + 1) * CW // 2 - 1, y * CH + (qy + 1) * CH // 2 - 1], fill=fg)
            elif ch != 32:
                d.text((x * CW, y * CH + 1), chr(ch), fill=fg, font=font)
    if box:
        x0, y0, x1, y1 = box
        return img.crop((max(x0 - 6, 0) * CW, max(y0 - 4, 0) * CH, min(x1 + 7, cols) * CW, min(y1 + 5, rows) * CH))
    return img


def source(clip, pts, height):
    """Returns the stream frame of clip at pts seconds, scaled to height."""
    with tempfile.TemporaryDirectory() as tmp:
        out = os.path.join(tmp, "f.png")
        subprocess.run(["ffmpeg", "-loglevel", "error", "-y", "-ss", f"{pts:.3f}", "-i", clip, "-frames:v", "1", out], check=True)
        im = Image.open(out).convert("RGB")
        return im.resize((im.width * height // im.height, height))


def main():
    """Draws a contact sheet PNG next to every JSON file in the folder."""
    p = argparse.ArgumentParser()
    p.add_argument("dir")
    p.add_argument("--clips")
    a = p.parse_args()
    font = ImageFont.truetype(FONT, 13)
    for path in sorted(glob.glob(os.path.join(a.dir, "*.json"))):
        data = json.load(open(path))
        cols, rows = data["cols"], data["rows"]
        crops = [draw(f, cols, rows, font, f["crab"]) for f in data["frames"]]
        w, h = max(c.width for c in crops), max(c.height for c in crops)
        per = 6
        lines = (len(crops) + per - 1) // per
        src = None
        if a.clips:
            clip = os.path.join(a.clips, os.path.basename(path).split("@")[0] + ".ts")
            src = source(clip, data["frames"][0]["pts"], lines * (h + 4) - 4)
        left = src.width + 8 if src else 0
        sheet = Image.new("RGB", (left + per * (w + 4), lines * (h + 4)), (255, 0, 255))
        if src:
            sheet.paste(src, (0, 0))
        for i, c in enumerate(crops):
            sheet.paste(c, (left + (i % per) * (w + 4), (i // per) * (h + 4)))
        out = path[:-5] + ".png"
        sheet.save(out)
        print(out)


if __name__ == "__main__":
    main()
