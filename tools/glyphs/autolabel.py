#!/usr/bin/env python3
"""Relabels the cells of dark crops from the shapes of their bright pixels (dots, dashes and vertical strokes) and
writes a .auto file beside each scratch label.

Usage: autolabel.py DUMPS FOLDER

The clips come from $CLAUDEFM_CLIPS, by default the parent of FOLDER. Training prefers the .auto files.
"""
import os, sys

import numpy as np
from scipy import ndimage

from glyphdata import BLOCKS, H, W, crops, frame, grid, stream_crop

DARK = 90
BRIGHT = 45


def shapes(im):
    """Labels the cells of a dark crop from its bright shapes: dots by size and height in the cell, dashes, vertical strokes.
    Returns the labels (None where no simple shape decides) and which cells hold anything bright."""
    cwp, chp = im.shape[1] / W, im.shape[0] / H
    lab, _ = ndimage.label(im > np.median(im) + BRIGHT)
    auto = [[None] * W for _ in range(H)]
    touched = np.zeros((H, W), bool)
    for k, (ys, xs) in enumerate(ndimage.find_objects(lab), 1):
        if (lab[ys, xs] == k).sum() < 2:
            continue
        hgt, wid = ys.stop - ys.start, xs.stop - xs.start
        r0, r1 = int(ys.start / chp), int((ys.stop - 1) / chp)
        c0, c1 = int(xs.start / cwp), int((xs.stop - 1) / cwp)
        touched[r0:r1 + 1, c0:c1 + 1] = True
        cy = (ys.start + ys.stop) / 2 / chp
        r = min(int(cy), H - 1)
        fy = cy - r
        if wid >= 3 and wid >= 1.6 * hgt and hgt <= 3:
            for c in range(c0, c1 + 1):
                if (min(xs.stop, (c + 1) * cwp) - max(xs.start, c * cwp)) / cwp >= 0.4:
                    auto[r][c] = '_' if fy > 0.75 else ('─' if wid >= 2 * cwp else '-')
        elif hgt <= 4 and wid <= 4:
            c = min(int((xs.start + xs.stop) / 2 / cwp), W - 1)
            ch = '.' if fy > 0.62 else ('`' if fy < 0.3 else '•')
            if hgt >= 3 and wid >= 3 and 0.3 <= fy <= 0.7:
                ch = 'o'
            auto[r][c] = ch
        elif wid <= 3 and hgt > 4:
            c = min(int((xs.start + xs.stop) / 2 / cwp), W - 1)
            for rr in range(r0, r1 + 1):
                auto[rr][c] = '|'
    return auto, touched


def main():
    dumps, folder = sys.argv[1], sys.argv[2]
    clips = os.environ.get('CLAUDEFM_CLIPS', os.path.dirname(folder.rstrip('/')))
    done = 0
    for m in crops(folder):
        files = [f for f in (f'{folder}/{m["id"]}_{k}.txt' for k in 'ABCDEFGHIJKLMNOPQRSTUVWXYZ') if os.path.exists(f)]
        if not files:
            continue
        pts, crop, *_ = frame(dumps, m['clip'], m['frame'])
        im = stream_crop(clips, m['clip'], pts, crop, m['c0'], m['r0'])
        if im is None:
            continue
        im = np.asarray(im.convert('L')).astype(float)
        if np.median(im) > DARK:
            continue
        auto, touched = shapes(im)
        player = grid(f'{folder}/{m["id"]}_player.txt')
        for f in files:
            lb = [list(l) for l in grid(f)]
            for r in range(H):
                for c in range(W):
                    if player[r][c] in BLOCKS:
                        continue
                    if auto[r][c]:
                        lb[r][c] = auto[r][c]
                    elif not touched[r, c]:
                        lb[r][c] = ' '
            open(f[:-4] + '.auto', 'w').write('\n'.join(''.join(l) for l in lb) + '\n')
        done += 1
    print(done, 'dark crops labelled')


if __name__ == '__main__':
    main()
