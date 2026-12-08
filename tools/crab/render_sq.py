#!/usr/bin/env python3
"""Draws, for chosen frames of a clip, the stream around the crab, the reference squares, the reader's squares and a
network's squares on the reference grid, side by side at four times the stream's size.

Usage: render_sq.py DUMPS GOLD_DIR CLIPS_DIR CLIP NET.pt FRAME[,FRAME...] OUT.png [--grid gold|reader] [--margin M]

The network runs in hyst mode over every dump frame up to the last one asked for, as evalsq.py runs it.
"""
import argparse
import json
import os
import sys

import numpy as np
from PIL import Image

sys.path.insert(0, os.path.dirname(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'glyphs'))
import evalsq as E
import glyphdata
from gold import decode
from measure import reference_grid, rgb, start_time
from sqnet import load_net

ZOOM = 2


def paint(sprite, x0, y0, w, h, paper):
    """Draws a sprite's squares as flat colour over paper in the stream rectangle (x0, y0, w, h)."""
    out = np.tile(np.array(paper, np.uint8), (h, w, 1))
    if sprite is None:
        return out
    ys, xs = np.mgrid[0:h, 0:w]
    got = E.read_sprite(sprite, xs + x0 + 0.5, ys + y0 + 0.5)
    out[got >= 0] = rgb(got[got >= 0])
    return out


def main():
    ap = argparse.ArgumentParser()
    for k in ('dumps', 'gold', 'clips', 'clip', 'net', 'frames', 'out'):
        ap.add_argument(k)
    ap.add_argument('--grid', default='gold')
    ap.add_argument('--margin', type=int, default=E.MARGIN)
    a = ap.parse_args()
    E.MARGIN = a.margin
    ref = json.load(open(f'{a.gold}/{a.clip}.json'))
    pal = np.array(ref['palette'], np.int32)
    reader = E.NetReader(load_net(a.net, 'cuda:0'), 'hyst', 'cuda:0')
    st = start_time(f'{a.clips}/{a.clip}.ts')
    meta = {round((f[0] - st) * 30): f[-1] for f in glyphdata.frames(a.dumps, a.clip, extra=True)}
    want = sorted(map(int, a.frames.split(',')))
    rows = []
    for t, im in enumerate(decode(f'{a.clips}/{a.clip}.ts')):
        if t > want[-1]:
            break
        if t not in meta:
            continue
        sp = meta[t]['sprite']
        g = ref['frames'][t]
        box = E.warm_box(sp) if sp is not None else None
        if a.grid == 'gold' and g['cols']:
            net = reader.read(im, g['p'], g['x'], g['y'], box)
        elif sp is not None:
            net = reader.read(im, sp['pitch'], sp['x'], sp['y'], box)
        else:
            net = reader.read(None, 0, 0, 0, None)
        if t not in want or not g['cols']:
            continue
        gref = reference_grid(g, pal)
        gold = dict(pitch=g['p'], x=g['x'], y=g['y'], colours=np.where(gref >= 0, (pal[np.maximum(gref, 0)] *
                    [65536, 256, 1]).sum(-1), -1))
        x0, y0 = int(g['x'] - 6 * g['p']), int(g['y'] - 6 * g['p'])
        w, h = int((g['cols'] + 12) * g['p']), int((g['rows'] + 12) * g['p'])
        paper = ref['paper'][t]
        panels = [im[max(y0, 0):y0 + h, max(x0, 0):x0 + w]] + [paint(s, x0, y0, w, h, paper) for s in (gold, sp, net)]
        h2 = min(p.shape[0] for p in panels)
        w2 = min(p.shape[1] for p in panels)
        row = np.concatenate([np.pad(p[:h2, :w2], ((0, 4), (0, 4), (0, 0)), constant_values=255) for p in panels], 1)
        rows.append(row)
    wmax = max(r.shape[1] for r in rows)
    img = np.concatenate([np.pad(r, ((0, 0), (0, wmax - r.shape[1]), (0, 0)), constant_values=255) for r in rows], 0)
    Image.fromarray(img).resize((img.shape[1] * ZOOM // 2, img.shape[0] * ZOOM // 2), Image.NEAREST).save(a.out)


if __name__ == '__main__':
    main()
