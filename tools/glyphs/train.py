#!/usr/bin/env python3
"""Trains the teacher character network on the labelled crops and prints how well it matches the labels on held-out
crops.

Usage: train.py DUMPS FOLDER OUT.pt [HELD]

HELD is a comma-separated list of crop ids to hold out, by default an eighth of the crops. The clips come from
$CLAUDEFM_CLIPS, by default the parent of FOLDER. OUT.pt is then the input of distill.py and export.py.
"""
import os, sys
from concurrent.futures import ThreadPoolExecutor

import numpy as np
import torch
from scipy import ndimage

from glyphdata import BLOCKS, H, W, chars, crops, frame, grid, labels, stream_crop
from net import GlyphNet

MARGIN = 2
SIDE = 0.05
WEIGHT_POWER = 0.25
EPOCHS = 150
DARK_LUMA, DARK_STD, DARK_CHROMA, DARK_BORDER = 50, 12, 25, 3
DARK_LABELS = set(' ■#')
DOTS = set(".•`o:'")
DOT_CONTRAST, DOT_SHIFT = 45, 1.5
MIRROR = {'/': '\\', '\\': '/', '<': '>', '>': '<', '(': ')', ')': '(', '[': ']', ']': '['}


def picture(clips, dumps, m):
    """Returns the stream picture of a crop at 16 x 32 pixels per cell, as crops.py cuts it, without the grid."""
    pts, crop, *_ = frame(dumps, m['clip'], m['frame'])
    return np.asarray(stream_crop(clips, m['clip'], pts, crop, m['c0'], m['r0']).resize((W * 16, H * 32))).astype(float)


def dark(pic):
    """Returns the cells that are fully dark and colourless inside a 3 pixel border: mean BT.709 luma below 50, luma
    deviation below 12 and mean channel spread below 25."""
    y = pic @ np.array([0.2126, 0.7152, 0.0722])
    spread = pic.max(2) - pic.min(2)
    out = np.zeros((H, W), bool)
    b = DARK_BORDER
    for r in range(H):
        for c in range(W):
            cell = (slice(r * 32 + b, (r + 1) * 32 - b), slice(c * 16 + b, (c + 1) * 16 - b))
            out[r, c] = y[cell].mean() < DARK_LUMA and y[cell].std() < DARK_STD and spread[cell].mean() < DARK_CHROMA
    return out


def border_dots(pic, lb):
    """Returns the cell pairs around dots whose centre lies up to 1.5 pixels right of a column border, where the label
    puts a dot in only one of the two cells. Labellers disagree on which of the two cells such a dot belongs to."""
    y = pic @ np.array([0.2126, 0.7152, 0.0722])
    bg = ndimage.median_filter(y[::4, ::4], size=(17, 9))
    bg = np.repeat(np.repeat(bg, 4, 0), 4, 1)[:y.shape[0], :y.shape[1]]
    out = np.zeros((H, W), bool)
    for sign in (1, -1):
        lab, _ = ndimage.label(sign * (y - bg) > DOT_CONTRAST)
        for k, (ys, xs) in enumerate(ndimage.find_objects(lab), 1):
            h, w, inside = ys.stop - ys.start, xs.stop - xs.start, lab[ys, xs] == k
            if not (3 <= w <= 10 and 3 <= h <= 12 and inside.sum() >= 6 and w <= 1.5 * h + 2 and h <= 2.2 * w):
                continue
            wt = np.abs(y - bg)[ys, xs] * inside
            cy = (wt.sum(1) * np.arange(ys.start, ys.stop)).sum() / wt.sum()
            cx = (wt.sum(0) * np.arange(xs.start, xs.stop)).sum() / wt.sum()
            r, c = int(cy // 32), int(round(cx / 16))
            if 1 <= c < W and 0 < cx - c * 16 <= DOT_SHIFT and (lb[r][c - 1] in DOTS) != (lb[r][c] in DOTS):
                out[r, c - 1:c + 1] = True
    return out


def load(dumps, folder, cs, clips):
    """Returns the samples around every labelled crop (with MARGIN cells on each side), the labels (-1 where ignored),
    the player's characters and the crop ids, one entry per label file. Ignored are cells the crab's squares cover,
    block characters, and in the Opus corrections fully dark cells labelled space, ■ or # and dots on a column border.
    Prints how many cells each rule ignores."""
    ci = {c: i for i, c in enumerate(cs)}
    xs, ys, ms, ids = [], [], [], []
    count = dict(drawn=0, block=0, dark=0, dots=0)
    todo = [(m, labels(folder, m['id'])) for m in crops(folder)]
    todo = [(m, files) for m, files in todo if files]
    opus = lambda f: f[-6:] in ('_O.txt', '_T.txt')
    need = [m for m, files in todo if any(map(opus, files))]
    with ThreadPoolExecutor(8) as pool:
        pics = dict(zip([m['id'] for m in need], pool.map(lambda m: picture(clips, dumps, m), need)))
    for m, files in todo:
        fr = frame(dumps, m['clip'], m['frame'])
        s, drawn = fr[2], fr[6][m['r0']:m['r0'] + H, m['c0']:m['c0'] + W]
        pad = np.pad(s, ((MARGIN * 8, MARGIN * 8), (MARGIN * 4, MARGIN * 4), (0, 0)), mode='edge')
        part = pad[m['r0'] * 8:(m['r0'] + H + 2 * MARGIN) * 8, m['c0'] * 4:(m['c0'] + W + 2 * MARGIN) * 4]
        mt = grid(f'{folder}/{m["id"]}_player.txt')
        for f in files:
            lb = grid(f)
            block = np.array([[mt[r][c] in BLOCKS or lb[r][c] in BLOCKS for c in range(W)] for r in range(H)]) & ~drawn
            skip = drawn | block
            count['drawn'] += drawn.sum()
            count['block'] += block.sum()
            if opus(f):
                labelled = np.array([[lb[r][c] in DARK_LABELS for c in range(W)] for r in range(H)])
                dk = dark(pics[m['id']]) & labelled & ~skip
                dots = border_dots(pics[m['id']], lb) & ~skip & ~dk
                skip |= dk | dots
                count['dark'] += dk.sum()
                count['dots'] += dots.sum()
            xs.append(part)
            ys.append([[-1 if skip[r, c] else ci.get(lb[r][c], -1) for c in range(W)] for r in range(H)])
            ms.append([[ci.get(mt[r][c], -1) for c in range(W)] for r in range(H)])
            ids.append(m['id'])
    print(f'ignored cells: {count["drawn"]} under squares, {count["block"]} blocks, {count["dark"]} dark, '
          f'{count["dots"]} dots on a border, of {len(ids) * W * H}')
    return np.stack(xs), np.array(ys), np.array(ms), np.array(ids)


def targets(lb, n):
    """Spreads each label by SIDE onto the cells left and right of it, since labels are often a cell off sideways."""
    t = np.zeros((lb.shape[0], n, H, W), np.float32)
    ok = lb >= 0
    for dc, wt in ((0, 1 - 2 * SIDE), (-1, SIDE), (1, SIDE)):
        sh = np.roll(lb, dc, axis=2)
        sh[:, :, -1 if dc == -1 else 0] = lb[:, :, -1 if dc == -1 else 0]
        sh = np.where(sh >= 0, sh, lb)
        b, r, c = np.nonzero(ok)
        np.add.at(t, (b, sh[b, r, c], r, c), wt)
    return t, ok


def main():
    dumps, folder, out = sys.argv[1], sys.argv[2], sys.argv[3]
    clips = os.environ.get('CLAUDEFM_CLIPS', os.path.dirname(folder.rstrip('/')))
    cs = chars()
    n = len(cs)
    mirror = np.array([cs.index(MIRROR.get(c, c)) for c in cs])
    x, y, mt, ids = load(dumps, folder, cs, clips)
    if len(sys.argv) > 4:
        test = set(sys.argv[4].split(','))
    else:
        rng = np.random.default_rng(0)
        test = set(rng.choice(np.unique(ids), len(np.unique(ids)) // 8, replace=False))
    te = np.array([i in test for i in ids])
    tr = ~te
    xtr = np.concatenate([x[tr], x[tr][:, :, ::-1]])
    ytr = np.concatenate([y[tr], np.where(y[tr] >= 0, mirror[y[tr]], -1)[:, :, ::-1]])
    t, ok = targets(ytr, n)
    freq = np.bincount(ytr[ytr >= 0], minlength=n) + 1
    dev = 'cuda' if torch.cuda.is_available() else 'cpu'
    w = torch.tensor((freq.sum() / freq) ** WEIGHT_POWER, dtype=torch.float32)
    w = (w / w.mean()).view(1, n, 1, 1).to(dev)
    net = GlyphNet(n).to(dev)
    X = torch.tensor(xtr.copy()).permute(0, 3, 1, 2).float().div(255).to(dev)
    T, OK = torch.tensor(t).to(dev), torch.tensor(ok).to(dev)
    bs = 32
    opt = torch.optim.AdamW(net.parameters(), 1e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, 3e-3, total_steps=EPOCHS * ((len(X) + bs - 1) // bs))
    inner = lambda o: o[:, :, MARGIN:MARGIN + H, MARGIN:MARGIN + W]
    for _ in range(EPOCHS):
        net.train()
        perm = torch.randperm(len(X), device=dev)
        for i in range(0, len(perm), bs):
            j = perm[i:i + bs]
            b = len(j)
            xb = (X[j] * (0.85 + 0.3 * torch.rand(b, 1, 1, 1, device=dev)) + 0.05 * torch.randn(b, 1, 1, 1, device=dev)).clamp(0, 1)
            logp = torch.log_softmax(inner(net(xb)), 1)
            loss = -((T[j] * logp * w).sum(1) * OK[j]).sum() / OK[j].sum()
            opt.zero_grad()
            loss.backward()
            opt.step()
            sched.step()
    net.eval()
    with torch.no_grad():
        p = inner(net(torch.tensor(x[te].copy()).permute(0, 3, 1, 2).float().div(255).to(dev))).argmax(1).cpu().numpy()
    yt, okt, sp = y[te], y[te] >= 0, cs.index(' ')
    print(f'held-out crops: network matches the labels in {((p == yt) & okt).sum() / okt.sum():.1%} of cells, '
          f'the player in {((mt[te] == yt) & okt).sum() / okt.sum():.1%}')
    print(f'cells with a character: network {((p == yt) & okt & (yt != sp)).sum() / (okt & (yt != sp)).sum():.1%}, '
          f'player {((mt[te] == yt) & okt & (yt != sp)).sum() / (okt & (yt != sp)).sum():.1%}')
    torch.save(net.state_dict(), out)


if __name__ == '__main__':
    main()
