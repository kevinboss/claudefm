"""Refines the ticker templates in src/ticker.json from recordings of the title ticker.

Usage: ticker_learn.py FRAMES TEXT [FRAMES TEXT ...]
FRAMES is a raw file of 8-bit grey frames of 520x82 pixels, TEXT the title shown in it.
"""
import json, os, sys
import numpy as np
from PIL import Image

if len(sys.argv) < 3 or len(sys.argv) % 2 == 0:
    sys.exit(__doc__)

PITCH, TW, TH, W, H = 14.547, 10, 18, 520, 82
dest = os.path.join(os.path.dirname(__file__), "..", "src", "ticker.json")
doc = json.load(open(dest))
T = {t["char"]: np.array(t["cov"]) for t in doc["templates"]}
T[" "] = np.zeros(TW * TH)
names = list(T)
M = np.stack([T[n] for n in names])

def read(frame):
    """Reads one frame with the current templates and returns (score, cells, text) for the best phase."""
    img = Image.fromarray((np.clip((frame.astype(float) - 50) / 150, 0, 1) * 255).astype(np.uint8))
    best = None
    for phase in np.arange(0, PITCH, 0.25):
        xs = np.arange(72 + phase, 486 - PITCH + 1e-9, PITCH)
        cs = np.stack([np.asarray(img.resize((TW, TH), Image.BOX, box=(x, 23, x + PITCH, 55))).astype(float).ravel() / 255 for x in xs])
        d = ((cs[:, None, :] - M[None]) ** 2).sum(2)
        if best is None or d.min(1).mean() < best[0]:
            best = (d.min(1).mean(), cs, "".join(names[i] for i in d.argmin(1)))
    return best

sums, counts = {}, {}
for path, truth in zip(sys.argv[1::2], sys.argv[2::2]):
    frames = np.fromfile(path, dtype=np.uint8).reshape(-1, H, W)
    for frame in frames[::2]:
        if frame[[14, 18, 64, 68]][:, 30:480:5].mean() >= 50: continue
        score, cs, reading = read(frame)
        t = truth * 3
        i = min(range(len(truth)), key=lambda i: sum(a != b for a, b in zip(reading, t[i:i + len(reading)])))
        aligned = t[i:i + len(reading)]
        if sum(a != b for a, b in zip(reading, aligned)) > len(reading) * 0.25: continue
        for c, ch in zip(cs, aligned):
            sums[ch] = sums.get(ch, 0) + c
            counts[ch] = counts.get(ch, 0) + 1

learned = sorted(ch for ch, n in counts.items() if n >= 3 and ch != " ")
for t in doc["templates"]:
    if t["char"] in learned:
        t["cov"] = [round(float(v), 3) for v in sums[t["char"]] / counts[t["char"]]]
json.dump(doc, open(dest, "w"), ensure_ascii=False)
print(f"learned {len(learned)} characters: {''.join(learned)}")
