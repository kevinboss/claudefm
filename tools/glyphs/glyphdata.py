"""Shared constants and loaders for the glyph tools: the crop size, the character list, the frame dumps, the stream
crops and the label files.

Imported by crops.py, autolabel.py, train.py, distill.py and export.py.
"""
import functools, glob, json, os, struct, subprocess, tempfile

import numpy as np
from PIL import Image

W, H, COLS, ROWS = 24, 12, 120, 34
BLOCKS = set('▀▄▌▐▖▗▘▝▙▛▜▟▚▞█')
HALF_BLOCKS = set('▀▄')
BLOCK_GLYPH = '█'
TIERS = ('quadrants', 'half')
ASCII = os.path.join(os.path.dirname(__file__), '..', '..', 'src', 'ascii.json')


def chars(tier='quadrants'):
    """Returns the characters the network chooses from for a glyph tier: quadrants or half."""
    if tier not in TIERS:
        raise ValueError(f'unknown tier {tier!r}, expected one of {TIERS}')
    base = [' '] + [t['char'] for t in json.load(open(ASCII))['templates'] if t['char'] != ' ']
    return base + [BLOCK_GLYPH]


def dump_length(dumps, clip):
    """Returns the number of frames in a dump written by `claudefm test --dump`."""
    with open(f'{dumps}/{clip}@{COLS}x{ROWS}.bin', 'rb') as f:
        first, = struct.unpack('i', f.read(4))
        if first < 0:
            return struct.unpack('3i', f.read(12))[2]
        return struct.unpack('2i', f.read(8))[1]


def frames(dumps, clip, extra=False):
    """Yields (pts, crop, samples, chars, fg, bg, drawn) for every frame of a dump written by `claudefm test --dump`.
    With extra, each tuple ends with a dict of the frame's map from frame pixels to samples (crop_x, crop_y, scale_x,
    scale_y, offset_x, offset_y), the scroll offset of every picture row (row_offsets) and the crab reader's squares
    (sprite: pitch, x, y, cols, rows and colours, -1 for none; None without a reading). Dumps from before version 2
    have no such data; there the dict is empty."""
    with open(f'{dumps}/{clip}@{COLS}x{ROWS}.bin', 'rb') as f:
        first, = struct.unpack('i', f.read(4))
        version = -first if first < 0 else 1
        cols, rows, n = struct.unpack('3i', f.read(12)) if version > 1 else (first, *struct.unpack('2i', f.read(8)))
        fw, fh = cols * 4, rows * 8
        for _ in range(n):
            pts, = struct.unpack('d', f.read(8))
            crop = struct.unpack('4i', f.read(16))
            s = np.frombuffer(f.read(fw * fh * 3), np.uint8).reshape(fh, fw, 3)
            ch = np.frombuffer(f.read(cols * rows * 4), np.int32).reshape(rows, cols)
            fg = np.frombuffer(f.read(cols * rows * 4), np.int32).reshape(rows, cols)
            bg = np.frombuffer(f.read(cols * rows * 4), np.int32).reshape(rows, cols)
            dr = np.frombuffer(f.read(cols * rows), np.bool_).reshape(rows, cols)
            info = {}
            if version > 1:
                keys = ('crop_x', 'crop_y', 'scale_x', 'scale_y', 'offset_x', 'offset_y')
                info = dict(zip(keys, struct.unpack('6d', f.read(48))))
                count, = struct.unpack('i', f.read(4))
                info['row_offsets'] = np.frombuffer(f.read(8 * count), np.float64)
                info['sprite'] = None
                if struct.unpack('i', f.read(4))[0]:
                    pitch, x, y = struct.unpack('3d', f.read(24))
                    sc, sr = struct.unpack('2i', f.read(8))
                    colours = np.frombuffer(f.read(4 * sc * sr), np.int32).reshape(sr, sc)
                    info['sprite'] = dict(pitch=pitch, x=x, y=y, cols=sc, rows=sr, colours=colours)
            yield (pts, crop, s, ch, fg, bg, dr, info) if extra else (pts, crop, s, ch, fg, bg, dr)


def frame(dumps, clip, index):
    """Returns one frame of a dump, as frames() yields it."""
    for i, fr in enumerate(frames(dumps, clip)):
        if i == index:
            return fr
    raise IndexError(index)


@functools.cache
def start_time(path):
    """Returns the first video timestamp of a recording in seconds; ffmpeg's -ss counts from it."""
    out = subprocess.run(['ffprobe', '-v', 'error', '-select_streams', 'v:0', '-show_entries', 'stream=start_time',
                          '-of', 'csv=p=0', path], capture_output=True, text=True, check=True).stdout
    return float(out.strip() or 0)


def clip_path(clips, clip):
    """Returns the recording of a clip: CLIPS/name.ts, or CLIPS/runs/name.ts for the clips of other stream runs."""
    path = f'{clips}/{clip}.ts'
    return path if os.path.exists(path) else f'{clips}/runs/{clip}.ts'


def stream_crop(clips, clip, pts, crop, c0, r0):
    """Returns the full-resolution stream picture under cells c0..c0+23, r0..r0+11, or None when the frame cannot be read."""
    cx, cy, cw, ch = crop
    x0, y0 = cx + c0 * cw / COLS, cy + r0 * ch / ROWS
    x1, y1 = cx + (c0 + W) * cw / COLS, cy + (r0 + H) * ch / ROWS
    with tempfile.TemporaryDirectory() as tmp:
        out = os.path.join(tmp, 'f.png')
        path = clip_path(clips, clip)
        seek = pts - start_time(path)
        subprocess.run(['ffmpeg', '-loglevel', 'error', '-y', '-ss', f'{seek:.3f}', '-i', path,
                        '-frames:v', '1', out], check=True)
        if not os.path.exists(out):
            return None
        return Image.open(out).convert('RGB').crop((int(x0), int(y0), int(x1), int(y1)))


def grid(path):
    """Reads a label or player file as 12 lines of 24 characters."""
    return [l.ljust(W)[:W] for l in open(path).read().split('\n')[:H]]


def crops(folder):
    """Returns every crop described by the *index.json files in the folder."""
    return [m for f in sorted(glob.glob(f'{folder}/*index.json')) for m in json.load(open(f))]


def labels(folder, cid):
    """Returns the label files of a crop: its Opus corrections (_O, _T) where it has any, otherwise every label file,
    each the automatic version where one exists."""
    opus = sorted(glob.glob(f'{folder}/{cid}_[OT].txt'))
    if opus:
        return opus
    out = []
    for f in sorted(glob.glob(f'{folder}/{cid}_[A-Z].txt')):
        auto = f[:-4] + '.auto'
        out.append(auto if os.path.exists(auto) else f)
    return out
