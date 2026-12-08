#!/usr/bin/env python3
"""Builds per-square training data on the reference crab grid.

Usage: squares.py CLIPS_DIR GOLD_DIR OUT_DIR [--only NAME] [--jobs N]

For every clip with a reference it writes OUT_DIR/<clip>.npz holding, for each frame with a reference crab, a canvas of
CH x CW squares on that frame's grid, centred on the crab:

    pic      N x CH*S x CW*S x 3 uint8   the stream resampled bilinearly at S x S points per square
    lab      N x CH x CW int16          reference palette index per square, -1 not object
    prev     N x CH x CW int16          the reference two frames earlier, read at each square's centre, -1 none
    blur     N x CH x CW bool           object squares at a motion-blurred edge
    frame    N int                      stream frame index
    grid     N x 3                      pitch, stream x and y of the canvas's top-left corner
    palette  P x 3
"""
import argparse
import json
import os
import sys
from multiprocessing import Pool

import numpy as np
from scipy import ndimage

sys.path.insert(0, os.path.dirname(__file__))
from gold import decode

CH, CW, S = 40, 64, 8


def resample(image, x0, y0, p, rows, cols, s=S):
    """Returns the stream resampled at s x s points per square of a grid of pitch p whose corner is at (x0, y0)."""
    ys = y0 + (np.arange(rows * s) + 0.5) * p / s - 0.5
    xs = x0 + (np.arange(cols * s) + 0.5) * p / s - 0.5
    fy, fx = np.meshgrid(ys, xs, indexing='ij')
    out = np.empty((rows * s, cols * s, 3), np.uint8)
    for c in range(3):
        out[..., c] = np.clip(ndimage.map_coordinates(image[..., c].astype(np.float32), [fy, fx], order=1,
                                                      mode='nearest'), 0, 255).round()
    return out


def squares_of(g):
    """Returns a reference frame's squares as palette indices (-1 none) and its blurred-edge mask."""
    lab = np.array([[-1 if ch == '.' else ord(ch) - 97 for ch in row] for row in g['squares']], np.int16)
    blur = np.array([[ch == '1' for ch in row] for row in g.get('blur', [])], bool) if g.get('blur') else \
        np.zeros(lab.shape, bool)
    return lab, blur


def read_at(g, xs, ys):
    """Returns the palette index of a reference frame at stream points, -1 outside its squares."""
    if not g or not g['cols']:
        return np.full(xs.shape, -1, np.int16)
    lab, _ = squares_of(g)
    c = np.floor((xs - g['x']) / g['p']).astype(int)
    r = np.floor((ys - g['y']) / g['p']).astype(int)
    inside = (c >= 0) & (r >= 0) & (c < lab.shape[1]) & (r < lab.shape[0])
    out = np.full(xs.shape, -1, np.int16)
    out[inside] = lab[r[inside], c[inside]]
    return out


def build(args):
    """Writes the data file of one clip."""
    clips, gold, out, clip = args
    ref = json.load(open(f'{gold}/{clip}.json'))
    frames = ref['frames']
    keep = []
    for t, g in enumerate(frames):
        if g['cols']:
            lab, _ = squares_of(g)
            if (lab >= 0).any():
                keep.append(t)
    n = len(keep)
    data = dict(pic=np.zeros((n, CH * S, CW * S, 3), np.uint8), lab=np.full((n, CH, CW), -1, np.int16),
                prev=np.full((n, CH, CW), -1, np.int16), blur=np.zeros((n, CH, CW), bool),
                frame=np.array(keep), grid=np.zeros((n, 3)))
    slot = {t: k for k, t in enumerate(keep)}
    for t, image in enumerate(decode(f'{clips}/{clip}.ts')):
        if t not in slot:
            continue
        k = slot[t]
        g = frames[t]
        lab, blur = squares_of(g)
        ys, xs = np.nonzero(lab >= 0)
        r0 = int(round((ys.min() + ys.max() + 1) / 2 - CH / 2))
        c0 = int(round((xs.min() + xs.max() + 1) / 2 - CW / 2))
        p = g['p']
        x0, y0 = g['x'] + c0 * p, g['y'] + r0 * p
        data['pic'][k] = resample(image, x0, y0, p, CH, CW)
        data['grid'][k] = p, x0, y0
        rr, cc = np.mgrid[0:CH, 0:CW]
        sr, sc = rr + r0, cc + c0
        inside = (sr >= 0) & (sc >= 0) & (sr < lab.shape[0]) & (sc < lab.shape[1])
        data['lab'][k][inside] = lab[sr[inside], sc[inside]]
        data['blur'][k][inside] = blur[sr[inside], sc[inside]]
        cx, cy = x0 + (cc + 0.5) * p, y0 + (rr + 0.5) * p
        data['prev'][k] = read_at(frames[t - 2] if t >= 2 else None, cx, cy)
    np.savez(f'{out}/{clip}.npz', palette=np.array(ref['palette'], np.int32), **data)
    return clip, n


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('clips')
    ap.add_argument('gold')
    ap.add_argument('out')
    ap.add_argument('--only')
    ap.add_argument('--jobs', type=int, default=3)
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    names = [f[:-3] for f in sorted(os.listdir(a.clips)) if f.endswith('.ts') and (not a.only or a.only in f)
             and os.path.exists(f'{a.gold}/{f[:-3]}.json')]
    with Pool(a.jobs) as pool:
        for clip, n in pool.imap_unordered(build, [(a.clips, a.gold, a.out, c) for c in names]):
            print(f'{clip}: {n} frames', flush=True)


if __name__ == '__main__':
    main()
