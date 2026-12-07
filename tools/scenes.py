#!/usr/bin/env python3
"""Cuts test clips out of a recording of the stream, once per loop.

Usage: scenes.py RECORDING OUT_DIR [--count 4] [--seconds 20] [--prefix NAME-]

The stream plays a loop of a few minutes and changes loops over the day. The script reads a small grey picture every
two seconds and finds the loop's length, where the recording repeats itself. When OUT_DIR already holds a loop whose
pictures the recording repeats (OUT_DIR/*.loop.npz), nothing is cut. Otherwise it stores the new loop's pictures and
cuts COUNT clips of SECONDS seconds spread evenly over one loop, copied without re-encoding. A recording shorter than
one loop counts as one loop.
"""
import argparse
import glob
import os
import subprocess
import tempfile

import numpy as np
from PIL import Image

STEP = 2
MIN_LOOP = 60
SAME = 2.0


def greys(path):
    """Returns an 80 x 45 grey picture every STEP seconds of a recording."""
    with tempfile.TemporaryDirectory() as tmp:
        subprocess.run(['ffmpeg', '-v', 'error', '-i', path, '-vf', f'fps=1/{STEP},scale=80:45,format=gray',
                        f'{tmp}/%05d.png'], check=True)
        return np.stack([np.asarray(Image.open(f)).astype(np.float32) for f in sorted(glob.glob(f'{tmp}/*.png'))])


def loop_length(g):
    """Returns the loop length in pictures, or the recording's length when it does not repeat."""
    best, length = SAME, len(g)
    for lag in range(MIN_LOOP // STEP, len(g) - 5):
        d = np.median(np.abs(g[lag:] - g[:-lag]).mean((1, 2)))
        if d < best:
            best, length = d, lag
            break
    return length


def known(g, loops):
    """True when the pictures repeat a stored loop: most of them have a near-identical picture there."""
    for f in loops:
        stored = np.load(f)['greys']
        nearest = [np.abs(stored - p).mean((1, 2)).min() for p in g]
        if np.median(nearest) < SAME:
            return True
    return False


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('recording')
    ap.add_argument('out')
    ap.add_argument('--count', type=int, default=4)
    ap.add_argument('--seconds', type=int, default=20)
    ap.add_argument('--prefix', default=os.path.splitext(os.path.basename(ap.parse_known_args()[0].recording))[0] + '-')
    a = ap.parse_args()
    os.makedirs(a.out, exist_ok=True)
    g = greys(a.recording)
    if known(g, glob.glob(f'{a.out}/*.loop.npz')):
        print('loop already recorded')
        return
    length = loop_length(g)
    np.savez_compressed(f'{a.out}/{a.prefix}.loop.npz', greys=g[:length])
    span = length * STEP
    for i in range(a.count):
        start = i * span / a.count
        if start + a.seconds > len(g) * STEP:
            break
        out = f'{a.out}/{a.prefix}{i}.ts'
        subprocess.run(['ffmpeg', '-v', 'error', '-y', '-ss', f'{start:.1f}', '-i', a.recording, '-t', str(a.seconds),
                        '-map', '0:v', '-c', 'copy', out], check=True)
        print(out)
    print(f'loop of {span} s')


if __name__ == '__main__':
    main()
