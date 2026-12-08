#!/usr/bin/env python3
"""Trains a smaller network to give the same character scores as a larger one, on every frame of the dumps.

Usage: distill.py DUMPS TEACHER OUT.pt [SIZE]

TEACHER is a model from train.py (.pt) or an exported glyphs.bin. SIZE is the student's four layer widths, comma-separated
(default 8,16,16,24). The last fifth of each clip is held back; the script prints how often student and teacher pick the
same character there.
"""
import os, struct, sys

import numpy as np
import torch

from glyphdata import COLS, ROWS, chars, frames
from net import GlyphNet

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
    dumps, teacher_path, out = sys.argv[1], sys.argv[2], sys.argv[3]
    size = tuple(int(v) for v in (sys.argv[4] if len(sys.argv) > 4 else '8,16,16,24').split(','))
    cs = chars()
    space = cs.index(' ')
    dev = 'cuda' if torch.cuda.is_available() else 'cpu'
    teacher = load_teacher(teacher_path, len(cs)).to(dev).eval()
    train, held = [], []
    for clip in sorted({f.split('@')[0] for f in os.listdir(dumps) if f.endswith(f'@{COLS}x{ROWS}.bin')}):
        samples = [f[2] for f in frames(dumps, clip)]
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
    print(f'held-back frames: same character in {(s == t).float().mean():.1%} of cells, '
          f'{(s[drawn] == t[drawn]).float().mean():.1%} of the cells where the teacher draws one')
    torch.save(net.state_dict(), out)


if __name__ == '__main__':
    main()
