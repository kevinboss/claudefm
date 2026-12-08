"""Renders the ticker character templates into src/ticker.json from a font.

Usage: ticker_templates.py FONT.ttf
"""
import json, os, sys
import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.ndimage import gaussian_filter

PITCH, BAND, BASELINE = 14.547, 32, 25
TW, TH = 10, 18
DX, DY = -1.5, 1.0
BLUR, GAIN = 0.5, 0.9
S = 4
CHARS = ([chr(c) for c in range(33, 127)]
         + list("—–‘’“”…·•×") + list("àáâãäåæçèéêëìíîïñòóôõöøùúûüýÿßÀÁÂÄÅÆÇÈÉÊËÍÎÏÑÓÔÖØÚÛÜ"))

path = sys.argv[1]
font = ImageFont.truetype(path, 100)
font = ImageFont.truetype(path, 100 * PITCH / font.getlength("M") * S)
ascent, _ = font.getmetrics()
out = []
for ch in CHARS:
    im = Image.new("L", (64 * S, BAND * S), 0)
    ImageDraw.Draw(im).text((16 * S + round(DX * S), BASELINE * S - ascent + round(DY * S)), ch, fill=255, font=font)
    cov = np.asarray(im.resize((TW, TH), Image.BOX, box=(16 * S, 0, (16 + PITCH) * S, BAND * S))).astype(float) / 255
    cov = np.clip(gaussian_filter(cov, BLUR, mode="constant") * GAIN, 0, 1).ravel()
    out.append({"char": ch, "cov": [round(float(v), 3) for v in cov]})
dest = os.path.join(os.path.dirname(__file__), "..", "src", "ticker.json")
json.dump({"width": TW, "height": TH, "templates": out}, open(dest, "w"), ensure_ascii=False)
print(f"{len(out)} templates -> {dest}")
