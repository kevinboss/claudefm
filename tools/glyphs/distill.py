#!/usr/bin/env python3
"""Trains a smaller network to give the same character scores as a larger one, on every frame of the dumps.

Usage: distill.py [--tier TIER] DUMPS TEACHER OUT.pt [SIZE]

DUMPS may be a single folder or comma-separated folders. TEACHER is a model from train.py (.pt) or an exported
glyphs.bin. SIZE is the student's four layer widths, comma-separated (default 8,16,16,24). The last fifth of each clip
is held back; the script prints how often student and teacher pick the same character there.
"""
import argparse, os, struct
from collections import Counter

import numpy as np
import torch

from glyphdata import COLS, ROWS, TIERS, chars, frames
from net import GlyphNet


def is_dark_scene(fr):
    """Returns True when the dump frame's scene background is dark (luma below 128)."""
    ch, bg, drawn = fr[3], fr[5], fr[6]
    non_blk = (~drawn) & ~((ch >= 0x2580) & (ch <= 0x259F)) & (ch != 32)
    scene_bg = Counter(bg[non_blk].tolist()).most_common(1)[0][0] if non_blk.any() else Counter(bg.ravel().tolist()).most_common(1)[0][0]
    bg_luma = 0.299 * ((scene_bg >> 16) & 255) + 0.587 * ((scene_bg >> 8) & 255) + 0.114 * (scene_bg & 255)
    return bg_luma < 128

STEPS = 256000
BATCH = 8
SPACE_PENALTY = 1.0


def load_teacher(path, n):
    """Loads a model saved by train.py, or the weights of an exported glyphs.bin."""
    if not path.endswith('.bin'):
        net = GlyphNet(n)
        net.load_state_dict(torch.load(path))
        return net
    d = open(path, 'rb').read()
    o = 8 + 4 * struct.unpack_from('<i', d, 4)[0]
    count, = struct.unpack_from('<i', d, o)
    o += 4
    convs = []
    for _ in range(count):
        kind, oc, ic, k, _ = struct.unpack_from('<5i', d, o)
        o += 20
        if kind == 1:
            continue
        o += 4
        w = np.frombuffer(d, np.float32, oc * ic * k * k, o).reshape(oc, ic, k, k)
        o += 4 * w.size
        b = np.frombuffer(d, np.float32, oc, o)
        o += 4 * oc
        convs.append((w, b))
    net = GlyphNet(n, tuple(w.shape[0] for w, _ in convs[:4]))
    for m, (w, b) in zip([net.c1, net.c2, net.c3, net.c4, net.head], convs):
        m.weight.data = torch.tensor(w.copy())
        m.bias.data = torch.tensor(b.copy())
    return net


def decide(scores, space):
    """Returns the character index each cell gets, with the player's penalty on space."""
    s = scores.clone()
    s[:, space] -= SPACE_PENALTY
    return s.argmax(1)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--tier', choices=TIERS, default='quadrants')
    ap.add_argument('dumps')
    ap.add_argument('teacher')
    ap.add_argument('out')
    ap.add_argument('size', nargs='?', default='8,16,16,24')
    args = ap.parse_args()
    size = tuple(int(v) for v in args.size.split(','))
    cs = chars(args.tier)
    space = cs.index(' ')
    dev = 'cuda' if torch.cuda.is_available() else 'cpu'
    teacher = load_teacher(args.teacher, len(cs)).to(dev).eval()
    train, held = [], []
    seen = set()
    for folder in args.dumps.split(','):
        for clip in sorted({f.split('@')[0] for f in os.listdir(folder) if f.endswith(f'@{COLS}x{ROWS}.bin')}):
            if clip in seen:
                continue
            seen.add(clip)
            samples = [255 - f[2] if is_dark_scene(f) else f[2] for f in frames(folder, clip)]
            cut = len(samples) * 4 // 5
            train += samples[:cut]
            held += samples[cut:]
    xtrain, xheld = torch.tensor(np.stack(train)).to(dev), torch.tensor(np.stack(held)).to(dev)
    prep = lambda x: x.permute(0, 3, 1, 2).float().div(255)
    torch.manual_seed(0)
    net = GlyphNet(len(cs), size).to(dev)
    opt = torch.optim.AdamW(net.parameters(), 2e-3, weight_decay=1e-5)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, 3e-3, total_steps=STEPS)
    for step in range(STEPS):
        x = prep(xtrain[torch.randint(0, len(xtrain), (BATCH,), device=dev)])
        if step % 2:
            x = x.flip(3)
        with torch.no_grad():
            target = teacher(x)
        loss = ((net(x) - target) ** 2).mean()
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
    net.eval()
    with torch.no_grad():
        t = torch.cat([decide(teacher(prep(xheld[i:i + 16])), space) for i in range(0, len(xheld), 16)])
        s = torch.cat([decide(net(prep(xheld[i:i + 16])), space) for i in range(0, len(xheld), 16)])
    drawn = t != space
    print(f'[{args.tier}] held-back frames ({len(seen)} clips): same character in {(s == t).float().mean():.1%} of cells, '
          f'{(s[drawn] == t[drawn]).float().mean():.1%} of the cells where the teacher draws one')
    torch.save(net.state_dict(), args.out)


if __name__ == '__main__':
    main()
