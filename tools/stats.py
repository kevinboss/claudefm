#!/usr/bin/env python3
"""Summarises a CSV written by `claudefm --stats FILE` and lists hitches.

Usage: stats.py FILE [--gap MS] [--window SECONDS]
"""
import argparse
import math
import sys


def pct(values, p):
    if not values:
        return float("nan")
    s = sorted(values)
    return s[min(len(s) - 1, int(p / 100 * len(s)))]


def dist(name, values, unit="ms"):
    if not values:
        print(f"  {name}: no data")
        return
    mean = sum(values) / len(values)
    print(f"  {name}: mean {mean:.2f} p50 {pct(values, 50):.2f} p95 {pct(values, 95):.2f} "
          f"p99 {pct(values, 99):.2f} max {max(values):.2f} {unit}")


def load(path):
    rows = {"A": [], "D": [], "E": [], "S": []}
    with open(path) as f:
        for line in f:
            line = line.strip()
            if not line or line.startswith("#"):
                continue
            parts = line.split(",")
            if parts[0] in rows:
                rows[parts[0]].append(parts[1:])
    return rows


def num(x):
    try:
        return float(x)
    except ValueError:
        return math.nan


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("file")
    ap.add_argument("--gap", type=float, default=100, help="hitch threshold between drawn frames, ms")
    ap.add_argument("--max", type=int, default=20, help="most hitches to describe")
    ap.add_argument("--window", type=float, default=0.5, help="seconds before a hitch to look at")
    args = ap.parse_args()

    rows = load(args.file)
    A = [[num(x) for x in r] for r in rows["A"]]
    D = [[num(x) for x in r] for r in rows["D"]]
    S = [[num(x) for x in r] for r in rows["S"]]
    E = [(num(r[0]), r[1], num(r[2]), num(r[3])) for r in rows["E"]]
    if not D:
        sys.exit("no drawn frames in file")

    duration = D[-1][0] - D[0][0]
    print(f"duration {duration:.1f} s, {len(D)} drawn frames, {len(A)} analysed frames")
    if duration > 0:
        print(f"drawn fps: {len(D) / duration:.2f}, analysed fps: {len(A) / duration:.2f}")
    print(f"frames skipped late: {int(sum(a[12] for a in A))}")
    print("analysis (decoder thread):")
    dist("total", [a[3] for a in A])
    dist("decode", [a[2] for a in A])
    dist("crab", [a[4] for a in A])
    dist("scene", [a[5] for a in A])
    dist("scroll", [a[6] for a in A])
    dist("rest", [a[7] for a in A])
    dist("queue add", [a[8] for a in A])
    print(f"  parallel on for {100 * sum(a[9] for a in A) / max(len(A), 1):.0f}% of analysed frames")
    ahead = [a[13] for a in A if len(a) > 13]
    if ahead:
        dist("packets read ahead", ahead, "s")
    print("drawing (main loop):")
    dist("build", [d[6] for d in D])
    dist("write", [d[7] for d in D])
    dist("bytes", [d[8] for d in D], "B")
    dist("cells", [d[9] for d in D], "cells")
    dist("lateness", [d[5] for d in D if not math.isnan(d[5])])
    gaps = [(D[i][0] - D[i - 1][0]) * 1000 for i in range(1, len(D))]
    dist("interval between drawn frames", gaps)
    par = [e for e in E if e[1] == "par"]
    sizes = [e for e in E if e[1] == "size"]
    rates = [e for e in E if e[1] == "rate"]
    print(f"par switches: {len(par)} ({sum(1 for e in par if e[2] == 1)} on, {sum(1 for e in par if e[2] == 0)} off)")
    print("analysed rate changes: " + (", ".join(f"{e[0]:.1f}s {e[2]:.1f} fps ({e[3]:.0f} ms)" for e in rates) or "none"))
    print("size changes: " + (", ".join(f"{e[0]:.1f}s {int(e[2])}x{int(e[3])}" for e in sizes) or "none"))
    if S:
        print("per second:")
        print(f"  GC gen0/1/2: {int(sum(s[1] for s in S))}/{int(sum(s[2] for s in S))}/{int(sum(s[3] for s in S))}, "
              f"pause total {sum(s[4] for s in S):.1f} ms, max in one second {max(s[4] for s in S):.1f} ms")
        dist("title thread", [s[5] for s in S], "ms/s")
        dist("process CPU", [s[6] for s in S], "ms/s")
        print(f"  audio feeder empty-queue events: {int(sum(s[9] for s in S))}")
        queued = [s[10] for s in S if len(s) > 10]
        if queued:
            dist("audio queued", queued, "s")

    hitches = [i for i in range(1, len(D)) if gaps[i - 1] > args.gap]
    print(f"\nhitches (> {args.gap:.0f} ms between drawn frames): {len(hitches)}")
    if hitches:
        times = [D[i][0] for i in hitches]
        if len(times) > 2:
            d = [times[i] - times[i - 1] for i in range(1, len(times))]
            print(f"  spacing between hitches: mean {sum(d) / len(d):.2f} s, min {min(d):.2f} s, max {max(d):.2f} s")
    for i in hitches[:args.max]:
        t1, t0 = D[i][0], D[i - 1][0]
        w0 = t0 - args.window
        print(f"\n  hitch at {t1:.3f} s: gap {gaps[i - 1]:.0f} ms (pts {D[i - 1][1]:.2f} -> {D[i][1]:.2f})")
        print(f"    frame drawn after the gap: build {D[i][6]:.1f} ms, write {D[i][7]:.1f} ms, "
              f"{int(D[i][8])} B, {int(D[i][9])} cells, waited {D[i][10]:.1f} ms, late {D[i][5]:.0f} ms")
        win = [a for a in A if w0 <= a[0] <= t1]
        if win:
            worst = max(win, key=lambda a: a[3])
            print(f"    analysis in window: {len(win)} frames, max total {worst[3]:.1f} ms "
                  f"(scene {worst[5]:.1f}, crab {worst[4]:.1f}, scroll {worst[6]:.1f}, rest {worst[7]:.1f}, "
                  f"queue add {worst[8]:.1f}), skipped {int(sum(a[12] for a in win))}, "
                  f"min queue {int(min(a[11] for a in win))}"
                  + (f", min read ahead {min(a[13] for a in win):.2f} s" if len(win[0]) > 13 else ""))
        else:
            print("    no analysed frame in window")
        before = [d for d in D if w0 <= d[0] < t0]
        if before:
            print(f"    write ms before the gap: max {max(d[7] for d in before):.1f}")
        for e in E:
            if w0 <= e[0] <= t1 and e[1] == "par":
                print(f"    par switch at {e[0]:.3f} s to {'on' if e[2] else 'off'} (smoothed {e[3]:.1f} ms)")
            if w0 <= e[0] <= t1 and e[1] == "rate":
                print(f"    analysed rate at {e[0]:.3f} s to {e[2]:.1f} fps (smoothed {e[3]:.1f} ms)")
        for s in S:
            if w0 - 1 <= s[0] <= t1 + 1:
                flags = []
                if s[1] or s[2] or s[3]:
                    flags.append(f"GC {int(s[1])}/{int(s[2])}/{int(s[3])} pause {s[4]:.1f} ms")
                if s[5] > 5:
                    flags.append(f"title thread {s[5]:.0f} ms")
                if s[9]:
                    flags.append(f"audio empty {int(s[9])}")
                if flags:
                    print(f"    second ending {s[0]:.2f} s: " + ", ".join(flags) + f", CPU {s[6]:.0f} ms")


if __name__ == "__main__":
    main()
