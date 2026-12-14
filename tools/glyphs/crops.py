#!/usr/bin/env python3
"""Cuts random 24x12 cell crops from the dumps and writes each as an enlarged stream image with grid lines.

Usage: crops.py DUMPS OUT COUNT SEED PREFIX

For each crop it writes OUT/<PREFIX>NNN.png, the player's characters as OUT/<PREFIX>NNN_player.txt and one
OUT/<PREFIX>index.json for the batch. The clips come from $CLAUDEFM_CLIPS, by default the parent of OUT.
"""
import json, os, random, sys

from PIL import ImageDraw

from glyphdata import COLS, H, ROWS, W, dump_length, frame, stream_crop


def main():
    dumps, out, count, seed, prefix = sys.argv[1], sys.argv[2], int(sys.argv[3]), int(sys.argv[4]), sys.argv[5]
    clips = os.environ.get('CLAUDEFM_CLIPS', os.path.join(os.path.dirname(out.rstrip('/'))))
    os.makedirs(out, exist_ok=True)
    random.seed(seed)
    suffix = f'@{COLS}x{ROWS}.bin'
    names = sorted(f[:-len(suffix)] for f in os.listdir(dumps) if f.endswith(suffix))
    lengths = {n: dump_length(dumps, n) for n in names}
    made = []
    while len(made) < count:
        name = names[len(made) % len(names)]
        fi, c0, r0 = random.randrange(30, lengths[name]), random.randrange(COLS - W + 1), random.randrange(ROWS - H + 1)
        pts, crop, _, ch, _, _, drawn = frame(dumps, name, fi)
        if drawn[r0:r0 + H, c0:c0 + W].sum() > W * H * 0.4:
            continue
        text = [''.join(chr(ch[r0 + r, c0 + c]) for c in range(W)) for r in range(H)]
        if sum(c != ' ' for line in text for c in line) < W * H * 0.25 and random.random() > 0.1:
            continue
        im = stream_crop(clips, name, pts, crop, c0, r0)
        if im is None:
            continue
        cid = f'{prefix}{len(made):03d}'
        im = im.resize((W * 16, H * 32))
        d = ImageDraw.Draw(im, 'RGBA')
        for c in range(1, W):
            d.line([(c * 16, 0), (c * 16, H * 32)], fill=(255, 0, 200, 70))
        for r in range(1, H):
            d.line([(0, r * 32), (W * 16, r * 32)], fill=(255, 0, 200, 70))
        im.save(f'{out}/{cid}.png')
        open(f'{out}/{cid}_player.txt', 'w').write('\n'.join(text) + '\n')
        made.append(dict(id=cid, clip=name, frame=fi, c0=c0, r0=r0))
    json.dump(made, open(f'{out}/{prefix}index.json', 'w'), indent=1)
    print(len(made), 'crops')


if __name__ == '__main__':
    main()
