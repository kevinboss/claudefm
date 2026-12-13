#!/usr/bin/env python3
"""Scores the per-square crab network against the reference, drawn as the player draws its squares.

Usage: evalsq.py DUMPS GOLD_DIR CLIPS_DIR CLIP[,CLIP...] [--net NAME=PATH:MODE ...] [--size 120x34] [--grid gold|reader]
                 [--from F] [--out FILE] [--margin M] [--crop [--outside] [--thin]]

For every dump frame the network reads the squares around the crab: the reader's coloured squares (saturation over
45) widened by MARGIN squares on every side, on the reference grid of that frame (--grid gold) or on the reader's
own grid (--grid reader). Its decisions form a sprite (colours per square, -1 none) that is drawn with the player's
placement (CrabDraw.Place: whole cells across, whole blocks down, held while within 0.7 of a step) and each cell
reduced to two colours. The same drawing of the reader's own sprite ("port") checks the redrawing against the
player's screen ("player"). Per clip it prints, for the player, the port and the network:

    squares  reference squares missed, read in a wrong colour (over 36 and over 20 in RGB) and added within two
             squares of the crab, as a share of the reference squares
    drawn    measure.py's drawn figures: missed %, extra blocks per frame, flicker %, mean position error (blocks)

Modes: plain takes squares whose object probability is over one half; hyst turns a square on over HIGH and off under
LOW, using the previous frame's decision at the square's centre; hold also keeps a square's colour while the new one
stays within HOLD of it. --from skips dump frames whose stream frame index is lower (a held-out time range).

With --crop and --grid reader the network works as CrabNet.cs does: the region stays within the reader's squares
(the visible section), the pictures are sampled within the section only, and squares outside the region have none.
--outside keeps the reader's squares there instead. --thin also keeps colourless reader squares next to the
network's squares that the network gives at least --thin-floor (0.2, as in CrabNet.cs). Without --net, as for dumps
of the network player, only the player and the port are scored.
"""
import argparse
import json
import os
import sys

import numpy as np
import torch
from scipy import ndimage

sys.path.insert(0, os.path.dirname(__file__))
sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'glyphs'))
import glyphdata
from gold import decode
from measure import (SATURATED, SAME, Drawn, drawn_blocks, far, ideal_blocks, pack, redraw, reference_grid, rgb,
                     scene_blocks, start_time)
from sqnet import STORED, load_net
from squares import resample

MARGIN = 14
CROP = OUTSIDE = THIN = False
THIN_FLOOR = 0.2
HIGH, LOW, HOLD = 0.7, 0.3, 8.0
SNAP_HOLD = 0.7


def warm_box(sprite):
    """Returns the stream rectangle (x0, y0, x1, y1) of the reader's coloured squares, or None."""
    colours = sprite['colours']
    c = rgb(np.maximum(colours, 0))
    warm = (colours >= 0) & ((c.max(-1) - c.min(-1)) > SATURATED)
    if not warm.any():
        return None
    ys, xs = np.nonzero(warm)
    p = sprite['pitch']
    return (sprite['x'] + xs.min() * p, sprite['y'] + ys.min() * p, sprite['x'] + (xs.max() + 1) * p,
            sprite['y'] + (ys.max() + 1) * p)


def place(sprite, info, last):
    """Ports CrabDraw.Place: returns (snap_x, snap_y) and the new held place (x, y, unrounded x, unrounded y)."""
    colours = sprite['colours']
    p = sprite['pitch']
    square = np.ones((3, 3), bool)
    body = ndimage.binary_dilation(ndimage.binary_erosion(colours >= 0, square, border_value=0), square)
    c = rgb(np.maximum(colours, 0))
    warm = (colours >= 0) & ((c.max(-1) - c.min(-1)) > SATURATED)
    if warm.any():
        ys, xs = np.nonzero(warm)
        r0, r1, c0, c1 = ys.min(), ys.max(), xs.min(), xs.max()
    else:
        r0, r1, c0, c1 = 0, colours.shape[0] - 1, 0, colours.shape[1] - 1
    ys, xs = np.nonzero(body[r0:r1 + 1, c0:c1 + 1])
    if len(xs):
        col, row = round(xs.mean() + c0 + 0.5), round(ys.mean() + r0 + 0.5)
    else:
        col, row = (c0 + c1 + 1) // 2, (r0 + r1 + 1) // 2
    at_x = (sprite['x'] + col * p - info['crop_x']) * info['scale_x'] + info['offset_x']
    at_y = (sprite['y'] + row * p - info['crop_y']) * info['scale_y'] + info['offset_y']

    def hold(at, drawn, before):
        kept = drawn + round((at - before) / 4) * 4 if np.isfinite(drawn) else np.nan
        return kept if abs(at - kept) < 4 * SNAP_HOLD else round(at / 4) * 4

    x, y = hold(at_x, last[0], last[2]), hold(at_y, last[1], last[3])
    return (x - at_x, y - at_y), (x, y, at_x, at_y)


def draw_blocks(sprite, info, placed, shape):
    """Ports CrabDraw.Draw's sampling: the packed colour of the sprite under every block centre, -1 none."""
    rows, cols = shape
    snap_x, snap_y = placed
    by, bx = np.mgrid[0:rows * 2, 0:cols * 2]
    sx, sy = bx * 2 + 1 - snap_x, by * 4 + 2 - snap_y
    fx = (sx - info['offset_x']) / info['scale_x'] + info['crop_x']
    fy = (sy - info['offset_y']) / info['scale_y'] + info['crop_y']
    c = np.floor((fx - sprite['x']) / sprite['pitch']).astype(int)
    r = np.floor((fy - sprite['y']) / sprite['pitch']).astype(int)
    col = sprite['colours']
    inside = (c >= 0) & (r >= 0) & (c < col.shape[1]) & (r < col.shape[0])
    out = np.full((rows * 2, cols * 2), -1)
    out[inside] = col[r[inside], c[inside]]
    return out


def scene_fill(mean, ch, fg, bg, dr):
    """Returns the packed colour CrabDraw gives a block without a square: of the scene cell's background and
    foreground (the background alone for spaces and non-block characters), the one closer to the mean scene colour
    under the block. Cells the player drew its crab into take the scene cell of the nearest cell it left alone."""
    from scipy import ndimage
    if dr.any():
        _, (iy, ix) = ndimage.distance_transform_edt(dr, return_indices=True)
        ch, fg, bg = ch[iy, ix], fg[iy, ix], bg[iy, ix]
    blockish = ((ch >= 0x2580) & (ch <= 0x259F) & ~np.isin(ch, [0x2591, 0x2592, 0x2593])) | \
        ((ch >= 0x1FB00) & (ch <= 0x1FBFF)) | ((ch >= 0x1CC00) & (ch <= 0x1CEBF))
    sfg = np.where((ch == 32) | ~blockish, bg, fg)
    big = lambda a: np.repeat(np.repeat(a, 2, 0), 2, 1)
    f, b = big(sfg), big(bg)
    m = rgb(mean).astype(np.float64)

    def dist(c):
        """CrabDraw's colour distance from the mean."""
        d = m - rgb(c)
        dl = d @ np.array([0.299, 0.587, 0.114])
        return (d ** 2).sum(-1) + 6 * dl ** 2
    return np.where(dist(f) < dist(b), f, b)


def read_sprite(sprite, xs, ys):
    """Returns a sprite's packed colours at stream points, -1 outside or none."""
    if sprite is None:
        return np.full(xs.shape, -1)
    c = np.floor((xs - sprite['x']) / sprite['pitch']).astype(int)
    r = np.floor((ys - sprite['y']) / sprite['pitch']).astype(int)
    col = sprite['colours']
    inside = (c >= 0) & (r >= 0) & (c < col.shape[1]) & (r < col.shape[0])
    out = np.full(xs.shape, -1)
    out[inside] = col[r[inside], c[inside]]
    return out


class Squares:
    """Sums square-level figures against the reference."""

    def __init__(self):
        """Starts with empty sums."""
        self.s = np.zeros(5)

    def add(self, g, ref, palette, sprite):
        """Compares a sprite with a reference frame at the centre of every reference square."""
        p = g['p']
        rr, cc = np.mgrid[0:ref.shape[0], 0:ref.shape[1]]
        got = read_sprite(sprite, g['x'] + (cc + 0.5) * p, g['y'] + (rr + 0.5) * p)
        obj = ref >= 0
        want = palette[np.maximum(ref, 0)]
        have = rgb(np.maximum(got, 0))
        both = obj & (got >= 0)
        dist = np.sqrt(((want - have) ** 2).sum(-1))
        ys, xs = np.nonzero(obj)
        near = np.zeros_like(obj)
        near[max(ys.min() - 2, 0):ys.max() + 3, max(xs.min() - 2, 0):xs.max() + 3] = True
        self.s += [(obj & (got < 0)).sum(), (both & (dist > SAME)).sum(), (both & (dist > 20)).sum(),
                   (near & ~obj & (got >= 0)).sum(), obj.sum()]

    def figures(self):
        """Returns missed, wrong over 36, wrong over 20 and added, in percent of the reference squares."""
        return tuple(100 * self.s[:4] / max(self.s[4], 1))


class NetReader:
    """Runs the network frame by frame and keeps its previous decision."""

    def __init__(self, net, mode, dev):
        """Starts without a previous frame."""
        self.net, self.mode, self.dev = net, mode, dev
        self.last = None
        self.squares = []

    def reset(self):
        """Forgets the previous frame."""
        self.last = None

    def read(self, image, p, gx, gy, box, anchor=None, reader=None, crop=None):
        """Returns the network's sprite for the squares of the grid (p, gx, gy) covering box widened by MARGIN, or
        None without a box. With anchor, a stream point, the sprite's square (0, 0) is the grid square holding it, as
        the reader's sprite starts at the section's corner. With reader, the reader's sprite on the same grid, the
        squares are those of the reader's sprite: CROP limits the region to them and samples the picture only within
        crop (x, y, w, h), OUTSIDE keeps the reader's squares outside the region and THIN keeps colourless reader
        squares next to the network's squares."""
        if box is None:
            self.last = None
            return None
        ctx = self.net.layers
        c0 = int(np.floor((box[0] - gx) / p)) - MARGIN - ctx
        r0 = int(np.floor((box[1] - gy) / p)) - MARGIN - ctx
        c1 = int(np.ceil((box[2] - gx) / p)) + MARGIN + ctx
        r1 = int(np.ceil((box[3] - gy) / p)) + MARGIN + ctx
        if reader is not None and CROP:
            c0 = int(round((box[0] - gx) / p)) - MARGIN - ctx
            r0 = int(round((box[1] - gy) / p)) - MARGIN - ctx
            c1 = int(round((box[2] - gx) / p)) + MARGIN + ctx
            r1 = int(round((box[3] - gy) / p)) + MARGIN + ctx
            r0, c0 = max(r0, 0), max(c0, 0)
            r1, c1 = min(r1, reader['rows']), min(c1, reader['cols'])
            if r1 - r0 < 2 * ctx + 1 or c1 - c0 < 2 * ctx + 1:
                self.last = None
                return reader
        rows, cols = r1 - r0, c1 - c0
        self.squares.append(rows * cols)
        x0, y0 = gx + c0 * p, gy + r0 * p
        if reader is not None and CROP and crop is not None:
            cx, cy, cw, ch = crop
            pic = resample(image[cy:cy + ch, cx:cx + cw], x0 - cx, y0 - cy, p, rows, cols, STORED)
        else:
            pic = resample(image, x0, y0, p, rows, cols, STORED)
        rr, cc = np.mgrid[0:rows, 0:cols]
        cx, cy = x0 + (cc + 0.5) * p, y0 + (rr + 0.5) * p
        prev_obj = np.zeros((rows, cols), bool)
        prev_col = np.zeros((rows, cols, 3), np.float32)
        if self.last is not None:
            got = read_sprite(self.last, cx, cy)
            prev_obj = got >= 0
            prev_col = rgb(np.maximum(got, 0)).astype(np.float32) * prev_obj[..., None]
        x = torch.from_numpy(pic).to(self.dev).permute(2, 0, 1)[None].float() / 255
        x = torch.nn.functional.avg_pool2d(x, STORED // self.net.s)
        prev = np.concatenate([prev_obj[..., None], prev_col / 255], -1)
        prev = torch.from_numpy(prev).float().permute(2, 0, 1)[None].to(self.dev)
        with torch.no_grad():
            out = self.net(x, prev)[0].permute(1, 2, 0).cpu().numpy()
        prob = 1 / (1 + np.exp(-out[..., 0]))
        col = out[..., 1:] * 255
        if self.mode == 'plain':
            obj = prob > 0.5
        else:
            obj = np.where(prev_obj, prob > LOW, prob > HIGH)
        if self.mode == 'hold':
            keep = prev_obj & obj & (np.sqrt(((col - prev_col) ** 2).sum(-1)) < HOLD)
            col = np.where(keep[..., None], prev_col, col)
        obj[:ctx] = obj[-ctx:] = False
        obj[:, :ctx] = obj[:, -ctx:] = False
        packed = np.where(obj, pack(np.clip(np.round(col), 0, 255)), -1)
        if reader is not None and CROP:
            full = reader['colours'].astype(np.int64).copy()
            inner = full[r0 + ctx:r1 - ctx, c0 + ctx:c1 - ctx]
            mine = packed[ctx:rows - ctx, ctx:cols - ctx]
            own = np.full(full.shape, -1, np.int64)
            own[r0 + ctx:r1 - ctx, c0 + ctx:c1 - ctx] = mine
            self.last = dict(pitch=p, x=gx, y=gy, colours=own)
            if THIN:
                rc = rgb(np.maximum(inner, 0))
                grey = (inner >= 0) & ((rc.max(-1) - rc.min(-1)) <= SATURATED)
                near = ndimage.binary_dilation(mine >= 0, np.ones((3, 3), bool))
                likely = prob[ctx:rows - ctx, ctx:cols - ctx] >= THIN_FLOOR
                mine = np.where((mine < 0) & grey & near & likely, inner, mine)
            if not OUTSIDE:
                full[:] = -1
            full[r0 + ctx:r1 - ctx, c0 + ctx:c1 - ctx] = mine
            return dict(pitch=p, x=gx, y=gy, colours=full)
        if anchor is not None:
            ac = min(int(np.floor((anchor[0] - gx) / p)), c0)
            ar = min(int(np.floor((anchor[1] - gy) / p)), r0)
            full = np.full((r1 - ar, c1 - ac), -1, packed.dtype)
            full[r0 - ar:, c0 - ac:] = packed
            packed, x0, y0 = full, gx + ac * p, gy + ar * p
        sprite = dict(pitch=p, x=x0, y=y0, colours=packed)
        self.last = sprite
        return sprite


def evaluate(dumps, gold, clips, clip, size, nets, grid, start_frame=0):
    """Returns per reader ('player', 'port' and the given networks) the square and drawn figures of one clip."""
    cols, rows = map(int, size.split('x'))
    glyphdata.COLS, glyphdata.ROWS = cols, rows
    ref = json.load(open(f'{gold}/{clip}.json'))
    palette = np.array(ref['palette'], np.int32)
    warm = (palette.max(1) - palette.min(1)) > SATURATED
    start = start_time(f'{clips}/{clip}.ts')
    meta = []
    crops = {}
    for pts, crop, samples, ch, fg, bg, dr, info in glyphdata.frames(dumps, clip, extra=True):
        meta.append((round((pts - start) * 30), samples, ch, fg, bg, dr, info))
        crops[len(meta) - 1] = crop
    wanted = {m[0]: k for k, m in enumerate(meta)}
    names = ['player', 'port'] + list(nets)
    drawn = {n: Drawn() for n in names}
    squares = {n: Squares() for n in names}
    held = {n: (np.nan, np.nan, np.nan, np.nan) for n in names}
    readers = {n: NetReader(net, mode, 'cuda:0') for n, (net, mode) in nets.items()}
    for t, image in enumerate(decode(f'{clips}/{clip}.ts')):
        if t not in wanted:
            continue
        index, samples, ch, fg, bg, dr, info = meta[wanted[t]]
        sp = info['sprite']
        box = warm_box(sp) if sp is not None else None
        g = ref['frames'][index] if 0 <= index < len(ref['frames']) else None
        gref = reference_grid(g, palette) if g and g['cols'] else None
        valid = gref is not None and (gref >= 0).any() and index >= start_frame
        sprites = {'port': sp}
        for n, reader in readers.items():
            if grid == 'gold' and gref is not None:
                gp, gx, gy = g['p'], g['x'], g['y']
            elif sp is not None:
                gp, gx, gy = sp['pitch'], sp['x'], sp['y']
            else:
                gp = None
            anchor = (sp['x'], sp['y']) if sp is not None else None
            if gp and grid != 'gold' and CROP:
                sprites[n] = reader.read(image, gp, gx, gy, box, anchor, sp, crops[wanted[t]])
            else:
                sprites[n] = reader.read(image, gp, gx, gy, box, anchor) if gp else reader.read(None, 0, 0, 0, None)
        screen, is_block = drawn_blocks(ch, fg, bg)
        scene = scene_fill(scene_blocks(samples), ch, fg, bg, dr)
        on = np.repeat(np.repeat(dr, 2, 0), 2, 1)
        base = np.where(on[..., None], rgb(scene), screen)
        base_block = is_block & ~on
        frames = {'player': (screen, is_block, dr)}
        for n, s in sprites.items():
            if s is None:
                frames[n] = (base, base_block, np.zeros_like(dr))
                continue
            placed, held[n] = place(s, info, held[n])
            blocks = draw_blocks(s, info, placed, ch.shape)
            frames[n] = redraw(base, base_block, blocks, scene, True)
        if not valid:
            for n in names:
                drawn[n].reset()
            continue
        ideal, snap, _ = ideal_blocks(g, gref, info, ch.shape)
        paper = np.array(ref['paper'][index], np.int32)
        for n in names:
            drawn[n].add(*frames[n], ideal, palette, warm, paper, snap)
            squares[n].add(g, gref, palette, sp if n == 'player' else sprites[n])
    out = {}
    for n in names:
        _, _, (pos, _) = drawn[n].position()
        out[n] = dict(squares=squares[n].figures(), drawn=drawn[n].figures() + (pos,))
        if n in readers:
            out[n]['area'] = float(np.mean(readers[n].squares)) if readers[n].squares else 0.0
    return out


def main():
    global MARGIN, CROP, OUTSIDE, THIN, THIN_FLOOR
    ap = argparse.ArgumentParser()
    ap.add_argument('dumps')
    ap.add_argument('gold')
    ap.add_argument('clips')
    ap.add_argument('clip')
    ap.add_argument('--net', action='append', default=[], help='NAME=PATH:MODE')
    ap.add_argument('--size', default='120x34')
    ap.add_argument('--grid', default='gold')
    ap.add_argument('--from', dest='start', type=int, default=0)
    ap.add_argument('--out')
    ap.add_argument('--margin', type=int, default=MARGIN)
    ap.add_argument('--crop', action='store_true', help='region within the reader sprite, pictures within the crop')
    ap.add_argument('--outside', action='store_true', help='keep reader squares outside the region (with --crop)')
    ap.add_argument('--thin', action='store_true', help='keep colourless reader squares next to the network (--crop)')
    ap.add_argument('--thin-floor', type=float, default=THIN_FLOOR,
                    help='with --thin, minimum network probability to keep a colourless reader square')
    a = ap.parse_args()
    MARGIN = a.margin
    CROP, OUTSIDE, THIN, THIN_FLOOR = a.crop, a.outside, a.thin, a.thin_floor
    nets = {}
    for spec in a.net:
        name, rest = spec.split('=')
        path, mode = rest.split(':')
        nets[name] = (load_net(path, 'cuda:0'), mode)
    results = json.load(open(a.out)) if a.out and os.path.exists(a.out) else {}
    for clip in a.clip.split(','):
        r = evaluate(a.dumps, a.gold, a.clips, clip, a.size, nets, a.grid, a.start)
        results[f'{clip}@{a.size}/{a.grid}'] = r
        for n, v in r.items():
            s, d = v['squares'], v['drawn']
            print(f'{clip:15s} {n:10s} sq miss {s[0]:5.1f} wr36 {s[1]:5.1f} wr20 {s[2]:5.1f} add {s[3]:5.1f} | '
                  f'drawn miss {d[0]:5.1f} extra {d[1]:5.1f} flick {d[2]:5.2f} pos {d[3]:4.2f}'
                  + (f' | {v["area"]:.0f} squares' if 'area' in v else ''), flush=True)
        if a.out:
            json.dump(results, open(a.out, 'w'), indent=1, default=float)


if __name__ == '__main__':
    main()
