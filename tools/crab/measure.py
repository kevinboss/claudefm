#!/usr/bin/env python3
"""Measures the player's crab against the reference frames of tools/crab/gold.py.

Usage: measure.py DUMPS GOLD_DIR CLIPS_DIR [--only NAME] [--from-share F] [--size COLSxROWS] [--diag]

DUMPS holds `claudefm test --size 120x34 --dump DUMPS` output (dump version 2 or later), GOLD_DIR the reference
frames (<clip>.json), CLIPS_DIR the recordings, for their start times. Per clip it prints:

  reader   squares of the reference crab the crab reader missed, read in a wrong colour, and squares it added
           within two squares of the crab, as a share of the reference's squares; and the mean distance between the
           reader's grid and the reference's, in stream pixels
  drawn    quarter blocks of the reference crab, drawn at the player's scale and position, that the terminal shows
           missing or in a wrong colour; blocks in crab colours, and not in the background colour near the crab,
           outside the reference crab; and changes of the drawn crab where the reference does not change, per
           reference block and frame. The reference is drawn shifted by up to one block where that fits better, so
           a position that rounds to the neighbouring block does not count. Then the distance between the drawn
           crab's position and the reference crab's unrounded position, in blocks: the move that fit best plus the
           reference's own rounding, as mean/95th percentile across, down and combined. Rounding alone gives about
           0.25 per axis; a crab drawn behind its true position shows more. Last the colour noise: over reference
           squares whose four neighbours have the same palette colour, the mean RGB distance between the drawn colour
           of the square and that of each neighbour, where a square's drawn colour is the mean of the blocks that
           show it. An even area drawn in one colour gives 0. Then the blocks of thin reference squares that are
           missing or in a wrong colour, as a share of those blocks: squares with at most two object squares among
           their four neighbours, and runs of three or more squares, across or down, one square wide.

Colours count as equal within 36 in RGB. Frames without a reference reading are skipped. With --from-share F only
frames from F times the clip's length on count, for example 0.8 for the last 20%. --size picks the dumps of
another window size than 120x34.

With --diag it also redraws every frame in Python in several ways and prints the drawn figures of each, so the
losses between the reference and the screen can be told apart:

  screen       the terminal's blocks, as above
  ref          the reference squares at the player's placement, each cell reduced to two colours
  refcell      the same with the position rounded to whole cells across
  sprite       the reader's squares drawn as CrabDraw draws them, without the reduction to two colours
  sprite2      the same, reduced to two colours; close to screen when the redrawing matches the player
  cell         sprite2 with the position rounded to whole cells instead of whole blocks
  rows         sprite2 with each block row moved by its own scroll offset
  refgrid      the reader's colours read at the reference squares' centres and drawn at the reference's placement,
               reduced to two colours: the reader's colours without its grid position
  gridcell     the same with the position rounded to whole cells across

Blocks outside the squares in a redrawn cell take the mean colour of the scene samples under them.
"""
import argparse
import json
import os
import subprocess
import sys

import numpy as np
from scipy import ndimage

sys.path.insert(0, os.path.join(os.path.dirname(__file__), '..', 'glyphs'))
import glyphdata
from glyphdata import frames

QUADRANTS = ' ▘▝▀▖▌▞▛▗▚▐▜▄▙▟█'
SAME = 36
SATURATED = 45


def start_time(path):
    """Returns the first video timestamp of a recording, in seconds."""
    out = subprocess.run(['ffprobe', '-v', 'error', '-select_streams', 'v:0', '-show_entries', 'stream=start_time',
                          '-of', 'csv=p=0', path], capture_output=True, text=True, check=True).stdout
    return float(out.strip())


def rgb(c):
    """Splits a packed 0xRRGGBB value into an array of three channels."""
    return np.stack([(c >> 16) & 255, (c >> 8) & 255, c & 255], -1).astype(np.int32)


def far(a, b):
    """True where two RGB arrays differ by more than SAME."""
    return np.sqrt(((a - b) ** 2).sum(-1)) > SAME


def reference_grid(g, palette):
    """Returns the reference squares of one frame as an array of palette rows (-1 for none)."""
    return np.array([[-1 if ch == '.' else ord(ch) - 97 for ch in row] for row in g['squares']], np.int32)


def reader_scores(g, ref, sprite, palette):
    """Counts missed, wrongly coloured and added squares of the reader against one reference frame."""
    p, gx, gy = g['p'], g['x'], g['y']
    rows, cols = ref.shape
    obj = ref >= 0
    cy, cx = np.mgrid[0:rows, 0:cols]
    sx, sy = gx + (cx + 0.5) * p, gy + (cy + 0.5) * p
    rc = np.floor((sx - sprite['x']) / sprite['pitch']).astype(int)
    rr = np.floor((sy - sprite['y']) / sprite['pitch']).astype(int)
    inside = (rc >= 0) & (rr >= 0) & (rc < sprite['cols']) & (rr < sprite['rows'])
    got = np.full(ref.shape, -1)
    got[inside] = sprite['colours'][rr[inside], rc[inside]]
    missed = obj & (got < 0)
    wrong = obj & (got >= 0) & far(rgb(np.maximum(got, 0)), palette[np.maximum(ref, 0)])
    ys, xs = np.nonzero(obj)
    near = np.zeros_like(obj)
    near[max(ys.min() - 2, 0):ys.max() + 3, max(xs.min() - 2, 0):xs.max() + 3] = True
    added = near & ~obj & (got >= 0)
    offset = ((sprite['x'] - gx + p / 2) % p - p / 2, (sprite['y'] - gy + p / 2) % p - p / 2)
    return missed.sum(), wrong.sum(), added.sum(), obj.sum(), np.hypot(*offset)


def drawn_blocks(ch, fg, bg):
    """Returns the colour of every quarter block on screen (rows * 2, cols * 2, 3) and where cells are blocks."""
    rows, cols = ch.shape
    mask = np.full(ch.shape, -1)
    for i, q in enumerate(QUADRANTS):
        mask[ch == ord(q)] = i
    block = mask >= 0
    out = np.zeros((rows * 2, cols * 2, 3), np.int32)
    f, b = rgb(fg), rgb(bg)
    for i in range(4):
        on = (np.maximum(mask, 0) >> i & 1).astype(bool)
        out[i // 2::2, i % 2::2] = np.where(on[..., None], f, b)
    return out, np.repeat(np.repeat(block, 2, 0), 2, 1)


def ideal_blocks(g, ref, info, shape):
    """Draws the reference crab into quarter blocks the way the player places its crab: one stream position per block
    centre and the crab's position rounded to whole blocks, without the scenery's scroll offset. Returns the blocks,
    how far the rounding moved them, in blocks (x, y), and the index of the reference square each block shows
    (row * columns + column, -1 for none)."""
    rows, cols = shape
    p, gx, gy = g['p'], g['x'], g['y']
    ox = (gx - info['crop_x']) * info['scale_x'] + info['offset_x']
    oy = (gy - info['crop_y']) * info['scale_y'] + info['offset_y']
    snap_x, snap_y = round(ox / 2) * 2 - ox, round(oy / 4) * 4 - oy
    by, bx = np.mgrid[0:rows * 2, 0:cols * 2]
    sx, sy = bx * 2 + 1 - snap_x, by * 4 + 2 - snap_y
    fx = (sx - info['offset_x']) / info['scale_x'] + info['crop_x']
    fy = (sy - info['offset_y']) / info['scale_y'] + info['crop_y']
    c, r = np.floor((fx - gx) / p).astype(int), np.floor((fy - gy) / p).astype(int)
    inside = (c >= 0) & (r >= 0) & (c < ref.shape[1]) & (r < ref.shape[0])
    out = np.full((rows * 2, cols * 2), -1)
    out[inside] = ref[r[inside], c[inside]]
    squares = np.full((rows * 2, cols * 2), -1)
    squares[inside] = r[inside] * ref.shape[1] + c[inside]
    return out, (snap_x / 2, snap_y / 4), squares


def shifted(a, dy, dx, fill=-1):
    """Moves a 2-D array by whole elements, filling the edge."""
    out = np.full_like(a, fill)
    h, w = a.shape[:2]
    out[max(dy, 0):h + min(dy, 0), max(dx, 0):w + min(dx, 0)] = a[max(-dy, 0):h + min(-dy, 0), max(-dx, 0):w + min(-dx, 0)]
    return out


def thin_squares(ref):
    """Marks the reference object squares of thin parts: those with at most two object squares among their four
    neighbours, and those in runs of three or more squares, across or down, that are one square wide."""
    obj = ref >= 0
    up, down = shifted(obj, 1, 0, False), shifted(obj, -1, 0, False)
    left, right = shifted(obj, 0, 1, False), shifted(obj, 0, -1, False)
    thin = obj & (up.astype(int) + down + left + right <= 2)
    line = np.array([[0, 1, 0], [0, 1, 0], [0, 1, 0]])
    for narrow, structure in ((obj & ~left & ~right, line), (obj & ~up & ~down, line.T)):
        labels, n = ndimage.label(narrow, structure)
        if n:
            sizes = np.bincount(labels.ravel())
            thin |= (labels > 0) & (sizes[labels] >= 3)
    return thin


def colour_noise(screen, is_block, squares, ref):
    """Returns the summed RGB distance between the drawn colours of neighbouring reference squares, over squares whose
    four neighbours have the same palette colour, and the number of such pairs. squares holds the reference square
    each block shows, as ideal_blocks() returns it; a square's drawn colour is the mean colour of its blocks."""
    shown = (squares >= 0) & is_block
    idx = squares[shown]
    count = np.bincount(idx, minlength=ref.size)
    sums = np.stack([np.bincount(idx, screen[shown][:, k], minlength=ref.size) for k in range(3)], -1)
    colour = (sums / np.maximum(count, 1)[:, None]).reshape(*ref.shape, 3)
    has = (count > 0).reshape(ref.shape)
    steps = ((-1, 0), (1, 0), (0, -1), (0, 1))
    even = has & (ref >= 0)
    for dy, dx in steps:
        even &= shifted(ref, -dy, -dx) == ref
    total, pairs = 0.0, 0
    for dy, dx in steps:
        other = shifted(has, -dy, -dx, False)
        both = even & other
        d = np.sqrt(((colour - shifted(colour, -dy, -dx, 0)) ** 2).sum(-1))
        total += d[both].sum()
        pairs += both.sum()
    return total, pairs


def score_drawn(screen, is_block, drawn, ideal, palette, warm, paper):
    """Scores one frame's screen blocks against the ideal blocks, allowing the ideal to move by up to one block.
    screen holds block colours (rows * 2, cols * 2, 3) and is_block where they are blocks, as drawn_blocks() returns;
    drawn marks the cells the crab was drawn into (rows, cols). Returns (missed blocks, ideal object blocks, extra
    blocks, the chosen move (dy, dx), the moved ideal, where blocks are missed)."""
    drawn_cells = np.repeat(np.repeat(drawn, 2, 0), 2, 1)
    close = np.zeros(ideal.shape, bool)
    for k in np.nonzero(warm)[0]:
        close |= ~far(screen, palette[k])
    best = None
    for dy in (-1, 0, 1):
        for dx in (-1, 0, 1):
            want = shifted(ideal, dy, dx)
            obj = want >= 0
            bad = obj & (~is_block | far(screen, palette[np.maximum(want, 0)]))
            extra = drawn_cells & is_block & ~obj & close & far(screen, paper)
            score = bad.sum() + extra.sum()
            if best is None or score < best[0]:
                best = (score, bad.sum(), obj.sum(), extra.sum(), (dy, dx), want, bad)
    return best[1:]


def blocks_at(colours, ox, oy, pitch, info, shape, cell=False, per_row=False):
    """Places a grid of packed colours (-1 for none) whose square (0, 0) starts at stream (ox, oy) into quarter blocks
    the way CrabDraw does: block centres sample the grid and the grid's position is rounded to whole blocks (whole
    cells in x with cell). With per_row each block row is moved by its own scroll offset."""
    rows, cols = shape
    offs = info['row_offsets']
    by, bx = np.mgrid[0:rows * 2, 0:cols * 2]
    step_x = 4 if cell else 2
    if per_row:
        sample_row = np.clip(((by * 4 + 2) - info['offset_y']).astype(int), 0, len(offs) - 1)
        shift = offs[sample_row] if len(offs) else np.zeros(by.shape)
    else:
        shift = np.zeros(by.shape)
    px = (ox - shift - info['crop_x']) * info['scale_x'] + info['offset_x']
    py = (oy - info['crop_y']) * info['scale_y'] + info['offset_y']
    snap_x = np.round(px / step_x) * step_x - px
    snap_y = round(py / 4) * 4 - py
    sx, sy = bx * 2 + 1 - snap_x, by * 4 + 2 - snap_y
    fx = (sx - info['offset_x']) / info['scale_x'] + info['crop_x'] + shift
    fy = (sy - info['offset_y']) / info['scale_y'] + info['crop_y']
    c, r = np.floor((fx - ox) / pitch).astype(int), np.floor((fy - oy) / pitch).astype(int)
    inside = (c >= 0) & (r >= 0) & (c < colours.shape[1]) & (r < colours.shape[0])
    out = np.full((rows * 2, cols * 2), -1)
    out[inside] = colours[r[inside], c[inside]]
    return out


def pack(a):
    """Packs an (..., 3) RGB array into 0xRRGGBB integers."""
    a = a.astype(np.int64)
    return a[..., 0] << 16 | a[..., 1] << 8 | a[..., 2]


def scene_blocks(samples):
    """Returns the mean colour of the scene samples under every quarter block, packed."""
    h, w = samples.shape[:2]
    return pack(samples.reshape(h // 4, 4, w // 2, 2, 3).mean((1, 3)))


def distance(a, b):
    """CrabDraw's colour distance between packed colours: squared RGB distance plus six times the squared luma one."""
    x, y = rgb(a).astype(np.float64), rgb(b).astype(np.float64)
    dl = (x - y) @ np.array([0.299, 0.587, 0.114])
    return ((x - y) ** 2).sum(-1) + 6 * dl * dl


def two_colours(blocks):
    """Reduces every cell of packed block colours (rows * 2, cols * 2) to the two of its colours that fit best, as
    CrabDraw.TwoColours does."""
    h, w = blocks.shape
    q = blocks.reshape(h // 2, 2, w // 2, 2).transpose(0, 2, 1, 3).reshape(h // 2, w // 2, 4)
    best_err = np.full(q.shape[:2], np.inf)
    best = q.copy()
    for a in range(4):
        for b in range(a + 1, 4):
            ca, cb = q[..., a:a + 1], q[..., b:b + 1]
            da, db = distance(q, ca), distance(q, cb)
            err = np.minimum(da, db).sum(-1)
            err = np.where((ca == cb)[..., 0] & ~(q == ca).all(-1), np.inf, err)
            pick = np.where(da <= db, ca, cb)
            better = err < best_err
            best_err = np.where(better, err, best_err)
            best = np.where(better[..., None], pick, best)
    return best.reshape(h // 2, w // 2, 2, 2).transpose(0, 2, 1, 3).reshape(h, w)


def redraw(actual, actual_block, blocks, scene, reduce):
    """Draws packed block colours (-1 for none) over the screen: cells with any block are redrawn, their other blocks
    taking the scene's colour, optionally reduced to two colours. Returns (screen, is_block, drawn cells)."""
    h, w = blocks.shape
    cells = (blocks >= 0).reshape(h // 2, 2, w // 2, 2).any((1, 3))
    full = np.where(blocks >= 0, blocks, scene)
    if reduce:
        full = two_colours(full)
    on = np.repeat(np.repeat(cells, 2, 0), 2, 1)
    return np.where(on[..., None], rgb(full), actual), actual_block | on, cells


def reference_packed(ref, palette):
    """Returns the reference squares as packed colours, -1 for none."""
    return np.where(ref >= 0, pack(palette[np.maximum(ref, 0)]), -1)


def reader_on_reference(g, ref, sprite):
    """Returns the reader's colours read at the centre of every reference square, packed, -1 for none."""
    p = g['p']
    cy, cx = np.mgrid[0:ref.shape[0], 0:ref.shape[1]]
    rc = np.floor((g['x'] + (cx + 0.5) * p - sprite['x']) / sprite['pitch']).astype(int)
    rr = np.floor((g['y'] + (cy + 0.5) * p - sprite['y']) / sprite['pitch']).astype(int)
    inside = (rc >= 0) & (rr >= 0) & (rc < sprite['cols']) & (rr < sprite['rows'])
    out = np.full(ref.shape, -1)
    out[inside] = sprite['colours'][rr[inside], rc[inside]]
    return out


VARIANTS = ('screen', 'ref', 'refcell', 'sprite', 'sprite2', 'cell', 'rows', 'refgrid', 'gridcell')


def variants(g, ref, palette, info, samples, ch, screen, is_block, dr):
    """Returns the (screen, is_block, drawn) of every --diag variant for one frame."""
    shape = ch.shape
    scene = scene_blocks(samples)
    out = {'screen': (screen, is_block, dr)}
    packed = reference_packed(ref, palette)
    out['ref'] = redraw(screen, is_block, blocks_at(packed, g['x'], g['y'], g['p'], info, shape), scene, True)
    out['refcell'] = redraw(screen, is_block, blocks_at(packed, g['x'], g['y'], g['p'], info, shape, cell=True), scene, True)
    sp = info['sprite']
    if sp is None:
        return out
    args = (sp['colours'], sp['x'], sp['y'], sp['pitch'], info, shape)
    out['sprite'] = redraw(screen, is_block, blocks_at(*args), scene, False)
    out['sprite2'] = redraw(screen, is_block, blocks_at(*args), scene, True)
    out['cell'] = redraw(screen, is_block, blocks_at(*args, cell=True), scene, True)
    out['rows'] = redraw(screen, is_block, blocks_at(*args, per_row=True), scene, True)
    on_ref = reader_on_reference(g, ref, sp)
    out['refgrid'] = redraw(screen, is_block, blocks_at(on_ref, g['x'], g['y'], g['p'], info, shape),
                            scene, True)
    out['gridcell'] = redraw(screen, is_block, blocks_at(on_ref, g['x'], g['y'], g['p'], info, shape, cell=True), scene, True)
    return out


class Drawn:
    """Sums the drawn figures of a run of frames; reset() marks a frame without a reference."""

    def __init__(self):
        """Starts with empty sums."""
        self.sums = dict(missed=0, objects=0, extra=0, frames=0, flicker=0, steady=0, noise=0.0, pairs=0, thin=0,
                         thin_missed=0)
        self.previous = None
        self.errors = []

    def reset(self):
        """Forgets the previous frame, so the next frame counts no changes."""
        self.previous = None

    def add(self, screen, is_block, drawn, ideal, palette, warm, paper, snap=(0, 0), squares=None, ref=None):
        """Scores one frame with score_drawn() and adds it, counting changes against the previous frame. snap is how
        far the rounding moved the ideal, in blocks (x, y); with the move found by score_drawn() it gives the distance
        between the drawn crab and the reference's unrounded position. With squares and ref, the reference square
        each block shows and the reference squares, it adds the frame's colour noise and thin parts."""
        bad, objects, extra, move, want, missed = score_drawn(screen, is_block, drawn, ideal, palette, warm, paper)
        self.errors.append((abs(snap[0] + move[1]), abs(snap[1] + move[0])))
        d = self.sums
        if squares is not None:
            total, pairs = colour_noise(screen, is_block, shifted(squares, *move), ref)
            d['noise'] += total
            d['pairs'] += pairs
            moved = shifted(squares, *move)
            on_thin = (moved >= 0) & thin_squares(ref).ravel()[np.maximum(moved, 0)]
            d['thin'] += on_thin.sum()
            d['thin_missed'] += (on_thin & missed).sum()
        d['missed'] += bad
        d['objects'] += objects
        d['extra'] += extra
        d['frames'] += 1
        if self.previous is not None:
            p_screen, p_block, p_want = self.previous
            steady = (want == p_want) & ((want >= 0) | (p_want >= 0))
            changed = (is_block != p_block) | far(screen, p_screen)
            d['flicker'] += (steady & changed).sum()
            d['steady'] += steady.sum()
        self.previous = (screen, is_block, want)

    def figures(self):
        """Returns missed blocks in percent, extra blocks per frame and flicker in percent."""
        d = self.sums
        return (100 * d['missed'] / max(d['objects'], 1), d['extra'] / max(d['frames'], 1),
                100 * d['flicker'] / max(d['steady'], 1))

    def noise(self):
        """Returns the mean colour noise in RGB, over all pairs of neighbouring squares added."""
        return self.sums['noise'] / max(self.sums['pairs'], 1)

    def thin(self):
        """Returns the share of blocks of thin reference squares that are missing or in a wrong colour, in percent."""
        return 100 * self.sums['thin_missed'] / max(self.sums['thin'], 1)

    def position(self):
        """Returns the mean and 95th percentile of the distance between the drawn crab and the reference's unrounded
        position, in blocks, across (x), down (y) and combined."""
        e = np.array(self.errors or [(0, 0)])
        both = np.hypot(e[:, 0], e[:, 1])
        return [(v.mean(), np.percentile(v, 95)) for v in (e[:, 0], e[:, 1], both)]


def measure(dumps, gold, clips, clip, diag=False, share=0.0):
    """Prints the reader and drawn figures of one clip, and with diag those of every --diag variant. Only frames from
    share times the clip's length on count."""
    ref_data = json.load(open(f'{gold}/{clip}.json'))
    palette = np.array(ref_data['palette'], np.int32)
    warm = (palette.max(1) - palette.min(1)) > SATURATED
    start = start_time(f'{clips}/{clip}.ts')
    reader = np.zeros(5)
    n_reader = 0
    drawn = Drawn()
    diags = {v: Drawn() for v in VARIANTS} if diag else {}
    for pts, crop, samples, ch, fg, bg, dr, info in frames(dumps, clip, extra=True):
        index = round((pts - start) * 30)
        first = share * len(ref_data['frames'])
        g = ref_data['frames'][index] if info and first <= index < len(ref_data['frames']) else None
        ref = reference_grid(g, palette) if g and g['cols'] else None
        if ref is None or not (ref >= 0).any():
            drawn.reset()
            for d in diags.values():
                d.reset()
            continue
        paper = np.array(ref_data['paper'][index], np.int32)
        if info['sprite'] is not None:
            reader += reader_scores(g, ref, info['sprite'], palette)
            n_reader += 1
        screen, is_block = drawn_blocks(ch, fg, bg)
        ideal, snap, squares = ideal_blocks(g, ref, info, ch.shape)
        drawn.add(screen, is_block, dr, ideal, palette, warm, paper, snap, squares, ref)
        if diag:
            made = variants(g, ref, palette, info, samples, ch, screen, is_block, dr)
            for v, d in diags.items():
                if v in made:
                    d.add(*made[v], ideal, palette, warm, paper, snap)
                else:
                    d.reset()
    missed, wrong, added, total, offset = reader
    d_missed, d_extra, d_flicker = drawn.figures()
    print(f'{clip:13s} reader  missed {100 * missed / max(total, 1):5.1f}%  wrong colour {100 * wrong / max(total, 1):5.1f}%  '
          f'added {100 * added / max(total, 1):5.1f}%  grid off {offset / max(n_reader, 1):4.2f} px')
    (xm, x95), (ym, y95), (bm, b95) = drawn.position()
    print(f'{"":13s} drawn   missed {d_missed:5.1f}%  '
          f'extra {d_extra:5.1f}/frame  flicker {d_flicker:5.2f}%  '
          f'off x {xm:4.2f}/{x95:4.2f} y {ym:4.2f}/{y95:4.2f} both {bm:4.2f}/{b95:4.2f} blocks  '
          f'noise {drawn.noise():4.1f}  thin missed {drawn.thin():5.1f}%')
    for v, d in diags.items():
        m, e, f = d.figures()
        (xm, _), (ym, _), _ = d.position()
        print(f'{"":13s} {v:8s}missed {m:5.1f}%  extra {e:5.1f}/frame  flicker {f:5.2f}%  off x {xm:4.2f} y {ym:4.2f}')


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('dumps')
    ap.add_argument('gold')
    ap.add_argument('clips')
    ap.add_argument('--only')
    ap.add_argument('--diag', action='store_true')
    ap.add_argument('--from-share', type=float, default=0.0)
    ap.add_argument('--size', default='120x34')
    a = ap.parse_args()
    glyphdata.COLS, glyphdata.ROWS = map(int, a.size.split('x'))
    for f in sorted(os.listdir(a.gold)):
        clip = f[:-5]
        if f.endswith('.json') and (not a.only or a.only in clip) and os.path.exists(f'{a.dumps}/{clip}@{a.size}.bin'):
            measure(a.dumps, a.gold, a.clips, clip, a.diag, a.from_share)


if __name__ == '__main__':
    main()
