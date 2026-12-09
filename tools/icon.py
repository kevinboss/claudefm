#!/usr/bin/env python3
"""Builds the program icon from src/zen.bin: the meditating crab wearing headphones.

Usage: python3 tools/icon.py [--preview DIR]

Writes src/claudefm.ico (16, 24, 32, 48, 64 and 256 px), docs/icon.png,
docs/icon-512.png, docs/social-preview.png (1280x640), packaging/linux/claudefm.png
and, with --preview, one PNG per icon size plus a contact sheet into DIR.
Needs numpy and Pillow.
"""
import argparse, os, struct

import numpy as np
from PIL import Image

ROOT = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..")
SIZES = [16, 24, 32, 48, 64, 256]

BAND, BANDHI, CUP, RIM = (150, 150, 150), (185, 185, 185), (92, 74, 168), (60, 48, 118)
KEY = {"B": (211, 119, 89), "L": (195, 106, 81), "E": (23, 3, 1), "G": BAND, "H": BANDHI, "P": CUP, "R": RIM}

SMALL = [
    "................",
    "................",
    "................",
    "...GGGGGGGGGG...",
    "..G..........G..",
    ".PGBBBBBBBBBBGP.",
    ".PBBEEBBBBEEBBP.",
    ".PBBBBBBBBBBBBP.",
    "BBBBBBBBBBBBBBBB",
    "B.BBBBBBBBBBBB.B",
    "..BBBBBBBBBBBB..",
    "..BLLBBLLBBLLB..",
    "..BB.BB..BB.BB..",
    "..BB.BB..BB.BB..",
    "................",
    "................",
]


def load_pose(path):
    """Reads the first frame of a ZEN1 file as a 2-D array of palette values and the palette."""
    d = open(path, "rb").read()
    assert d[:4] == b"ZEN1"
    p = d[4]
    pal = [tuple(d[5 + 3 * i:8 + 3 * i]) for i in range(p)]
    o = 5 + 3 * p
    w, h, _ = struct.unpack("<HHH", d[o:o + 6])
    o += 7
    g = np.zeros(w * h, int)
    i = 0
    while i < w * h:
        g[i:i + d[o]] = d[o + 1]
        i += d[o]
        o += 2
    return g.reshape(h, w), pal


def head_top(g):
    """Returns the first row whose 16 head columns are at least 12 squares of body."""
    for r in range(g.shape[0]):
        if (g[r, 4:20] == 1).sum() >= 12:
            return r


def draw(g, pal, pad=4):
    """Returns an RGBA array of the crab with headphones, transparent where empty, cropped to the drawing."""
    H, W = g.shape
    img = np.zeros((H + pad, W + 2, 4), np.uint8)
    col = {i + 1: c for i, c in enumerate(pal)}

    def put(r, c, rgb):
        img[r, c] = (*rgb, 255)

    for r in range(H):
        for c in range(W):
            if g[r, c]:
                put(r + pad, c + 1, col[g[r, c]])
    t = head_top(g) + pad
    L, R = 5, 20
    for c in range(L + 3, R - 2):
        put(t - 3, c, BAND)
    for c in range(L + 4, R - 3):
        put(t - 3, c, BANDHI)
    for c in (L + 1, L + 2, R - 2, R - 1):
        put(t - 2, c, BAND)
    for c in (L, R):
        put(t - 1, c, BAND)
    for c in (L - 1, R + 1):
        put(t, c, BAND)
    for r in range(t + 1, t + 5):
        put(r, L - 1, CUP)
        put(r, L - 2, RIM)
        put(r, R + 1, CUP)
        put(r, R + 2, RIM)
    for r, c in ((t + 1, L - 2), (t + 4, L - 2), (t + 1, R + 2), (t + 4, R + 2)):
        img[r, c] = 0
    return crop(img)


def crop(img):
    """Cuts away empty rows and columns around the drawing."""
    ys, xs = np.nonzero(img[:, :, 3])
    return img[ys.min():ys.max() + 1, xs.min():xs.max() + 1]


def from_rows(rows):
    """Turns rows of key letters into an RGBA array; any other character is transparent."""
    img = np.zeros((len(rows), len(rows[0]), 4), np.uint8)
    for r, row in enumerate(rows):
        for c, ch in enumerate(row):
            if ch in KEY:
                img[r, c] = (*KEY[ch], 255)
    return img


def simplify(img):
    """Draws the band as a plain arc: the light top row takes the band colour."""
    img = img.copy()
    img[(img[:, :, :3] == BANDHI).all(axis=2)] = (*BAND, 255)
    return img


def render(art, size):
    """Scales the drawing by the largest whole factor that fits and centres it on a transparent square."""
    h, w = art.shape[:2]
    k = max(1, min(size // w, size // h))
    big = np.kron(art, np.ones((k, k, 1), np.uint8)) if k > 1 else art
    out = np.zeros((size, size, 4), np.uint8)
    y, x = (size - big.shape[0]) // 2, (size - big.shape[1]) // 2
    out[y:y + big.shape[0], x:x + big.shape[1]] = big[:size, :size]
    return Image.fromarray(out)


def icons(full):
    """Returns the images for every icon size: hand-drawn at 16 px, the simplified drawing at 24 px, the full one above."""
    out = {}
    for s in SIZES:
        if s == 16:
            out[s] = render(from_rows(SMALL), s)
        elif s == 24:
            out[s] = render(simplify(full), s)
        else:
            out[s] = render(full, s)
    return out


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--preview", metavar="DIR")
    a = ap.parse_args()
    g, pal = load_pose(os.path.join(ROOT, "src", "zen.bin"))
    full = draw(g, pal)
    im = icons(full)
    im[256].save(os.path.join(ROOT, "src", "claudefm.ico"), sizes=[(s, s) for s in SIZES], append_images=[im[s] for s in SIZES if s != 256])
    im[256].save(os.path.join(ROOT, "docs", "icon.png"))
    im[256].save(os.path.join(ROOT, "packaging", "linux", "claudefm.png"))
    render(full, 512).save(os.path.join(ROOT, "docs", "icon-512.png"))
    bg = Image.new("RGBA", (1280, 640), (24, 24, 27, 255))
    ic = render(full, 480)
    bg.alpha_composite(ic, (400, 80))
    bg.save(os.path.join(ROOT, "docs", "social-preview.png"))
    if a.preview:
        os.makedirs(a.preview, exist_ok=True)
        bgc = (40, 40, 44, 255)
        row1 = sum(s + 16 for s in SIZES) + 16
        row2 = sum(s * 8 + 16 for s in SIZES if s <= 64) + 16
        sheet = Image.new("RGBA", (max(row1, row2), 288 + 512 + 48), bgc)
        for s in SIZES:
            im[s].save(os.path.join(a.preview, f"icon-{s}.png"))
        x = 16
        for s in SIZES:
            sheet.alpha_composite(im[s], (x, 16))
            x += s + 16
        x = 16
        for s in SIZES:
            if s <= 64:
                sheet.alpha_composite(im[s].resize((s * 8, s * 8), Image.NEAREST), (x, 304))
                x += s * 8 + 16
        sheet.save(os.path.join(a.preview, "sheet.png"))

if __name__ == "__main__":
    main()
