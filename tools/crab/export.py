#!/usr/bin/env python3
"""Writes a network saved by sqnet.py as src/crab.bin for CrabNet.cs.

Usage: export.py NET.pt OUT.bin

Batch normalisation is folded into the convolutions and the input's shift of -0.5 into the stem's bias, so the player
feeds samples scaled to [0, 1]. A network that reads 4 x 4 points per square averages 2 x 2 of the 8 x 8 stored
points; its stem is written as the equivalent 8 x 8 kernel.

Format, little-endian: "CNET", then int32 version (1), points per square (8), width, layers; then float32 weights
and biases:

    stem  width x 3 x 8 x 8, width
    body  layers times width x width x 3 x 3, width
    head  4 x width, 4            (object logit, then red, green and blue before the sigmoid)
"""
import struct
import sys

import numpy as np
import torch

from sqnet import STORED, load_net


def fold(conv, bn):
    """Returns the weights and bias of a convolution followed by batch normalisation."""
    scale = bn.weight / torch.sqrt(bn.running_var + bn.eps)
    w = conv.weight * scale[:, None, None, None]
    b = bn.bias - bn.running_mean * scale
    if conv.bias is not None:
        b = b + conv.bias * scale
    return w.detach().double(), b.detach().double()


def main():
    net = load_net(sys.argv[1], 'cpu')
    w, b = fold(net.stem[0], net.stem[1])
    if net.s != STORED:
        k = STORED // net.s
        w = w.repeat_interleave(k, 2).repeat_interleave(k, 3) / (k * k)
    b = b - 0.5 * w.sum((1, 2, 3))
    layers = [(w, b)]
    body = list(net.body)
    for i in range(0, len(body), 3):
        layers.append(fold(body[i], body[i + 1]))
    if net.prev:
        raise SystemExit('networks that read the previous frame are not supported')
    layers.append((net.head.weight.detach().double()[:, :, 0, 0], net.head.bias.detach().double()))
    with open(sys.argv[2], 'wb') as f:
        f.write(b'CNET')
        f.write(struct.pack('<4i', 1, STORED, net.width, net.layers))
        for w, b in layers:
            f.write(w.numpy().astype('<f4').tobytes())
            f.write(b.numpy().astype('<f4').tobytes())
    print(f'{sys.argv[2]}: width {net.width}, {net.layers} layers, {net.macs_per_square()} multiply-adds per square')


if __name__ == '__main__':
    main()
