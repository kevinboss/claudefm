#!/usr/bin/env python3
"""Reconstructs the crab's pixel-art grid in every frame of the recorded clips, as reference data.

Usage: gold.py CLIPS_DIR OUT_DIR [--only NAME] [--jobs N]

For every CLIPS_DIR/<clip>.ts it writes OUT_DIR/<clip>.json:

    {
      "clip": "boat-fishing", "width": 1920, "height": 1080,
      "pitch": 4.9915,                       stream pixels per crab pixel in the clip's longest run of frames
      "segments": [[0, 549, 4.996], ...],    runs of frames (first, last) and their pitch; the stream can zoom
      "palette": [[r, g, b], ...],           the object's colours
      "paper": [[r, g, b], ...],             background colour near the crab, per frame
      "stats": {...},                        phase and blur figures of the clip
      "frames": [
        {"pts": 0.0,                         seconds from the clip's first frame
         "lx": 870.12, "ly": 731.27,         a grid line pair that moves with the crab, continuous within a segment
         "p": 4.9915,                        this frame's pitch
         "x": 862.31, "y": 741.84,           stream position of the top-left corner of square (0, 0)
         "cols": 44, "rows": 30,             grid size of this frame's area
         "squares": ["..aab..", ...],        one string per row: "." not object, "a" palette[0], "b" palette[1], ...
         "blur": ["..1..", ...]}             "1" where the square is an object square at a motion-blurred edge
      ]
    }

Crab squares: column c, row r of the crab grid covers stream x in [lx + c * pitch, lx + (c + 1) * pitch) and y likewise
from ly. These numbers stay with the crab through the clip, so the hand corrections use them.

Hand corrections: tools/crab/corrections/<clip>.json, when present, holds
    "params":   overrides of min_sat (saturation of a coloured square), dark_min_sat (the same for squares with luma
                under 100), stick_boxes ([[c0, r0, c1, r1, warm, dark], ...]: inside these crab squares, the longest
                one-square-wide upright run, at least five long, of squares whose red exceeds their blue by warm and
                whose luma is under dark, with light squares beside most of it, counts as object, gaps of one square
                bridged: a walking stick; other dark squares in the box more than one square below its top are not
                object; a longer line that contains it and steps to the neighbouring column, always to the same side,
                as a slanted stick does, counts as object instead), flat (largest luma range inside a solid
                square), neutral (whether colourless squares can join the object), gap_jump (whether colourless groups
                one square away from the object join it), paper ([r, g, b] background colour), paper_gap (RGB
                distance from the paper above which a square can be object), lines ([lo, least, gap]: groups of
                light colourless squares that form a line near the object count as object, see light_lines())
    "borrow":   [[first frame, last frame], ...]   for frames where the reading drops parts that the stream still
                shows, such as blurred wings or a propeller: each frame in the range gets the object squares of the
                nearest frame outside the range (the earlier one on a tie), after that frame's other corrections, laid
                on by the crab grid lines lx/ly. A square is taken only where this frame's square is not object, lies
                away from the paper and is within 1.5 SNAP of the taken colour, so parts that moved or vanished stay out
    "add_box":  [[first frame, last frame, c0, r0, c1, r1], ...]   inside these crab squares, groups of at least three
                solid non-object squares away from the paper become object, in their nearest palette colour, however
                far they lie from the crab: for props that move apart from it, such as a fish swinging on a fishing
                line. Smaller groups stay as the reading found them
    "keep_box": [[first frame, last frame, c0, r0, c1, r1], ...]   squares outside all active boxes are not object
    "light_box": [[first frame, last frame, c0, r0, c1, r1], ...]   squares of a light palette colour (luma over
                190) outside all active boxes are not object
    "exclude":  [[first frame, last frame, c0, r0, c1, r1], ...]   squares inside are not object
    "exclude_stream": [[first frame, last frame, x0, y0, x1, y1(, "grey")], ...]   squares whose centre lies inside
                this stream rectangle are not object; with "grey" only squares of a colourless palette colour
    "include":  [[first frame, last frame, c, r, [r, g, b] or null], ...]   sets a square to the nearest palette colour,
                or to not object for null
Corrections apply after the automatic reading: borrow and add_box first, then the removals and include entries.
Stats count the frames and squares they changed.

Square (c, r) of a frame covers stream x in [x + c * p, x + (c + 1) * p) and y likewise. Frames where no
grid is readable have cols = rows = 0. In a frame where the crab holds still, square (c, r) of consecutive frames is
the same crab pixel; in general the crab pixel under square (c, r) is at x + c * pitch, which moves with the crab.
"""

import argparse
import json
import os
import subprocess
import sys
from multiprocessing import Pool

import numpy as np
from scipy import ndimage

W, H = 1920, 1080
HALF_W, HALF_H = 240, 170
MIN_SAT = 45
FLAT = 40
STRONG = 80
PAPER_GAP = 32
REACH = 60
BRIDGES = 2
SNAP = 30
LETTERS = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789"


def decode(path):
    """Yields every frame of a clip as an H x W x 3 uint8 array."""
    p = subprocess.Popen(["ffmpeg", "-loglevel", "error", "-i", path, "-f", "rawvideo", "-pix_fmt", "rgb24", "-"],
                         stdout=subprocess.PIPE)
    n = W * H * 3
    while True:
        b = p.stdout.read(n)
        if len(b) < n:
            break
        yield np.frombuffer(b, np.uint8).reshape(H, W, 3)
    p.wait()


def timestamps(path, count):
    """Returns the presentation time of each frame in seconds from the first, or count frames at 30 fps."""
    out = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v:0", "-show_entries", "packet=pts_time",
                          "-of", "csv=p=0", path], capture_output=True, text=True).stdout.split()
    ts = sorted(float(v) for v in out if v not in ("", "N/A"))
    if len(ts) < count:
        return [i / 30 for i in range(count)]
    return [round(t - ts[0], 4) for t in ts[:count]]


def saturation(a):
    """Returns the difference between the largest and smallest colour channel."""
    a = a.astype(np.int16)
    return a.max(-1) - a.min(-1)


def luma(a):
    """Returns the luma of RGB values on a 0 to 255 scale."""
    a = a.astype(np.float32)
    return a[..., 0] * 0.299 + a[..., 1] * 0.587 + a[..., 2] * 0.114


def crops(path):
    """Decodes a clip and returns its frames cut to a fixed-size area around the coloured pixels, with the areas' offsets."""
    out, offs = [], []
    for f in decode(path):
        s = saturation(f[::4, ::4])
        s[:int(H * 0.13) // 4, int(W * 0.68) // 4:] = 0
        ys, xs = np.nonzero(s > 60)
        if len(xs) < 12:
            if offs:
                cx, cy = offs[-1][0] + HALF_W, offs[-1][1] + HALF_H
            else:
                cx, cy = W // 2, H // 2
        else:
            cx = int((np.percentile(xs, 2) + np.percentile(xs, 98)) / 2 * 4)
            cy = int((np.percentile(ys, 2) + np.percentile(ys, 98)) / 2 * 4)
        x0 = min(max(cx - HALF_W, 0), W - 2 * HALF_W)
        y0 = min(max(cy - HALF_H, 0), H - 2 * HALF_H)
        out.append(f[y0:y0 + 2 * HALF_H, x0:x0 + 2 * HALF_W].copy())
        offs.append((x0, y0))
    return np.stack(out), np.array(offs)


def profiles(c):
    """Returns per-frame edge strength along x and y, counting boundaries that touch a coloured pixel, as the live reader does."""
    outx, outy = [], []
    for k in range(0, len(c), 40):
        a = c[k:k + 40].astype(np.int16)
        s = (a.max(-1) - a.min(-1)) > MIN_SAT
        lum = luma(a).astype(np.int16)
        dx = np.abs(a[:, :, 1:] - a[:, :, :-1]).sum(-1)
        lx = np.abs(lum[:, :, 1:] - lum[:, :, :-1])
        both, one = s[:, :, 1:] & s[:, :, :-1], s[:, :, 1:] ^ s[:, :, :-1]
        outx.append(np.pad(np.where(both, dx, np.where(one, lx, 0)).sum(1), ((0, 0), (1, 0))))
        dy = np.abs(a[:, 1:] - a[:, :-1]).sum(-1)
        ly = np.abs(lum[:, 1:] - lum[:, :-1])
        both, one = s[:, 1:] & s[:, :-1], s[:, 1:] ^ s[:, :-1]
        outy.append(np.pad(np.where(both, dy, np.where(one, ly, 0)).sum(2), ((0, 0), (1, 0))))
    return np.concatenate(outx).astype(np.float64), np.concatenate(outy).astype(np.float64)


def coherence(g, p):
    """Returns the strength (0 to 1) and complex sum of edge profiles g (frames x positions) at period p."""
    i = np.arange(g.shape[-1])
    z = (g * np.exp(2j * np.pi * i / p)).sum(-1)
    return np.abs(z) / np.maximum(g.sum(-1), 1e-9), z


def segments(gx, gy, least=20, change=0.02):
    """Splits a clip into runs of frames with one pitch: the best pitch of each frame, searched from 3.5 to 12 stream
    pixels and taken at half when half scores at least 70% as well, is median-filtered over 15 frames, and a run ends
    where it changes by more than change. Runs shorter than least frames join the run before them."""
    ps = np.arange(3.5, 12.0, 0.02)
    score = np.array([coherence(gx, q)[0] + coherence(gy, q)[0] for q in ps])
    best = ps[score.argmax(0)]
    for t in range(len(best)):
        h = int(np.abs(ps - best[t] / 2).argmin())
        if best[t] / 2 >= 3.5 and score[h, t] >= 0.7 * score[:, t].max():
            best[t] = ps[h]
    m = ndimage.median_filter(best, 15, mode="nearest")
    cuts = [0]
    for t in range(1, len(m)):
        if abs(m[t] - m[cuts[-1]]) > change * m[cuts[-1]]:
            cuts.append(t)
    cuts.append(len(m))
    spans = []
    for a, b in zip(cuts[:-1], cuts[1:]):
        if spans and b - a < least:
            spans[-1] = (spans[-1][0], b)
        else:
            spans.append((a, b))
    if len(spans) > 1 and spans[0][1] - spans[0][0] < least:
        spans[1] = (0, spans[1][1])
        spans.pop(0)
    return spans


def fit_pitch(gx, gy):
    """Returns the pitch that makes the edges of all frames line up best, searched from 3.5 to 12 stream pixels."""
    sub = slice(None, None, 4)

    def score(p):
        return coherence(gx[sub], p)[0].mean() + coherence(gy[sub], p)[0].mean()

    ps = np.arange(3.5, 12.0, 0.01)
    sc = np.array([score(p) for p in ps])
    best = ps[sc.argmax()]
    if best / 2 >= 3.5 and score(best / 2) >= 0.7 * sc.max():
        best /= 2
    fine = np.arange(best - 0.02, best + 0.02, 0.0005)

    def full(p):
        return coherence(gx, p)[0].mean() + coherence(gy, p)[0].mean()

    return float(fine[np.argmax([full(p) for p in fine])])


def unwrap(c, offs, phx, phy, p):
    """Turns per-frame grid phases (modulo p, in stream pixels) into continuous line positions. Between frames, the
    whole-pitch steps along x and y are chosen among the seven nearest each way by how well the previous frame,
    moved by the step, matches the coloured pixels of the next."""
    ux, uy = np.empty(len(c)), np.empty(len(c))
    ux[0], uy[0] = phx[0], phy[0]
    h, w = c.shape[1:3]
    for t in range(1, len(c)):
        bx = phx[t] - ux[t - 1]
        by = phy[t] - uy[t - 1]
        kx0, ky0 = -np.round(bx / p), -np.round(by / p)
        prev, cur = c[t - 1].astype(np.int16), c[t].astype(np.int16)
        mask = (saturation(prev) > MIN_SAT)
        best = None
        ys, xs = np.nonzero(mask)
        for kx in kx0 + np.arange(-3, 4):
            for ky in ky0 + np.arange(-3, 4):
                dx = bx + kx * p
                dy = by + ky * p
                sx = int(round(dx - offs[t][0] + offs[t - 1][0]))
                sy = int(round(dy - offs[t][1] + offs[t - 1][1]))
                yt, xt = ys + sy, xs + sx
                ok = (yt >= 0) & (yt < h) & (xt >= 0) & (xt < w)
                if ok.sum() < 50:
                    continue
                err = np.abs(prev[ys[ok], xs[ok]] - cur[yt[ok], xt[ok]]).sum(-1).mean() + 40 * (1 - ok.mean())
                err += 2 * (abs(kx - kx0) + abs(ky - ky0))
                if best is None or err < best[0]:
                    best = (err, dx, dy)
        if best is None:
            best = (0, bx + kx0 * p, by + ky0 * p)
        ux[t] = ux[t - 1] + best[1]
        uy[t] = uy[t - 1] + best[2]
    return ux, uy


def smooth(u, weight, p):
    """Removes jitter from a line position series with pitch p: frames with weak edges follow their neighbours,
    single-frame outliers take the median of five frames, and runs that stay within 0.2 pixels take their median.
    A frame is no outlier when it lies off that median by part of a pitch but fits the median of the same five frames
    moved by whole pitches towards it. That happens when the crab drifts by part of a pixel each frame and the line
    jumps by whole pitches as the sprite moves, as the plane does."""
    v = u.copy()
    good = weight >= 0.2
    if good.sum() >= 2 and not good.all():
        idx = np.arange(len(u))
        v[~good] = np.interp(idx[~good], idx[good], u[good])
    m = ndimage.median_filter(v, size=5, mode="nearest")
    far = np.abs(v - m) > 0.35
    for t in np.nonzero(far)[0]:
        w = v[max(t - 2, 0):t + 3]
        w = w - p * np.round((w - v[t]) / p)
        part = (v[t] - m[t] + p / 2) % p - p / 2
        if abs(part) > 0.35 and abs(v[t] - np.median(w)) <= 0.35:
            far[t] = False
    v = np.where(far, m, v)
    out = v.copy()
    start = 0
    for t in range(1, len(v) + 1):
        seg = v[start:t + 1] if t < len(v) else None
        if seg is None or seg.max() - seg.min() > 0.2:
            out[start:t] = np.median(v[start:t])
            start = t
    return out


def paper_colour(crop):
    """Returns the most common colour along the edge of a crop, as the live reader finds the paper."""
    e = np.concatenate([crop[0], crop[-1], crop[:, 0], crop[:, -1]]).astype(np.int32)
    key = (e[:, 0] >> 4) << 8 | (e[:, 1] >> 4) << 4 | (e[:, 2] >> 4)
    vals, counts = np.unique(key, return_counts=True)
    sel = e[key == vals[counts.argmax()]]
    return sel.mean(0)


def axis_samples(origin, p, n0, n1, size):
    """Returns, for cells n0..n1-1 along one axis, the pixel indices inside each cell (padded with -1) and the cell edges' pixel indices."""
    inner = []
    for n in range(n0, n1):
        c = origin + (n + 0.5) * p
        half = max(p / 2 - 1.2, 0.9)
        lo, hi = int(np.ceil(c - half - 0.5)), int(np.floor(c + half - 0.5))
        idx = [i for i in range(lo, hi + 1) if 0 <= i < size]
        inner.append(idx)
    k = max(len(i) for i in inner)
    arr = np.full((len(inner), k), -1)
    for j, idx in enumerate(inner):
        arr[j, :len(idx)] = idx
    return arr


def read_cells(crop, ox, oy, p):
    """Reads every grid cell of a crop whose grid has its line through (ox, oy) in crop pixels: the pixel inside the
    cell nearest the cell's per-channel median, the luma range over the pixels, the share of them within SNAP of that
    pixel, and the cell index of the first cell."""
    h, w = crop.shape[:2]
    c0, r0 = int(np.ceil(-ox / p)), int(np.ceil(-oy / p))
    c1, r1 = int(np.floor((w - ox) / p)), int(np.floor((h - oy) / p))
    xs = axis_samples(ox, p, c0, c1, w)
    ys = axis_samples(oy, p, r0, r1, h)
    img = np.concatenate([crop.astype(np.float32), luma(crop)[..., None]], -1)
    img = np.concatenate([img, np.full((h, 1, 4), np.nan, np.float32)], 1)
    img = np.concatenate([img, np.full((1, w + 1, 4), np.nan, np.float32)], 0)
    block = img[ys[:, None, :, None], xs[None, :, None, :]]
    block = block.reshape(len(ys), len(xs), -1, 4)
    centre = np.nanmedian(block[..., :3], axis=2)
    gap = np.linalg.norm(block[..., :3] - centre[:, :, None], axis=-1)
    gap = np.where(np.isnan(gap), np.inf, gap)
    nearest = gap.argmin(2)
    med = np.take_along_axis(block[..., :3], nearest[:, :, None, None], 2)[:, :, 0]
    med = np.where(np.isnan(centre), np.nan, med)
    lum = block[..., 3]
    rng = np.nanmax(lum, 2) - np.nanmin(lum, 2)
    near = np.linalg.norm(block[..., :3] - med[:, :, None], axis=-1) < SNAP
    cover = near.sum(2) / np.maximum((~np.isnan(block[..., 0])).sum(2), 1)
    return med, rng, cover, c0, r0


def reach(seed, allowed, steps):
    """Returns the cells reachable from seed cells through allowed cells within the given number of 8-connected steps."""
    out = seed.copy()
    st = np.ones((3, 3), bool)
    for _ in range(steps):
        grown = ndimage.binary_dilation(out, st) & allowed
        if (grown == out).all():
            break
        out = grown | out
    return out


def aligned(src, dst, key, fill, values=None):
    """Returns an array of frame src's cells laid on frame dst's cells by crab position, with fill where src has no cell."""
    a = src[key] if values is None else values
    rows, cols = dst["med"].shape[:2]
    out = np.full((rows, cols) + a.shape[2:], fill, dtype=float if np.isnan(fill) else a.dtype)
    rr = np.arange(rows) + dst["r0"] - src["r0"]
    cc = np.arange(cols) + dst["c0"] - src["c0"]
    vr = (rr >= 0) & (rr < a.shape[0])
    vc = (cc >= 0) & (cc < a.shape[1])
    out[np.ix_(vr, vc)] = a[np.ix_(rr[vr], cc[vc])]
    return out


def moves_with(med, others):
    """True for cells whose colour shows again, within 40 in RGB and one cell, at the same crab position in at least
    half of the other frames: parts that move with the crab rather than with the scenery."""
    if not others:
        return np.ones(med.shape[:2], bool)
    hits = np.zeros(med.shape[:2])
    for o in others:
        best = np.full(med.shape[:2], np.inf)
        for dy in (-1, 0, 1):
            for dx in (-1, 0, 1):
                sh = np.roll(np.roll(o, dy, 0), dx, 1)
                best = np.fmin(best, np.linalg.norm(med - sh, axis=-1))
        hits += best < 40
    return hits >= len(others) / 2


def clean(flat):
    """True for cells whose four neighbours are all flat: a square of pixel art has flat neighbours, a scenery character
    off the crab's grid leaves mixed cells around it."""
    pad = np.pad(flat, 1, constant_values=True)
    return pad[:-2, 1:-1] & pad[2:, 1:-1] & pad[1:-1, :-2] & pad[1:-1, 2:]


def majority(labels):
    """Returns the most frequent label. On a tie, a palette colour wins over not object (-1)."""
    u, k = np.unique(labels, return_counts=True)
    top = u[k == k.max()]
    return top[-1]


def partial_edge(obj, cover):
    """Marks object squares with a non-object side neighbour where less than half of the pixels match the cell's
    colour. These squares are blur from a neighbouring sprite pixel."""
    p = np.pad(obj, 1)
    edge = obj & ~(p[:-2, 1:-1] & p[2:, 1:-1] & p[1:-1, :-2] & p[1:-1, 2:])
    return edge & (cover < 0.5)


def neighbour_colour(med, sure, r, c, palette):
    """Returns the colour among confident object squares next to (r, c) in sure that lies nearest med, or -1 when
    none lies within 1.5 SNAP of med. This gives a blurred edge square a neighbour's flat colour instead of the
    palette entry nearest its blend."""
    around = sure[max(r - 1, 0):r + 2, max(c - 1, 0):c + 2]
    colours = np.unique(around[around >= 0])
    if len(colours) == 0:
        return -1
    dist = np.linalg.norm(palette[colours] - med, axis=-1)
    return int(colours[dist.argmin()]) if dist.min() <= SNAP * 1.5 else -1


def agrees(a, b):
    """True for cells whose 3 x 3 neighbourhood holds at least three cells labelled in both frames and where at least
    85% of those carry the same label: there the other frame shows the same part of the crab at the same place."""
    both = ((a > -2) & (b > -2)).astype(float)
    same = both * (a == b)
    nb = ndimage.uniform_filter(both, 3, mode="constant") * 9
    ns = ndimage.uniform_filter(same, 3, mode="constant") * 9
    return (nb >= 2.5) & (ns >= 0.85 * nb)


def persists(med, others, limit=15, share=1.0):
    """True for cells whose colour is within limit in RGB at the same crab position in the given share of the other frames."""
    if not others:
        return np.ones(med.shape[:2], bool)
    hits = sum((np.linalg.norm(med - o, axis=-1) < limit).astype(int) for o in others)
    return hits >= share * len(others) - 1e-9


def displaced(ux, uy, t, dist, window=90, count=4):
    """Returns up to count frames within window of frame t, nearest first, where the crab stands at least dist stream
    pixels away from where it stands in frame t."""
    out = []
    for k in range(1, window + 1):
        for s in (t - k, t + k):
            if 0 <= s < len(ux) and np.hypot(ux[s] - ux[t], uy[s] - uy[t]) >= dist:
                out.append(s)
        if len(out) >= count:
            break
    return out[:count]


def across_gap(obj, loose, follows):
    """Returns solid non-paper groups of at least three cells that lie within two cells of the object without touching
    it and whose cells mostly kept their colour at the same crab position while the crab moved against the scenery,
    such as a wing drawn one pixel away from the body."""
    lab, n = ndimage.label(loose & ~obj, np.ones((3, 3), bool))
    if n == 0:
        return np.zeros_like(obj)
    near = ndimage.binary_dilation(obj, np.ones((5, 5), bool))
    idx = np.arange(1, n + 1)
    size = ndimage.sum(np.ones_like(lab), lab, idx)
    touch = ndimage.maximum(near, lab, idx)
    share = ndimage.mean(follows, lab, idx)
    keep = np.zeros(n + 1, bool)
    keep[1:] = (size >= 3) & (touch > 0) & (share >= 0.8)
    return keep[lab]


def load_corrections(name):
    """Returns the hand corrections of a clip from corrections/<clip>.json next to this script, or an empty set."""
    path = os.path.join(os.path.dirname(os.path.abspath(__file__)), "corrections", name + ".json")
    if not os.path.exists(path):
        return {}
    with open(path) as f:
        return json.load(f)


def borrow_source(fix, t, n, seg):
    """Returns the frame whose object squares frame t borrows, or None: the nearest frame in t's pitch segment outside
    the borrow range that covers t, taking the earlier one on a tie."""
    for f0, f1 in fix.get("borrow", []):
        if f0 <= t <= f1:
            options = [s for s in (f0 - 1, f1 + 1) if 0 <= s < n and seg[s] == seg[t]]
            if options:
                return min(options, key=lambda s: abs(s - t))
    return None


def borrow(idx, d, src, src_idx, palette):
    """Returns a frame's labels with the object squares of another frame added, laid on by crab position, where the
    frame's square is not object, lies away from the paper and is within 1.5 SNAP of the other frame's colour."""
    o = aligned(src, d, None, -1, src_idx)
    near = np.linalg.norm(d["med"] - palette[np.maximum(o, 0)], axis=-1) <= 1.5 * SNAP
    return np.where((idx < 0) & (o >= 0) & d["far"] & near, o, idx)


def apply_corrections(fix, t, idx, d, near, palette, lx, ly, p):
    """Applies the hand corrections that cover frame t to a frame's labels, whose cells d holds and whose crab grid
    lines pass through (lx, ly) at pitch p. Groups of at least three solid squares away from the paper inside an active
    add box become object in their nearest palette colour (near). Squares outside every active keep box, inside an
    exclude box, light squares outside every active light box, or squares with their centre inside an exclude_stream
    rectangle become non-object. Include entries set a square to the palette colour nearest the given RGB colour."""
    rows, cols = idx.shape
    c0, r0 = d["c0"], d["r0"]
    cc = np.arange(cols)[None, :] + c0
    rr = np.arange(rows)[:, None] + r0
    out = idx.copy()
    for f0, f1, a0, b0, a1, b1 in fix.get("add_box", []):
        if f0 <= t <= f1:
            hit = (cc >= a0) & (cc <= a1) & (rr >= b0) & (rr <= b1) & d["flat"] & d["far"] & (out < 0)
            groups, count = ndimage.label(hit, np.ones((3, 3), bool))
            sizes = np.r_[0, ndimage.sum(hit, groups, np.arange(1, count + 1))]
            hit = sizes[groups] >= 3
            out[hit] = near[hit]
    grey = np.r_[np.ptp(palette, 1) < 40, False]
    for e in fix.get("exclude_stream", []):
        f0, f1, x0, y0, x1, y1 = e[:6]
        if f0 <= t <= f1:
            cx = lx + (cc + 0.5) * p
            cy = ly + (rr + 0.5) * p
            hit = (cx >= x0) & (cx <= x1) & (cy >= y0) & (cy <= y1)
            if len(e) > 6 and e[6] == "grey":
                hit &= grey[out]
            out[hit] = -1
    boxes = [b for b in fix.get("keep_box", []) if b[0] <= t <= b[1]]
    if boxes:
        inside = np.zeros_like(idx, bool)
        for _, _, a0, b0, a1, b1 in boxes:
            inside |= (cc >= a0) & (cc <= a1) & (rr >= b0) & (rr <= b1)
        out[~inside] = -1
    lights = [b for b in fix.get("light_box", []) if b[0] <= t <= b[1]]
    if lights:
        light = np.r_[luma(palette.astype(float)) > 190, False]
        inside = np.zeros_like(idx, bool)
        for _, _, a0, b0, a1, b1 in lights:
            inside |= (cc >= a0) & (cc <= a1) & (rr >= b0) & (rr <= b1)
        out[light[out] & ~inside] = -1
    for f0, f1, a0, b0, a1, b1 in fix.get("exclude", []):
        if f0 <= t <= f1:
            out[(cc >= a0) & (cc <= a1) & (rr >= b0) & (rr <= b1)] = -1
    for f0, f1, col, row, rgb in fix.get("include", []):
        if f0 <= t <= f1 and 0 <= row - r0 < rows and 0 <= col - c0 < cols:
            k = -1 if rgb is None else int(np.linalg.norm(palette - np.array(rgb), axis=1).argmin())
            out[row - r0, col - c0] = k
    return out


def enclosed(coloured, loose):
    """Returns solid non-paper cells that the coloured cells enclose, such as eyes."""
    holes = ndimage.binary_fill_holes(coloured) & ~coloured
    return holes & loose


def enclosed_dark(obj, flat, med, max_size=6, max_luma=48):
    """Returns small solid dark holes enclosed by obj, such as eyes on dark backgrounds."""
    holes = ndimage.binary_fill_holes(obj) & ~obj
    if not holes.any():
        return holes
    lbl, n = ndimage.label(holes)
    out = np.zeros_like(holes)
    dark = flat & (luma(med) < max_luma)
    for k in range(1, n + 1):
        part = lbl == k
        if part.sum() <= max_size and dark[part].all():
            out |= part
    return out


def is_coral(rgb):
    """True for cells with the crab's coral hue."""
    drb = rgb[..., 0] - rgb[..., 2]
    dgb = rgb[..., 1] - rgb[..., 2]
    return (drb >= 50) & (dgb >= 0.08 * drb) & (dgb <= 0.45 * drb)


def dark_pockets(obj, flat, med, max_w=2, max_h=2, min_wall=4, max_size=6, max_luma=48):
    """Returns small solid dark pockets bounded on three sides by the crab's coral body, such as an eye flush with the
    edge of the head on a dark background."""
    h, w = obj.shape
    coral = obj & is_coral(med)
    top = obj & (med[..., 0] - med[..., 2] >= 35) & (med[..., 0] - med[..., 1] >= 25)
    dark = flat & (luma(med) < max_luma) & ~coral
    if not dark.any() or not coral.any():
        return np.zeros_like(obj)
    vert = np.zeros_like(obj)
    for c in range(w):
        r = 0
        while r < h:
            if not dark[r, c]:
                r += 1
                continue
            r0 = r
            while r < h and dark[r, c]:
                r += 1
            if r - r0 <= max_h and r0 > 0 and r < h and top[r0 - 1, c] and coral[r, c]:
                vert[r0:r, c] = True
    if not vert.any():
        return vert
    cand = np.zeros_like(obj)
    for r, c in zip(*np.nonzero(vert)):
        for side in (-1, 1):
            for d in range(1, max_w + 1):
                wc = c + side * d
                if wc < 0 or wc >= w:
                    break
                if coral[r, wc]:
                    w0 = wc if side > 0 else wc - min_wall + 1
                    w1 = wc + min_wall if side > 0 else wc + 1
                    if w0 >= 0 and w1 <= w and obj[r, w0:w1].all() and coral[r, w0:w1].sum() >= 3:
                        cand[r, c] = True
                    break
                if not vert[r, wc]:
                    break
            if cand[r, c]:
                break
    lbl, n = ndimage.label(cand)
    out = np.zeros_like(obj)
    for k in range(1, n + 1):
        part = lbl == k
        ys, xs = np.nonzero(part)
        if part.sum() <= max_size and ys.max() - ys.min() + 1 >= 2 and xs.max() - xs.min() + 1 >= 2:
            out |= part
    return out & ~obj


def find_twins(sure, seg, near=2, slack=0.03, share=0.8):
    """Returns, for every frame, the other frames of its pitch segment that show the same pose: on the cells within
    near squares of the frame's object, at least share of its sure cells are sure there too and at most slack of those
    differ."""
    n = len(sure)
    flat = sure.reshape(n, -1)
    out = []
    for t in range(n):
        obj = sure[t] >= 0
        if not obj.any():
            out.append([])
            continue
        zone = ndimage.binary_dilation(obj, np.ones((2 * near + 1, 2 * near + 1), bool)).ravel()
        mine = flat[t, zone]
        known = mine > -2
        other = flat[:, zone]
        both = known[None] & (other > -2)
        nb = both.sum(1)
        diff = (both & (other != mine[None])).sum(1)
        ok = (nb >= share * known.sum()) & (diff <= slack * np.maximum(nb, 1))
        ok[t] = False
        ok &= seg == seg[t]
        out.append(list(np.nonzero(ok)[0]))
    return out


def main_parts(obj, size=15, gap=1):
    """Keeps the groups of object squares with at least size squares and the smaller groups within gap squares of them."""
    lab, n = ndimage.label(obj, np.ones((3, 3), bool))
    if n == 0:
        return obj
    sizes = ndimage.sum(np.ones_like(lab), lab, np.arange(1, n + 1))
    big = np.isin(lab, np.nonzero(sizes >= size)[0] + 1)
    if not big.any():
        return obj
    near = ndimage.binary_dilation(big, np.ones((2 * gap + 1, 2 * gap + 1), bool))
    keep = np.unique(lab[near & obj])
    return np.isin(lab, keep[keep > 0])


def light_lines(d, obj, lo, least, gap):
    """Returns the groups of light colourless squares of a frame that form a line: 8-connected groups of squares far
    from the paper with luma over lo and saturation under 30, at least least squares and three rows, at most two
    squares wide on average across their rows, and within gap squares of the object: a fishing line."""
    light = d["far"] & (luma(d["med"]) > lo) & (d["sat"] < 30)
    lab, _ = ndimage.label(light, np.ones((3, 3), bool))
    near = ndimage.binary_dilation(obj, np.ones((2 * gap + 1, 2 * gap + 1), bool))
    out = np.zeros_like(obj)
    for k, box in enumerate(ndimage.find_objects(lab), 1):
        group = lab[box] == k
        rows = group.any(1).sum()
        if group.sum() >= least and rows >= 3 and group.sum() <= 2 * rows and (near[box] & group).any():
            out[box] |= group
    return out


def stick(mask, side, gap=1, least=5, open_share=0.6, step=False):
    """Returns the longest upright line of mask cells one cell wide, bridging gaps of up to gap cells in a column and,
    with step, stepping to the next column any number of times, always to the same side, when it reaches at least least
    rows and at least open_share of its cells have a light cell beside them: a walking stick drawn one square wide,
    upright or slanted."""
    runs = []
    for col in np.nonzero(mask.any(0))[0]:
        ys = np.nonzero(mask[:, col])[0]
        start = ys[0]
        for i in range(1, len(ys) + 1):
            if i == len(ys) or ys[i] - ys[i - 1] > gap + 1:
                runs.append((col, start, ys[i - 1]))
                if i < len(ys):
                    start = ys[i]
    lines = [[r] for r in runs]
    if step:
        for side_step in (-1, 1):
            grow = [[r] for r in runs]
            while grow:
                grow = [line + [b] for line in grow for b in runs
                        if b[0] - line[-1][0] == side_step and 0 <= b[1] - line[-1][2] <= gap + 1]
                lines += grow
    best, best_length = None, 0
    for line in lines:
        length = line[-1][2] - line[0][1] + 1
        cells = np.concatenate([side[r0:r1 + 1, col] for col, r0, r1 in line])
        if length > best_length and cells.mean() >= open_share:
            best, best_length = line, length
    out = np.zeros_like(mask)
    if best_length >= least:
        for col, r0, r1 in best:
            out[r0:r1 + 1, col] = True
    return out


def build_palette(samples):
    """Clusters object colours into a palette: greedy grouping within 20 in RGB, means, merging means closer than 20,
    and dropping groups with less than 0.05% of the samples."""
    q = (samples // 4).astype(np.int32)
    key = q[:, 0] << 12 | q[:, 1] << 6 | q[:, 2]
    vals, inv, counts = np.unique(key, return_inverse=True, return_counts=True)
    means = np.zeros((len(vals), 3))
    np.add.at(means, inv, samples)
    means /= counts[:, None]
    order = np.argsort(-counts)
    centres, weights = [], []
    for i in order:
        c = means[i]
        if centres:
            d = np.linalg.norm(np.array(centres) - c, axis=1)
            j = d.argmin()
            if d[j] < 20:
                w = weights[j]
                centres[j] = (centres[j] * w + c * counts[i]) / (w + counts[i])
                weights[j] = w + counts[i]
                continue
        centres.append(c.copy())
        weights.append(counts[i])
    centres, weights = np.array(centres), np.array(weights, float)
    keep = weights >= max(weights.sum() * 0.0005, 50)
    centres, weights = centres[keep], weights[keep]
    merged = True
    while merged and len(centres) > 1:
        merged = False
        d = np.linalg.norm(centres[:, None] - centres[None], axis=-1)
        np.fill_diagonal(d, 1e9)
        i, j = np.unravel_index(d.argmin(), d.shape)
        if d[i, j] < 20:
            w = weights[i] + weights[j]
            centres[i] = (centres[i] * weights[i] + centres[j] * weights[j]) / w
            weights[i] = w
            centres = np.delete(centres, j, 0)
            weights = np.delete(weights, j)
            merged = True
    order = np.argsort(-weights)
    return np.round(centres[order]).astype(int)


def process(clip_path):
    """Reconstructs the crab in every frame of one clip and returns the JSON document."""
    name = os.path.splitext(os.path.basename(clip_path))[0]
    c, offs = crops(clip_path)
    n = len(c)
    pts = timestamps(clip_path, n)
    gx, gy = profiles(c)
    spans = segments(gx, gy)
    seg = np.zeros(n, int)
    P = np.zeros(n)
    raw_x, raw_y, ux, uy = (np.zeros(n) for _ in range(4))
    pitches = []
    for k, (a, b) in enumerate(spans):
        q = fit_pitch(gx[a:b], gy[a:b])
        pitches.append(q)
        seg[a:b], P[a:b] = k, q
        sx, zx = coherence(gx[a:b], q)
        sy, zy = coherence(gy[a:b], q)
        phx = (np.angle(zx) / (2 * np.pi) * q) % q + offs[a:b, 0]
        phy = (np.angle(zy) / (2 * np.pi) * q) % q + offs[a:b, 1]
        raw_x[a:b], raw_y[a:b] = unwrap(c[a:b], offs[a:b], phx, phy, q)
        ux[a:b], uy[a:b] = smooth(raw_x[a:b], sx, q), smooth(raw_y[a:b], sy, q)

    def near_frames(t, ks):
        """Returns the frames t + k for k in ks that exist and share frame t's pitch segment."""
        return [t + k for k in ks if 0 <= t + k < n and seg[t + k] == seg[t]]

    fix = load_corrections(name)
    prm = dict(min_sat=MIN_SAT, dark_min_sat=255, flat=FLAT, neutral=True, gap_jump=True, paper_gap=PAPER_GAP)
    prm.update(fix.get("params", {}))
    papers = np.array([paper_colour(f) for f in c])
    usual = np.median(papers, 0) if "paper" not in prm else np.array(prm["paper"], float)
    cells = []
    for t in range(n):
        ox, oy = ux[t] - offs[t][0], uy[t] - offs[t][1]
        med, rng, cover, c0, r0 = read_cells(c[t], ox, oy, P[t])
        paper = papers[t] if np.linalg.norm(papers[t] - usual) < 40 else usual
        sat = med.max(-1) - med.min(-1)
        far = np.linalg.norm(med - paper, axis=-1) > prm["paper_gap"]
        flat = rng < prm["flat"]
        cells.append(dict(med=med, rng=rng, cover=cover, c0=c0, r0=r0, paper=paper, sat=sat, far=far, flat=flat))

    for t, d in enumerate(cells):
        near = [aligned(cells[s], d, "med", np.nan) for s in near_frames(t, (-12, -6, 6, 12))]
        d["stable"] = moves_with(d["med"], near)
        d["persist"] = persists(d["med"], [aligned(cells[s], d, "med", np.nan) for s in near_frames(t, (-1, 1))])
        tinted = (d["sat"] > prm["min_sat"]) | (d["sat"] > prm["dark_min_sat"]) & (luma(d["med"]) < 100)
        coloured = d["far"] & ((d["flat"] & tinted) | (d["sat"] > STRONG) & (d["rng"] < 2 * prm["flat"]))
        for a0, b0, a1, b1, warm, dark in prm.get("stick_boxes", []):
            rows, cols = d["med"].shape[:2]
            cc = np.arange(cols)[None, :] + d["c0"]
            rr = np.arange(rows)[:, None] + d["r0"]
            box = (cc >= a0) & (cc <= a1) & (rr >= b0) & (rr <= b1)
            red_blue = d["med"][..., 0] - d["med"][..., 2]
            lum = luma(d["med"])
            light = lum > 150
            side = np.zeros_like(light)
            side[:, 1:] |= light[:, :-1]
            side[:, :-1] |= light[:, 1:]
            dark_warm = box & (red_blue >= warm) & (lum < dark)
            found = stick(dark_warm, side)
            slanted = stick(dark_warm, side, step=True)
            d["stick"] = d.get("stick", np.zeros_like(found)) | found
            d["slanted"] = d.get("slanted", np.zeros_like(found)) | (slanted if (slanted | ~found).all() else found)
            d["stick_box"] = d.get("stick_box", np.zeros_like(found)) | box
            coloured |= found
        loose = d["flat"] & d["far"]
        if not prm["neutral"]:
            loose = coloured | enclosed(coloured, loose)
        cand = loose & (d["stable"] | coloured | clean(d["flat"]))
        obj = reach(coloured, cand, REACH)
        for _ in range(BRIDGES):
            obj = reach(obj | ndimage.binary_dilation(obj, np.ones((3, 3), bool)) & loose, cand, REACH)
        moved = [s for s in displaced(ux, uy, t, 0.8 * P[t]) if seg[s] == seg[t]]
        if moved and prm["gap_jump"]:
            follows = persists(d["med"], [aligned(cells[s], d, "med", np.nan) for s in moved], 30, 0.75)
            obj = reach(obj | across_gap(obj, loose, follows), cand, REACH)
        if "lines" in prm:
            obj = obj | light_lines(d, obj, *prm["lines"])
        obj = obj | enclosed_dark(obj, d["flat"], d["med"])
        obj = obj | dark_pockets(obj, d["flat"], d["med"])
        d["obj"] = obj

    samples = np.concatenate([d["med"][d["obj"] & (d["rng"] < FLAT / 3) & d["persist"]] for d in cells if d["obj"].any()])
    palette = build_palette(samples)

    lab = []
    for t, d in enumerate(cells):
        dist = np.linalg.norm(d["med"][..., None, :] - palette[None, None], axis=-1)
        idx = dist.argmin(-1)
        best = dist.min(-1)
        part = np.sort(dist, -1)
        margin = part[..., 1] - part[..., 0] if palette.shape[0] > 1 else np.full(best.shape, 99.0)
        sure = (d["rng"] < FLAT / 2) & (best < SNAP) & (margin > 6)
        conf = np.where(d["obj"], sure, ~d["far"] & (d["rng"] < FLAT / 2))
        lab.append(dict(idx=np.where(d["obj"], idx, -1), conf=conf, best=best, near=idx))

    win_c0 = min(d["c0"] for d in cells)
    win_r0 = min(d["r0"] for d in cells)
    win_c1 = max(d["c0"] + d["med"].shape[1] for d in cells)
    win_r1 = max(d["r0"] + d["med"].shape[0] for d in cells)
    sure_all = np.full((n, win_r1 - win_r0, win_c1 - win_c0), -3, np.int16)
    raw_all = np.full_like(sure_all, -3)
    for t, d in enumerate(cells):
        rows, cols = d["med"].shape[:2]
        sl = (t, slice(d["r0"] - win_r0, d["r0"] - win_r0 + rows), slice(d["c0"] - win_c0, d["c0"] - win_c0 + cols))
        sure_all[sl] = np.where(lab[t]["conf"], lab[t]["idx"], -2)
        raw_all[sl] = lab[t]["idx"]
    twins = find_twins(sure_all, seg)

    auto = []
    for t, d in enumerate(cells):
        idx = lab[t]["idx"].copy()
        conf = lab[t]["conf"]
        votes = []
        mine = np.where(conf, idx, -2)
        for s in near_frames(t, (-3, -2, -1, 1, 2, 3)):
            o = aligned(cells[s], d, None, -2, np.where(lab[s]["conf"], lab[s]["idx"], -2))
            votes.append(np.where(agrees(mine, o), o, -2))
        rows, cols = idx.shape
        sl = (slice(d["r0"] - win_r0, d["r0"] - win_r0 + rows), slice(d["c0"] - win_c0, d["c0"] - win_c0 + cols))
        tw = twins[t]
        votes += [np.where(agrees(mine, sure_all[s][sl]), sure_all[s][sl], -2) for s in tw]
        v = np.stack(votes) if votes else np.full((1,) + idx.shape, -2)
        raw_tw = np.stack([raw_all[s][sl] for s in tw]) if len(tw) >= 5 else None
        for r, cl in zip(*np.nonzero(~conf)):
            vals = v[:, r, cl]
            vals = vals[vals > -2]
            if len(vals):
                idx[r, cl] = majority(vals)
                continue
            if raw_tw is not None:
                rv = raw_tw[:, r, cl]
                rv = rv[rv > -3]
                if len(rv) >= 5:
                    idx[r, cl] = majority(rv)
                    continue
            if idx[r, cl] >= 0:
                idx[r, cl] = neighbour_colour(d["med"][r, cl], mine, r, cl, palette)
        if "stick" in d:
            dark = np.r_[luma(palette.astype(float)) < 80, False]
            if d["stick"].any():
                below = np.arange(idx.shape[0])[:, None] > np.nonzero(d["stick"].any(1))[0].min() + 1
                idx = np.where(d["stick_box"] & ~d["stick"] & below & dark[idx], -1, idx)
            idx = np.where(d["slanted"], lab[t]["near"], idx)
        idx = np.where(main_parts(idx >= 0), idx, -1)
        auto.append(np.where(partial_edge(idx >= 0, d["cover"]), -1, idx))

    def corrected(t, idx):
        """Returns frame t's labels idx after the hand corrections."""
        return apply_corrections(fix, t, idx, cells[t], lab[t]["near"], palette, ux[t], uy[t], P[t])

    fixed = [corrected(t, auto[t]) for t in range(n)]
    frames, blur_total, obj_total, hand_frames, hand_squares = [], 0, 0, 0, 0
    for t, d in enumerate(cells):
        conf = lab[t]["conf"]
        before = auto[t]
        idx = fixed[t]
        s = borrow_source(fix, t, n, seg)
        if s is not None:
            idx = corrected(t, borrow(before, d, cells[s], fixed[s], palette))
        changed = idx != before
        hand_squares += int(changed.sum())
        hand_frames += int(changed.any())
        blur = (idx >= 0) & ~conf & ~changed
        blur_total += int(blur.sum())
        obj_total += int((idx >= 0).sum())
        ys, xs = np.nonzero(idx >= 0)
        if len(xs) < 20:
            frames.append(dict(pts=pts[t], lx=round(float(ux[t]), 3), ly=round(float(uy[t]), 3), p=round(float(P[t]), 4), x=0, y=0, cols=0, rows=0, squares=[], blur=[]))
            continue
        a0, a1, b0, b1 = xs.min(), xs.max() + 1, ys.min(), ys.max() + 1
        sub = idx[b0:b1, a0:a1]
        bl = blur[b0:b1, a0:a1]
        frames.append(dict(
            pts=pts[t],
            lx=round(float(ux[t]), 3), ly=round(float(uy[t]), 3),
            p=round(float(P[t]), 4),
            x=round(float(ux[t] + (d["c0"] + a0) * P[t]), 3),
            y=round(float(uy[t] + (d["r0"] + b0) * P[t]), 3),
            cols=int(a1 - a0), rows=int(b1 - b0),
            squares=["".join("." if v < 0 else LETTERS[v] for v in row) for row in sub],
            blur=["".join("1" if v else "0" for v in row) for row in bl]))

    within = seg[1:] == seg[:-1]
    dx = np.diff(ux)[within]
    dy = np.diff(uy)[within]
    q = P[1:][within]
    moved = (np.abs(dx) > 0.05) | (np.abs(dy) > 0.05)
    step = np.hypot(dx, dy)[moved]
    fx = np.abs((dx + q / 2) % q - q / 2)
    fy = np.abs((dy + q / 2) % q - q / 2)
    stats = dict(
        frames=n,
        phase_changes=int(moved.sum()),
        phase_change_share=round(float(moved.mean()), 4),
        mean_step_px=round(float(step.mean()), 3) if len(step) else 0.0,
        max_step_px=round(float(step.max()), 3) if len(step) else 0.0,
        fractional_changes=int(((fx > 0.05) | (fy > 0.05)).sum()),
        raw_jitter_px=round(float(np.median(np.abs(np.r_[raw_x - ux, raw_y - uy]))), 3),
        blurred_share=round(blur_total / max(obj_total, 1), 4),
        mean_object_squares=round(obj_total / n, 1),
        hand_frames=hand_frames,
        hand_squares=hand_squares,
    )
    main = int(np.argmax([b - a for a, b in spans]))
    return dict(clip=name, width=W, height=H, pitch=round(pitches[main], 4),
                segments=[[a, b - 1, round(q, 4)] for (a, b), q in zip(spans, pitches)], palette=palette.tolist(),
                paper=[np.round(d["paper"]).astype(int).tolist() for d in cells], stats=stats, frames=frames)


def run(args):
    """Processes one clip and writes its JSON file."""
    path, out = args
    doc = process(path)
    dst = os.path.join(out, doc["clip"] + ".json")
    with open(dst, "w") as f:
        json.dump(doc, f, separators=(",", ":"))
    s = doc["stats"]
    return f"{doc['clip']}: pitch {doc['pitch']} palette {len(doc['palette'])} " + " ".join(f"{k} {v}" for k, v in s.items())


def main():
    """Parses the arguments and processes the clips in parallel."""
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("clips")
    ap.add_argument("out")
    ap.add_argument("--only")
    ap.add_argument("--jobs", type=int, default=3)
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    names = sorted(f for f in os.listdir(a.clips) if f.endswith(".ts"))
    if a.only:
        names = [f for f in names if os.path.splitext(f)[0] == a.only]
    if not names:
        sys.exit("no clips")
    jobs = [(os.path.join(a.clips, f), a.out) for f in names]
    with Pool(min(a.jobs, len(jobs))) as pool:
        for line in pool.imap_unordered(run, jobs):
            print(line, flush=True)


if __name__ == "__main__":
    main()
