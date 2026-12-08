#!/usr/bin/env python3
"""Draws check sheets for the crab reference data that gold.py writes.

Usage: gold_sheet.py CLIPS_DIR GOLD_DIR OUT_DIR [--only NAME] [--frames 12,80,...] [--count 6]

Each sheet holds one row per chosen frame with three panels at four times the stream's size: the stream around the
crab, the reconstruction drawn as flat squares on the paper colour, and the stream with the grid drawn over it, where
object squares have a green outline and blurred object squares a yellow one. Magenta lines
mark every fifth crab square, numbered as the hand corrections count them (see gold.py). Without --frames the frames are spread
evenly over the clip, and the two frames where the grid moves furthest are added.
"""

import argparse
import json
import os
import subprocess

import numpy as np
from PIL import Image, ImageDraw

W, H = 1920, 1080
ZOOM = 4
MARGIN = 5
LETTERS = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"


def grab(path, wanted):
    """Returns the frames of a clip with the wanted indices, decoding the clip once."""
    p = subprocess.Popen(["ffmpeg", "-loglevel", "error", "-i", path, "-f", "rawvideo", "-pix_fmt", "rgb24", "-"],
                         stdout=subprocess.PIPE)
    out, n, size = {}, 0, W * H * 3
    last = max(wanted)
    while n <= last:
        b = p.stdout.read(size)
        if len(b) < size:
            break
        if n in wanted:
            out[n] = np.frombuffer(b, np.uint8).reshape(H, W, 3).copy()
        n += 1
    p.kill()
    p.wait()
    return out


def pick(doc, count):
    """Returns frame indices spread over the clip plus the two frames whose grid moves furthest from the previous frame."""
    fr = doc["frames"]
    n = len(fr)
    even = [int(round(v)) for v in np.linspace(5, n - 6, max(count - 2, 1))]
    steps = []
    for t in range(1, n):
        a, b = fr[t - 1], fr[t]
        if a["cols"] and b["cols"]:
            p = b.get("p", doc["pitch"])
            dx = (b["x"] - a["x"] + p / 2) % p - p / 2
            dy = (b["y"] - a["y"] + p / 2) % p - p / 2
            steps.append((abs(dx) + abs(dy), t))
    fast = [t for _, t in sorted(steps, reverse=True) if all(abs(t - e) > 10 for e in even)][:2]
    return sorted(set(even + fast))


def panel_row(doc, t, img):
    """Returns the three panels of frame t side by side."""
    f = doc["frames"][t]
    p = f.get("p", doc["pitch"])
    pal = doc["palette"]
    paper = tuple(doc["paper"][t])
    if not f["cols"]:
        return None
    x0 = int(f["x"] - MARGIN * p)
    y0 = int(f["y"] - MARGIN * p)
    x1 = int(np.ceil(f["x"] + (f["cols"] + MARGIN) * p))
    y1 = int(np.ceil(f["y"] + (f["rows"] + MARGIN) * p))
    x0, y0, x1, y1 = max(x0, 0), max(y0, 0), min(x1, W), min(y1, H)
    crop = Image.fromarray(img[y0:y1, x0:x1]).resize(((x1 - x0) * ZOOM, (y1 - y0) * ZOOM), Image.NEAREST)
    rec = Image.new("RGB", crop.size, paper)
    dr = ImageDraw.Draw(rec)
    grid = crop.copy()
    dg = ImageDraw.Draw(grid, "RGBA")

    def box(c, r):
        """Returns the zoomed rectangle of square (c, r)."""
        ax = (f["x"] + c * p - x0) * ZOOM
        ay = (f["y"] + r * p - y0) * ZOOM
        return [ax, ay, ax + p * ZOOM, ay + p * ZOOM]

    cmin = int(np.floor((x0 - f["x"]) / p))
    cmax = int(np.ceil((x1 - f["x"]) / p))
    rmin = int(np.floor((y0 - f["y"]) / p))
    rmax = int(np.ceil((y1 - f["y"]) / p))
    for c in range(cmin, cmax + 1):
        gx = (f["x"] + c * p - x0) * ZOOM
        dg.line([gx, 0, gx, grid.height], fill=(0, 160, 255, 90))
    for r in range(rmin, rmax + 1):
        gy = (f["y"] + r * p - y0) * ZOOM
        dg.line([0, gy, grid.width, gy], fill=(0, 160, 255, 90))
    lx, ly = f["lx"], f["ly"]
    for k in range(int(np.ceil((x0 - lx) / p)), int((x1 - lx) / p) + 1):
        if k % 5 == 0:
            gx = (lx + k * p - x0) * ZOOM
            dg.line([gx, 0, gx, grid.height], fill=(255, 0, 200, 150))
            dg.text((gx + 2, 2), str(k), fill=(255, 0, 200, 255))
    for k in range(int(np.ceil((y0 - ly) / p)), int((y1 - ly) / p) + 1):
        if k % 5 == 0:
            gy = (ly + k * p - y0) * ZOOM
            dg.line([0, gy, grid.width, gy], fill=(255, 0, 200, 150))
            dg.text((2, gy + 2), str(k), fill=(255, 0, 200, 255))
    for r, row in enumerate(f["squares"]):
        for c, ch in enumerate(row):
            if ch == ".":
                continue
            b = box(c, r)
            dr.rectangle([b[0], b[1], b[2] - 1, b[3] - 1], fill=tuple(pal[LETTERS.index(ch)]))
            blurred = f["blur"][r][c] == "1"
            dg.rectangle([b[0] + 1, b[1] + 1, b[2] - 2, b[3] - 2], outline=(255, 220, 0, 230) if blurred else (0, 230, 0, 160))
    gap = 6
    row_img = Image.new("RGB", (crop.width * 3 + gap * 2, crop.height + 18), (40, 40, 40))
    row_img.paste(crop, (0, 18))
    row_img.paste(rec, (crop.width + gap, 18))
    row_img.paste(grid, (2 * (crop.width + gap), 18))
    ImageDraw.Draw(row_img).text((4, 3), f"{doc['clip']}  frame {t}  pts {f['pts']:.3f}  x {f['x']:.2f}  y {f['y']:.2f}  "
                                          f"{f['cols']}x{f['rows']}  pitch {p}", fill=(255, 255, 255))
    return row_img


def sheet(clips, gold, out, name, frames, count):
    """Writes the sheet of one clip and returns its path."""
    doc = json.load(open(os.path.join(gold, name + ".json")))
    wanted = frames or pick(doc, count)
    imgs = grab(os.path.join(clips, name + ".ts"), set(wanted))
    rows = [r for t in wanted if t in imgs for r in [panel_row(doc, t, imgs[t])] if r is not None]
    width = max(r.width for r in rows)
    sh = Image.new("RGB", (width, sum(r.height + 6 for r in rows)), (20, 20, 20))
    y = 0
    for r in rows:
        sh.paste(r, (0, y))
        y += r.height + 6
    dst = os.path.join(out, name + ".png")
    sh.save(dst)
    return dst


def main():
    """Parses the arguments and writes one sheet per clip."""
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("clips")
    ap.add_argument("gold")
    ap.add_argument("out")
    ap.add_argument("--only")
    ap.add_argument("--frames")
    ap.add_argument("--count", type=int, default=6)
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    names = sorted(os.path.splitext(f)[0] for f in os.listdir(a.gold) if f.endswith(".json"))
    if a.only:
        names = [n for n in names if n == a.only]
    frames = [int(v) for v in a.frames.split(",")] if a.frames else None
    for n in names:
        print(sheet(a.clips, a.gold, a.out, n, frames, a.count), flush=True)


if __name__ == "__main__":
    main()
