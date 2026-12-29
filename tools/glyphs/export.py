#!/usr/bin/env python3
"""Converts a trained network (.pt from train.py or distill.py) to the binary weights file that claudefm loads.

Usage: export.py [--tier TIER] MODEL.pt OUT.bin
"""
import argparse, struct

import torch

from glyphdata import TIERS, chars
from net import GlyphNet


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument('--tier', choices=TIERS, default='quadrants')
    ap.add_argument('model')
    ap.add_argument('out')
    args = ap.parse_args()
    cs = chars(args.tier)
    state = torch.load(args.model, map_location='cpu')
    net = GlyphNet(len(cs), tuple(state[f'c{i}.weight'].shape[0] for i in range(1, 5)))
    net.load_state_dict(state)
    with open(args.out, 'wb') as out:
        out.write(b'GNET')
        out.write(struct.pack('<i', len(cs)))
        for c in cs:
            out.write(struct.pack('<i', ord(c)))
        layers = [(net.c1, 2, True), (net.c2, 2, True), (net.c3, 1, True), None, (net.c4, 1, True), (net.head, 1, False)]
        out.write(struct.pack('<i', len(layers)))
        for layer in layers:
            if layer is None:
                out.write(struct.pack('<5i', 1, 0, 0, 0, 0))
                continue
            m, stride, relu = layer
            oc, ic, k, _ = m.weight.shape
            out.write(struct.pack('<5i', 0, oc, ic, k, stride))
            out.write(struct.pack('<i', int(relu)))
            out.write(m.weight.detach().float().numpy().astype('<f4').tobytes())
            out.write(m.bias.detach().float().numpy().astype('<f4').tobytes())


if __name__ == '__main__':
    main()
