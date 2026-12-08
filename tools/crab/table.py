#!/usr/bin/env python3
"""Averages evalsq.py's printed figures per reader over groups of clips.

Usage: table.py OUTPUT.txt [GROUP_PREFIX,...]

Prints per group and reader the mean over clips of square missed, wrong over 36, wrong over 20 and added, and drawn
missed, extra, flicker and position error, and the mean number of squares the network reads.
"""
import re
import sys
from collections import defaultdict


def main():
    rows = defaultdict(list)
    groups = sys.argv[2].split(',') if len(sys.argv) > 2 else ['']
    for line in open(sys.argv[1]):
        parts = line.split()
        if len(parts) < 3 or parts[2] != 'sq':
            continue
        clip, reader = parts[0], parts[1]
        nums = [float(x) for x in re.findall(r'-?\d+\.\d+|\b\d+\b(?= squares)', line.split(reader, 1)[1])]
        for g in groups:
            if clip.startswith(g):
                rows[(g or 'all', reader)].append(nums)
    print(f'{"group":10s} {"reader":8s} sq: miss  wr36  wr20   add | drawn: miss extra flick   pos | squares')
    for (g, reader), vals in rows.items():
        n = len(vals)
        mean = [sum(v[i] for v in vals) / n for i in range(8)]
        area = sum(v[8] for v in vals) / n if len(vals[0]) > 8 else 0
        print(f'{g:10s} {reader:8s} ' + ' '.join(f'{x:5.2f}' for x in mean[:4]) + ' | ' +
              ' '.join(f'{x:5.2f}' for x in mean[4:]) + f' | {area:5.0f}')


if __name__ == '__main__':
    main()
