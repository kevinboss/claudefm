#!/usr/bin/env python3
"""The per-square crab network and its training on squares.py data.

Usage: sqnet.py DATA_DIR OUT.pt [--width 32] [--layers 4] [--s 8] [--prev] [--steps N] [--hold-out]
                [--teacher T.pt] [--extra GLOB] [--neutral W] [--smooth W] [--thin W] [--ring]
                [--shard-gb GB] [--shard-steps N]

The network reads the stream resampled at S x S points per square of the crab's pixel grid and gives, per square, an
object logit and an RGB colour. A strided convolution turns each square's points into features; 3 x 3 convolutions
over squares then let every square see its neighbours (one square more per layer). With --prev it also reads the
previous frame's decision per square (object, RGB), trained on the reference two frames earlier with noise.

It trains on the sixteen clips in DATA_DIR and on the data files the pattern --extra matches. With --hold-out it uses
the first 80% of every clip's frames only. With --teacher it trains on the outputs of another network instead of the
reference (distillation). --neutral weighs the object cross-entropy of colourless object squares (fishing line, stick)
W times. --smooth adds W times the mean colour difference between neighbouring object squares of the same reference
colour to the loss. --thin weighs the object cross-entropy of the squares of thin parts (see thin_squares()) W times,
and with --ring also that of the squares next to them that are not object. --shard-gb caps the GPU memory used for
training frames (default 4 GB, or 0 to load all frames at once) by keeping one mixed shard on the GPU at a time. The
script memory-maps uncompressed .npz files on disk and loads a new shard across all clips every --shard-steps steps
(default 2000).
"""
import argparse
import glob
import os
import struct
import time
import zipfile

import numpy as np
import torch
import torch.nn as nn
import torch.nn.functional as F

CLIPS = ['binoculars', 'boat-fishing', 'boat-rowing', 'cabin', 'camera', 'campfire', 'cycling', 'glasses-walk',
         'hat-walk', 'ice-skating', 'plane-night', 'reading', 'skiing', 'snow-globe', 'snow-walk', 'snowboard']
STORED = 8


class SqNet(nn.Module):
    """Maps S x S points per square to an object logit and RGB per square."""

    def __init__(self, width=32, layers=4, s=8, prev=False, stem=None):
        """Builds a stem of width stem (default width) and layers 3 x 3 convolutions of width channels."""
        super().__init__()
        self.s, self.prev, self.width, self.layers = s, prev, width, layers
        stem = stem or width
        self.stem = nn.Sequential(nn.Conv2d(3, stem, s, s, bias=False), nn.BatchNorm2d(stem), nn.ReLU(inplace=True))
        body = []
        cin = stem + (4 if prev else 0)
        for _ in range(layers):
            body += [nn.Conv2d(cin, width, 3, 1, 1, bias=False), nn.BatchNorm2d(width), nn.ReLU(inplace=True)]
            cin = width
        self.body = nn.Sequential(*body)
        self.head = nn.Conv2d(width, 4, 1)
        self.cfg = dict(width=width, layers=layers, s=s, prev=prev, stem=stem)

    def forward(self, pic, prev=None):
        """pic: B x 3 x H*S x W*S in [0, 1], prev: B x 4 x H x W. Returns B x 4 x H x W: logit, RGB in [0, 1]."""
        x = self.stem(pic - 0.5)
        if self.prev:
            x = torch.cat([x, prev - 0.5], 1)
        out = self.head(self.body(x))
        return torch.cat([out[:, :1], torch.sigmoid(out[:, 1:])], 1)

    def macs_per_square(self):
        """Returns the multiply-adds per square of one forward pass."""
        total = 0
        for m in self.modules():
            if isinstance(m, nn.Conv2d):
                total += m.in_channels * m.out_channels * m.kernel_size[0] * m.kernel_size[1]
        return total


def load_net(path, dev):
    """Loads a network saved by this script."""
    d = torch.load(path, map_location=dev)
    net = SqNet(**d['cfg']).to(dev)
    net.load_state_dict(d['state'])
    net.eval()
    return net


def to_input(pic, s):
    """Turns stored uint8 pictures (B x H*8 x W*8 x 3) into network input at s points per square."""
    x = pic.permute(0, 3, 1, 2).float() / 255
    return F.avg_pool2d(x, STORED // s) if s != STORED else x


def open_npy(zf, path, name):
    """Memory-maps a stored .npy member of an uncompressed .npz archive, or loads it if compressed."""
    info = zf.getinfo(f'{name}.npy')
    if info.compress_type != zipfile.ZIP_STORED:
        with zf.open(info) as f:
            return np.lib.format.read_array(f)
    with open(path, 'rb') as raw:
        raw.seek(info.header_offset + 26)
        name_len, extra_len = struct.unpack('<HH', raw.read(4))
        raw.seek(info.header_offset + 30 + name_len + extra_len)
        v = np.lib.format.read_magic(raw)
        if v == (1, 0):
            shape, fortran, dtype = np.lib.format.read_array_header_1_0(raw)
        elif v == (2, 0):
            shape, fortran, dtype = np.lib.format.read_array_header_2_0(raw)
        else:
            shape, fortran, dtype = np.lib.format.read_array_header_3_0(raw)
        offset = raw.tell()
    return np.memmap(path, dtype=dtype, mode='r', offset=offset, shape=shape, order='F' if fortran else 'C')


class Data:
    """Clips of squares.py data, kept on the GPU in mixed shards capped at shard_gb."""

    def __init__(self, paths, dev, hold_out=False, shard_gb=4.0, seed=0):
        """Maps the clips on disk and loads the first mixed shard onto the GPU. With hold_out, only the first 80% of
        each clip's frames count for training."""
        self.clips, self.all_pick = [], []
        self.gen = torch.Generator().manual_seed(seed)
        self.order, self.cursor = [], 0
        for i, path in enumerate(paths):
            with zipfile.ZipFile(path) as zf:
                pic = open_npy(zf, path, 'pic')
                lab = open_npy(zf, path, 'lab')
                prev = open_npy(zf, path, 'prev')
                pal = np.array(open_npy(zf, path, 'palette'), dtype=np.float32) / 255
            self.clips.append((pic, lab, prev, pal))
            last = int(len(pic) * 0.8) if hold_out else len(pic)
            self.all_pick += [(i, k) for k in range(last)]
        h_px, w_px, c = self.clips[0][0].shape[1:]
        h_sq, w_sq = self.clips[0][1].shape[1:]
        frame_bytes = h_px * w_px * c + 2 * 4 * h_sq * w_sq * 4
        total = len(self.all_pick)
        self.shard_size = total if shard_gb <= 0 else max(1, min(total, int(shard_gb * (1024 ** 3) // frame_bytes)))
        self.sharded = self.shard_size < total
        self.pic = torch.empty((self.shard_size, h_px, w_px, c), dtype=torch.uint8, device=dev)
        self.t = torch.empty((self.shard_size, 4, h_sq, w_sq), dtype=torch.float32, device=dev)
        self.pt = torch.empty((self.shard_size, 4, h_sq, w_sq), dtype=torch.float32, device=dev)
        self.count = 0
        self.load_shard()

    def load_shard(self):
        """Loads the next mixed shard of frames from all clips onto the GPU."""
        need = self.shard_size
        picked = []
        while need > 0:
            if self.cursor >= len(self.order):
                self.order = torch.randperm(len(self.all_pick), generator=self.gen).tolist()
                self.cursor = 0
            take = min(need, len(self.order) - self.cursor)
            picked.extend(self.all_pick[j] for j in self.order[self.cursor:self.cursor + take])
            self.cursor += take
            need -= take
        by_clip = {}
        for ci, fi in picked:
            by_clip.setdefault(ci, []).append(fi)
        pos = 0
        for ci, frames in by_clip.items():
            frames.sort()
            pic_mm, lab_mm, prev_mm, pal = self.clips[ci]
            for s in range(0, len(frames), 512):
                idx = np.array(frames[s:s + 512], dtype=np.int64)
                k = len(idx)
                self.pic[pos:pos + k].copy_(torch.from_numpy(np.ascontiguousarray(pic_mm[idx])))
                for buf, mm in ((self.t, lab_mm), (self.pt, prev_mm)):
                    lab = mm[idx].astype(np.int64)
                    rgb = np.where((lab >= 0)[..., None], pal[np.maximum(lab, 0)], 0)
                    arr = np.concatenate([(lab >= 0)[..., None], rgb], -1).astype(np.float32)
                    buf[pos:pos + k].copy_(torch.from_numpy(arr).permute(0, 3, 1, 2))
                pos += k
        self.count = pos


def noisy_prev(t, gen):
    """Corrupts previous-frame decisions (B x 4 x H x W): moves, grows, drops and recolours parts, or empties frames."""
    b = t.shape[0]
    dev = t.device
    out = t.clone()
    for i in range(b):
        if torch.rand(1, generator=gen).item() < 0.3:
            sy, sx = torch.randint(-1, 2, (2,), generator=gen).tolist()
            out[i] = torch.roll(out[i], (sy, sx), (1, 2))
    obj = out[:, :1]
    grown = F.max_pool2d(obj, 3, 1, 1)
    add = (grown > 0) & (obj == 0) & (torch.rand(obj.shape, device=dev) < 0.1)
    drop = (obj > 0) & (torch.rand(obj.shape, device=dev) < 0.05)
    near = F.max_pool2d(out[:, 1:], 3, 1, 1)
    out[:, 1:] = torch.where(add, near, out[:, 1:])
    obj = torch.where(add, torch.ones_like(obj), torch.where(drop, torch.zeros_like(obj), obj))
    out[:, :1] = obj
    out[:, 1:] = (out[:, 1:] + 0.04 * torch.randn(b, 3, 1, 1, device=dev) * obj).clamp(0, 1) * obj
    empty = (torch.rand(b, 1, 1, 1, device=dev) < 0.1).float()
    return out * (1 - empty)


def batch(data, size, crop, gen, dev):
    """Draws random crops of crop squares with a shift of up to one stored point, mirrored half the time, with a
    random gain per channel. Returns pictures at the stored points per square, previous-frame targets and targets."""
    h, w = crop
    H, W = data.t.shape[2:]
    pics, prevs, tgts = [], [], []
    for _ in range(size):
        k = torch.randint(data.count, (1,), generator=gen).item()
        y0 = torch.randint(1, H - h, (1,), generator=gen).item()
        x0 = torch.randint(1, W - w, (1,), generator=gen).item()
        dy, dx = torch.randint(-1, 2, (2,), generator=gen).tolist()
        pics.append(data.pic[k, y0 * STORED + dy:(y0 + h) * STORED + dy, x0 * STORED + dx:(x0 + w) * STORED + dx])
        tgts.append(data.t[k, :, y0:y0 + h, x0:x0 + w])
        prevs.append(data.pt[k, :, y0:y0 + h, x0:x0 + w])
    pic = to_input(torch.stack(pics), STORED)
    tgt, prev = torch.stack(tgts), torch.stack(prevs)
    flip = (torch.rand(size, generator=gen) < 0.5).to(dev)
    pic[flip], tgt[flip], prev[flip] = pic[flip].flip(-1), tgt[flip].flip(-1), prev[flip].flip(-1)
    gain = (0.85 + 0.3 * torch.rand(size, 3, 1, 1, generator=gen)).to(dev)
    pic = (pic * gain).clamp(0, 1)
    tgt[:, 1:] = (tgt[:, 1:] * gain).clamp(0, 1)
    prev[:, 1:] = (prev[:, 1:] * gain).clamp(0, 1)
    return pic, noisy_prev(prev, gen), tgt


def thin_squares(obj):
    """Marks the object squares of thin parts in B x 1 x H x W object targets: those with at most two object squares
    among their four neighbours, and those in runs of three or more squares, across or down, one square wide."""
    o = obj > 0.5
    p = F.pad(o.float(), (2, 2, 2, 2)) > 0.5
    h, w = o.shape[2:]

    def at(dy, dx):
        """Returns the padded mask moved so that each square sees its neighbour dy rows down and dx columns across."""
        return p[:, :, 2 + dy:2 + dy + h, 2 + dx:2 + dx + w]

    count = at(-1, 0).int() + at(1, 0).int() + at(0, -1).int() + at(0, 1).int()
    thin = o & (count <= 2)
    upright = p.clone()
    upright[:, :, 2:2 + h, 2:2 + w] = o & ~at(0, -1) & ~at(0, 1)
    flat = p.clone()
    flat[:, :, 2:2 + h, 2:2 + w] = o & ~at(-1, 0) & ~at(1, 0)
    for m, (dy, dx) in ((upright, (1, 0)), (flat, (0, 1))):
        def run(k):
            """Returns the run mask moved by k steps along the run's direction."""
            return m[:, :, 2 + k * dy:2 + k * dy + h, 2 + k * dx:2 + k * dx + w]
        thin |= run(0) & ((run(-1) & run(-2)) | (run(-1) & run(1)) | (run(1) & run(2)))
    return thin


def evenness(out, tgt):
    """Returns the mean absolute colour difference between the outputs of neighbouring object squares whose targets
    have the same colour."""
    total, pairs = 0.0, 0.0
    for dim in (2, 3):
        n = tgt.shape[dim] - 1
        a, b = tgt.narrow(dim, 0, n), tgt.narrow(dim, 1, n)
        same = (a[:, :1] > 0.5) & (b[:, :1] > 0.5) & ((a[:, 1:] - b[:, 1:]).abs().amax(1, keepdim=True) < 1e-4)
        diff = (out.narrow(dim, 0, n)[:, 1:] - out.narrow(dim, 1, n)[:, 1:]).abs().sum(1, keepdim=True) / 3
        total = total + (diff * same).sum()
        pairs = pairs + same.sum()
    return total / pairs.clamp(min=1)


def loss_of(out, tgt, neutral=1.0, smooth=0.0, thin=1.0, ring=False):
    """Object cross-entropy plus four times the mean absolute colour error on object squares, plus smooth times
    evenness(). Object squares of a colourless target colour count neutral times in the cross-entropy, squares of thin
    parts thin times, and with ring also the squares next to them that are not object."""
    obj = tgt[:, :1]
    rgb = tgt[:, 1:]
    grey = (rgb.max(1, keepdim=True)[0] - rgb.min(1, keepdim=True)[0]) < 45 / 255
    w = torch.where((obj > 0.5) & grey, torch.full_like(obj, neutral), torch.ones_like(obj))
    if thin != 1.0:
        parts = thin_squares(obj)
        if ring:
            cross = torch.tensor([[0., 1., 0.], [1., 1., 1.], [0., 1., 0.]], device=obj.device)[None, None]
            parts = parts | (F.conv2d(parts.float(), cross, padding=1) > 0) & (obj < 0.5)
        w = torch.where(parts, w * thin, w)
    loss = F.binary_cross_entropy_with_logits(out[:, :1], obj, weight=w) / w.mean()
    weight = obj
    loss = loss + 4 * ((out[:, 1:] - tgt[:, 1:]).abs() * weight).sum() / weight.sum().clamp(min=1) / 3
    return loss + smooth * evenness(out, tgt) if smooth else loss


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('data')
    ap.add_argument('out')
    ap.add_argument('--width', type=int, default=32)
    ap.add_argument('--stem', type=int)
    ap.add_argument('--layers', type=int, default=4)
    ap.add_argument('--s', type=int, default=8)
    ap.add_argument('--prev', action='store_true')
    ap.add_argument('--steps', type=int, default=20000)
    ap.add_argument('--hold-out', action='store_true')
    ap.add_argument('--teacher')
    ap.add_argument('--extra')
    ap.add_argument('--seed', type=int, default=0)
    ap.add_argument('--neutral', type=float, default=1.0)
    ap.add_argument('--smooth', type=float, default=0.0)
    ap.add_argument('--thin', type=float, default=1.0)
    ap.add_argument('--ring', action='store_true')
    ap.add_argument('--shard-gb', type=float, default=4.0)
    ap.add_argument('--shard-steps', type=int, default=2000)
    a = ap.parse_args()
    dev = 'cuda:0'
    torch.manual_seed(a.seed)
    gen = torch.Generator().manual_seed(a.seed)
    paths = [f'{a.data}/{c}.npz' for c in CLIPS]
    if a.extra:
        paths += sorted(glob.glob(a.extra))
    data = Data(paths, dev, a.hold_out, a.shard_gb, a.seed)
    where = f'shard {data.shard_size}, reload every {a.shard_steps} steps' if data.sharded else 'all on GPU'
    print(f'{len(data.all_pick)} frames across {len(paths)} clips ({where})', flush=True)
    teacher = load_net(a.teacher, dev) if a.teacher else None
    net = SqNet(a.width, a.layers, a.s, a.prev, a.stem).to(dev)
    print(f'{net.macs_per_square()} multiply-adds per square', flush=True)
    opt = torch.optim.AdamW(net.parameters(), 2e-3, weight_decay=1e-4)
    sched = torch.optim.lr_scheduler.OneCycleLR(opt, 2e-3, total_steps=a.steps, pct_start=0.05)
    t0 = time.time()
    run = 0.0
    for step in range(a.steps):
        if data.sharded and step > 0 and step % a.shard_steps == 0:
            data.load_shard()
        net.train()
        pic, prev, tgt = batch(data, 32, (24, 40), gen, dev)
        if teacher is not None:
            with torch.no_grad():
                t_out = teacher(F.avg_pool2d(pic, STORED // teacher.s), prev)
                tgt = torch.cat([torch.sigmoid(t_out[:, :1]), t_out[:, 1:]], 1)
        out = net(F.avg_pool2d(pic, STORED // a.s), prev)
        loss = loss_of(out, tgt, a.neutral, a.smooth, a.thin, a.ring)
        opt.zero_grad()
        loss.backward()
        opt.step()
        sched.step()
        run = 0.98 * run + 0.02 * loss.item()
        if step % 2000 == 0 or step == a.steps - 1:
            print(f'step {step} loss {run:.4f} {time.time() - t0:.0f}s', flush=True)
    torch.save(dict(cfg=net.cfg, state=net.state_dict()), a.out)


if __name__ == '__main__':
    main()
