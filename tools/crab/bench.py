#!/usr/bin/env python3
"""Times networks saved by sqnet.py on one CPU thread over a canvas of squares.

Usage: bench.py ROWSxCOLS NET.pt [NET.pt ...]

Prints per network the multiply-adds per square and per frame and the median time of a forward pass, as a lower bound
for a plain single-core implementation.
"""
import sys
import time

import torch

sys.path.insert(0, __file__.rsplit('/', 1)[0])
from sqnet import load_net


def main():
    torch.set_num_threads(1)
    rows, cols = map(int, sys.argv[1].split('x'))
    for path in sys.argv[2:]:
        net = load_net(path, 'cpu')
        x = torch.rand(1, 3, rows * net.s, cols * net.s)
        prev = torch.zeros(1, 4, rows, cols)
        times = []
        with torch.no_grad():
            for _ in range(30):
                t0 = time.perf_counter()
                net(x, prev)
                times.append(time.perf_counter() - t0)
        times.sort()
        m = net.macs_per_square()
        print(f'{path}: {m} per square, {m * rows * cols / 1e6:.1f} M per frame, {1000 * times[15]:.2f} ms')


if __name__ == '__main__':
    main()
