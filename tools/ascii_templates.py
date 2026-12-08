"""Renders the scene character templates into src/ascii.json from DejaVu Sans Mono.

Usage: ascii_templates.py
"""
import json, os
import numpy as np
from PIL import Image, ImageDraw, ImageFont

SW, SH = 4, 8
CHARS = " .,:;'`\"-_=+*^~/\\|()<>[]!#░▒─≡•■oX"
FONT = "/usr/share/fonts/TTF/DejaVuSansMono.ttf"

font = ImageFont.truetype(FONT, 64)
asc, desc = font.getmetrics()
adv = int(font.getlength("M"))
out = []
for ch in CHARS:
    im = Image.new("L", (adv, asc + desc), 0)
    ImageDraw.Draw(im).text((0, 0), ch, fill=255, font=font)
    cov = np.asarray(im.resize((SW, SH), Image.BOX)).astype(float).ravel() / 255
    out.append({"char": ch, "cov": [round(float(v), 3) for v in cov]})
path = os.path.join(os.path.dirname(__file__), "..", "src", "ascii.json")
json.dump({"width": SW, "height": SH, "templates": out}, open(path, "w"), ensure_ascii=False)
print(f"{len(out)} templates -> {path}")
