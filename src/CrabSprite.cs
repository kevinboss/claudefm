using System.Runtime.Intrinsics;

namespace ClaudeFm;

sealed class CrabSprite
{
    public double Pitch { get; init; }
    public double OriginX { get; init; }
    public double OriginY { get; init; }
    public int Cols { get; init; }
    public int Rows { get; init; }
    public int[] Colours { get; init; } = [];
    public (int C0, int C1, int R0, int R1) Coloured { get; init; }
    public bool[] Blends { get; init; } = [];

    /// <summary>Returns the colour of sprite pixel (<paramref name="col"/>, <paramref name="row"/>), or -1 outside the sprite or where it holds no solid square.</summary>
    public int At(int col, int row) =>
        col < 0 || row < 0 || col >= Cols || row >= Rows ? -1 : Colours[row * Cols + col];

    /// <summary>Returns a copy of this sprite moved by (<paramref name="dx"/>, <paramref name="dy"/>) frame pixels.</summary>
    public CrabSprite Moved(double dx, double dy) =>
        new()
        {
            Pitch = Pitch,
            OriginX = OriginX + dx,
            OriginY = OriginY + dy,
            Cols = Cols,
            Rows = Rows,
            Colours = Colours,
            Coloured = Coloured,
            Blends = Blends,
        };

    bool[]? _body;

    /// <summary>
    /// Returns, per sprite pixel, whether it belongs to a solid body: pixels inside a 3 x 3 block of pixels that are
    /// all present. Thin parts such as a rod, a fishing line or a stick are not part of it.
    /// </summary>
    public bool[] Body()
    {
        if (_body != null)
            return _body;
        var core = new bool[Colours.Length];
        for (int row = 1; row < Rows - 1; row++)
        for (int col = 1; col < Cols - 1; col++)
        {
            bool full = true;
            for (int y = row - 1; y <= row + 1 && full; y++)
            for (int x = col - 1; x <= col + 1 && full; x++)
                full = Colours[y * Cols + x] >= 0;
            core[row * Cols + col] = full;
        }
        var body = new bool[Colours.Length];
        for (int row = 0; row < Rows; row++)
        for (int col = 0; col < Cols; col++)
        {
            if (!core[row * Cols + col])
                continue;
            for (int y = row - 1; y <= row + 1; y++)
            for (int x = col - 1; x <= col + 1; x++)
                body[y * Cols + x] = true;
        }
        return _body = body;
    }

    /// <summary>
    /// Returns the middle of the solid body within the coloured squares' extent, in squares from the sprite's origin,
    /// or the middle of that extent when it holds no body.
    /// </summary>
    public (double X, double Y) BodyMiddle()
    {
        var body = Body();
        var (c0, c1, r0, r1) = Coloured;
        if (c1 < 0)
            (c0, c1, r0, r1) = (0, Cols - 1, 0, Rows - 1);
        long sumX = 0,
            sumY = 0,
            n = 0;
        for (int row = r0; row <= r1; row++)
        for (int col = c0; col <= c1; col++)
            if (body[row * Cols + col])
            {
                sumX += col;
                sumY += row;
                n++;
            }
        return n == 0
            ? ((c0 + c1 + 1) / 2.0, (r0 + r1 + 1) / 2.0)
            : ((double)sumX / n + 0.5, (double)sumY / n + 0.5);
    }
}

sealed class CrabSpriteReader
{
    const double MinPitch = 3.5,
        MaxPitch = 12;
    const double MinCoherence = 0.2;
    const int MinPixels = 20;
    const float UniformRange = 40;
    const float HeldRange = 70;
    const float SameColour = 36;
    const float PaperGap = 32;
    const int ObjectReach = 6;
    const int MinScenery = 9;

    double _pitch = double.NaN;
    double _candidatePitch = double.NaN;
    int _candidateCount;
    int _sinceFull;
    const int FullSearchEvery = 30;
    const int PitchConfirm = 3;
    const double PitchJump = 0.1;
    const double HalfPitchShare = 0.7;
    byte[] _luma = [];
    bool[] _sat = [];

    readonly CrabNet? _net;

    /// <summary>Creates a reader that leaves the squares around the crab to <paramref name="net"/>, or reads them all by rules without one.</summary>
    public CrabSpriteReader(CrabNet? net = null) => _net = net;

    void Forget()
    {
        _last = null;
        _palette.Clear();
        _candidateCount = 0;
        _net?.Reset();
    }

    /// <summary>Returns the confirmed size of the crab's pixels in frame pixels from coherent sprite reads, or 0 before the first one.</summary>
    public double MeasuredPitch() => double.IsNaN(_pitch) ? 0 : _pitch;

    /// <summary>
    /// Reads the solid squares of the pixel-art grid in an RGB24 picture of <paramref name="w"/> x <paramref name="h"/>
    /// taken at frame position (<paramref name="left"/>, <paramref name="top"/>): grid cells that are one flat colour
    /// over their whole area and differ from the paper. The grid comes from the crab's coloured pixels, or, when they
    /// give no clear grid, from the last reading moved to where its squares match the picture; the last reading, its
    /// colours and the squares are used only while they are at most a second old by <paramref name="time"/>, also
    /// across a scene cut. Null when neither gives a grid or fewer than 20 coloured squares remain once the paper and
    /// small groups of scenery are left out, so the caller holds its last good reading. With a network, the network
    /// decides the squares around the crab on that grid; where it finds more colourless squares in the paper's colour
    /// away from coloured ones than coloured squares, as in a scene faded to one flat colour, those are dropped.
    /// </summary>
    public CrabSprite? Read(byte[] rgb, int w, int h, int left, int top, double time)
    {
        if (_last != null && time - _lastTime is not (>= 0 and <= MaxLastAge))
            Forget();
        var sprite = ReadRules(rgb, w, h, left, top);
        if (sprite != null)
            (_last, _lastTime) = (sprite, time);
        else
            _candidateCount = 0;
        if (_net == null)
            return sprite;
        if (sprite == null)
        {
            _net.Reset();
            return null;
        }
        return DropPaper(_net.Read(sprite, rgb, w, h, left, top));
    }

    int[] _measured = [];
    int _paper;

    CrabSprite DropPaper(CrabSprite s)
    {
        if (_measured.Length != s.Colours.Length)
            return s;
        var colours = s.Colours;
        var drop = _drop;
        drop.Clear();
        int coloured = 0;
        for (int k = 0; k < colours.Length; k++)
        {
            if (colours[k] < 0)
                continue;
            if (PixelArt.Saturation(colours[k]) > PixelArt.MinSaturation)
                coloured++;
            else if (
                PixelArt.Distance(_measured[k], _paper) <= PaperGap
                && ColouredNeighbour(s, k % s.Cols, k / s.Cols) < 0
            )
                drop.Add(k);
        }
        if (drop.Count <= coloured)
            return s;
        foreach (int k in drop)
            colours[k] = -1;
        return s;
    }

    CrabSprite? ReadRules(byte[] rgb, int w, int h, int left, int top)
    {
        if (_luma.Length < w * h)
            (_luma, _sat) = (new byte[w * h], new bool[w * h]);
        var sat = _sat;
        var luma = _luma;
        int saturated = Pixels.LumaAndSaturation(rgb, luma, sat, w * h);
        if (saturated < MinPixels * 9)
            return null;

        var parts = _parts;
        var above = Sized(ref _above, h);
        var below = Sized(ref _below, h);
        below[0] = 0;
        int used = Par.Ranges(h, 1, (first, end, part) =>
        {
            var sx = parts[part] is { } kept && kept.Length == w ? kept : parts[part] = new long[w];
            Array.Clear(sx);
            for (int y = first; y < end; y++)
            {
                long rowSum = 0,
                    rowNext = 0;
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x;
                    if (!sat[i])
                        continue;
                    if (x + 1 < w)
                        sx[x + 1] += sat[i + 1]
                            ? Step(rgb, i, i + 1)
                            : Math.Abs(luma[i] - luma[i + 1]);
                    if (y + 1 < h)
                        rowNext += sat[i + w]
                            ? Step(rgb, i, i + w)
                            : Math.Abs(luma[i] - luma[i + w]);
                    if (x > 0 && !sat[i - 1])
                        sx[x] += Math.Abs(luma[i] - luma[i - 1]);
                    if (y > 0 && !sat[i - w])
                        rowSum += Math.Abs(luma[i] - luma[i - w]);
                }
                above[y] = rowSum;
                if (y + 1 < h)
                    below[y + 1] = rowNext;
            }
        });
        var gx = Sized(ref _gx, w);
        for (int x = 0; x < w; x++)
        {
            long v = 0;
            for (int k = 0; k < used; k++)
                v += parts[k]![x];
            gx[x] = v;
        }
        var gy = Sized(ref _gy, h);
        for (int y = 0; y < h; y++)
            gy[y] = above[y] + below[y];

        bool full = double.IsNaN(_pitch) || _candidateCount > 0 || ++_sinceFull >= FullSearchEvery;
        if (full)
            _sinceFull = 0;
        double from = full ? MinPitch : Math.Max(MinPitch, _pitch - 0.3),
            to = full ? MaxPitch : Math.Min(MaxPitch, _pitch + 0.3);
        double bestP = 0,
            bestScore = -1;
        _pitches.Clear();
        for (double p = from; p <= to; p += 0.02)
            _pitches.Add(p);
        var scores = Strengths(gx, _pitches, Sized(ref _scoresX, _pitches.Count));
        var scoresY = Strengths(gy, _pitches, Sized(ref _scoresY, _pitches.Count));
        double nearP = 0,
            nearScore = -1;
        for (int k = 0; k < scores.Length; k++)
        {
            double s = scores[k] + scoresY[k];
            if (s > bestScore)
            {
                bestScore = s;
                bestP = _pitches[k];
            }
            if (full && Math.Abs(_pitches[k] - _pitch) <= 0.3 && s > nearScore)
            {
                nearScore = s;
                nearP = _pitches[k];
            }
        }
        if (full && bestP / 2 >= MinPitch)
        {
            double half = Coherence(gx, bestP / 2).Strength + Coherence(gy, bestP / 2).Strength;
            if (half >= bestScore * HalfPitchShare)
                bestP /= 2;
        }
        if (full && nearScore >= bestScore * HalfPitchShare)
            bestP = nearP;
        double pitch =
            double.IsNaN(_pitch) || Math.Abs(bestP - _pitch) > _pitch * PitchJump
                ? bestP
                : _pitch + (bestP - _pitch) * 0.2;

        var (cohX, phaseX) = Coherence(gx, pitch);
        var (cohY, phaseY) = Coherence(gy, pitch);
        if ((cohX < MinCoherence || cohY < MinCoherence) && pitch != bestP)
        {
            pitch = bestP;
            (cohX, phaseX) = Coherence(gx, pitch);
            (cohY, phaseY) = Coherence(gy, pitch);
        }
        bool coherent = cohX >= MinCoherence && cohY >= MinCoherence;
        if (!coherent)
        {
            _candidateCount = 0;
            if (Follow(rgb, w, h, left, top) is var (fx, fy))
            {
                pitch = _last!.Pitch;
                (phaseX, phaseY) = (fx, fy);
            }
            else
                return null;
        }

        int cols = (int)Math.Floor((w - phaseX) / pitch),
            rows = (int)Math.Floor((h - phaseY) / pitch);
        if (cols < 3 || rows < 3)
            return null;
        var colour = Sized(ref _colour, cols * rows);
        var flat = Sized(ref _flat, cols * rows);
        int coloured = 0;
        Par.For(rows, row =>
        {
            const int rad = 2;
            Span<int> rs = stackalloc int[(2 * rad - 1) * (2 * rad - 1)],
                gs = stackalloc int[rs.Length],
                bs = stackalloc int[rs.Length];
            int found = 0;
            for (int col = 0; col < cols; col++)
            {
                int cx = (int)(phaseX + (col + 0.5) * pitch),
                    cy = (int)(phaseY + (row + 0.5) * pitch),
                    n = 0,
                    lo = 255,
                    hi = 0;
                for (int y = cy - rad + 1; y < cy + rad; y++)
                for (int x = cx - rad + 1; x < cx + rad; x++)
                {
                    int i = Math.Clamp(y, 0, h - 1) * w + Math.Clamp(x, 0, w - 1),
                        p = i * 3;
                    rs[n] = rgb[p];
                    gs[n] = rgb[p + 1];
                    bs[n] = rgb[p + 2];
                    int l = luma[i];
                    lo = Math.Min(lo, l);
                    hi = Math.Max(hi, l);
                    n++;
                }
                int c = (Median(rs[..n]) << 16) | (Median(gs[..n]) << 8) | Median(bs[..n]);
                int k = row * cols + col;
                colour[k] = c;
                bool centre =
                    hi - lo < UniformRange
                    || hi - lo < HeldRange
                        && Before(
                            left + phaseX + (col + 0.5) * pitch,
                            top + phaseY + (row + 0.5) * pitch,
                            c
                        );
                flat[k] = centre && Solid(luma, w, h, phaseX, phaseY, pitch, col, row);
                if (PixelArt.Saturation(c) > PixelArt.MinSaturation)
                    found++;
            }
            Interlocked.Add(ref coloured, found);
        });
        if (coloured < MinPixels)
            return null;

        int paper = _paper = EdgeMode(rgb, w, h);
        _measured = colour;
        var keep = Sized(ref _keep, cols * rows);
        var kind = Sized(ref _kind, cols * rows);
        for (int k = 0; k < keep.Length; k++)
        {
            keep[k] = flat[k] && PixelArt.Distance(colour[k], paper) > PaperGap;
            kind[k] =
                keep[k] && PixelArt.Saturation(colour[k]) > PixelArt.MinSaturation
                    ? (byte)1
                    : (byte)0;
        }
        var near = Near(keep, kind, cols, rows);
        DropSmallScenery(keep, near, cols, rows);
        int survivors = 0;
        for (int k = 0; k < kind.Length; k++)
            if (kind[k] == 1 && keep[k])
                survivors++;
        if (survivors < MinPixels)
            return null;
        var blends = new bool[keep.Length];
        for (int k = 0; k < keep.Length; k++)
        {
            if (keep[k] || PixelArt.Distance(colour[k], paper) <= PaperGap / 2)
                continue;
            int col = k % cols,
                row = k / cols;
            for (int y = Math.Max(row - 1, 0); y <= Math.Min(row + 1, rows - 1) && !blends[k]; y++)
            for (int x = Math.Max(col - 1, 0); x <= Math.Min(col + 1, cols - 1) && !blends[k]; x++)
                blends[k] = near[y * cols + x];
        }
        if (coherent)
            CommitPitch(pitch);
        return new CrabSprite
        {
            Pitch = pitch,
            OriginX = left + phaseX,
            OriginY = top + phaseY,
            Cols = cols,
            Rows = rows,
            Colours = Palette(keep, colour),
            Coloured = ColouredExtent(kind, cols, rows),
            Blends = blends,
        };
    }

    CrabSprite? _last;
    double _lastTime;

    void CommitPitch(double pitch)
    {
        if (double.IsNaN(_pitch) || Math.Abs(pitch - _pitch) <= _pitch * PitchJump)
        {
            _pitch = pitch;
            _candidateCount = 0;
            return;
        }
        if (_candidateCount > 0 && Math.Abs(pitch - _candidatePitch) <= _candidatePitch * PitchJump)
        {
            _candidatePitch += (pitch - _candidatePitch) * 0.2;
            if (++_candidateCount >= PitchConfirm)
            {
                _pitch = _candidatePitch;
                _candidateCount = 0;
            }
        }
        else
        {
            _candidatePitch = pitch;
            _candidateCount = 1;
        }
    }

    const double MaxLastAge = 1;
    readonly long[]?[] _parts = new long[Par.MaxRanges][];
    long[] _above = [],
        _below = [];
    double[] _gx = [],
        _gy = [],
        _scoresX = [],
        _scoresY = [];
    int[] _colour = [],
        _steps = [],
        _queue = [],
        _cluster = [],
        _means = [];
    bool[] _flat = [],
        _keep = [],
        _near = [],
        _seen = [];
    byte[] _kind = [];
    (int Score, int X)[] _rowBest = [];
    readonly List<int> _drop = new(),
        _group = new();
    readonly Stack<int> _stack = new();
    readonly List<(double X, double Y, int Colour, bool Crab)> _points = new();
    readonly List<(double R, double G, double B, int N)> _clusters = new();
    List<int> _palette = new(),
        _nextPalette = new();
    readonly long[] _binSums = new long[4096 * 3];
    readonly int[] _binCounts = new int[4096],
        _binOrder = new int[4096];

    static T[] Sized<T>(ref T[] buffer, int length)
    {
        if (buffer.Length != length)
            buffer = new T[length];
        return buffer;
    }

    const double FollowReach = 2;
    const float FollowColour = 48;
    const double MinFollowMatch = 0.8;

    (double PhaseX, double PhaseY)? Follow(byte[] rgb, int w, int h, int left, int top)
    {
        var last = _last;
        if (last == null)
            return null;
        double p = last.Pitch;
        var points = _points;
        points.Clear();
        double crabX = 0,
            crabY = 0;
        int crabSquares = 0;
        for (int row = 0; row < last.Rows; row++)
        for (int col = 0; col < last.Cols; col++)
        {
            int c = last.At(col, row);
            double x = last.OriginX + (col + 0.5) * p - left,
                y = last.OriginY + (row + 0.5) * p - top;
            if (c >= 0 && PixelArt.Saturation(c) > PixelArt.MinSaturation)
            {
                points.Add((x, y, c, true));
                crabX += x;
                crabY += y;
                crabSquares++;
                continue;
            }
            if (c < 0 && ColouredNeighbour(last, col, row) is >= 0 and var n)
                points.Add((x, y, n, false));
        }
        if (crabSquares < MinPixels)
            return null;

        long sumX = 0,
            sumY = 0,
            count = 0;
        for (int y = 0; y < h; y++)
        for (int x = 0; x < w; x++)
            if (_sat[y * w + x])
            {
                sumX += x;
                sumY += y;
                count++;
            }
        if (count == 0)
            return null;
        int guessX = (int)Math.Round((double)sumX / count - crabX / crabSquares),
            guessY = (int)Math.Round((double)sumY / count - crabY / crabSquares);

        int reach = (int)Math.Ceiling(FollowReach * p),
            bestX = 0,
            bestY = 0,
            best = -1;
        double q = p / 4;
        var rowBest = Sized(ref _rowBest, 2 * reach + 1);
        Par.For(rowBest.Length, r =>
        {
            int sy = guessY - reach + r,
                rowScore = -1,
                rowX = 0;
            for (int sx = guessX - reach; sx <= guessX + reach; sx++)
            {
                int score = 0;
                foreach (var (px, py, colour, crab) in points)
                    for (int k = 0; k < 5; k++)
                    {
                        int x =
                                (int)(
                                    px
                                    + sx
                                    + (
                                        k == 0 ? 0
                                        : k % 2 == 0 ? q
                                        : -q
                                    )
                                ),
                            y =
                                (int)(
                                    py
                                    + sy
                                    + (
                                        k == 0 ? 0
                                        : k < 3 ? q
                                        : -q
                                    )
                                );
                        if (x < 0 || y < 0 || x >= w || y >= h)
                            continue;
                        int i = (y * w + x) * 3;
                        bool near =
                            PixelArt.Distance(rgb[i] << 16 | rgb[i + 1] << 8 | rgb[i + 2], colour)
                            < FollowColour;
                        if (near == crab)
                            score++;
                    }
                if (score > rowScore)
                    (rowScore, rowX) = (score, sx);
            }
            rowBest[r] = (rowScore, rowX);
        });
        for (int r = 0; r < rowBest.Length; r++)
            if (rowBest[r].Score > best)
                (best, bestX, bestY) = (rowBest[r].Score, rowBest[r].X, guessY - reach + r);
        if (best < points.Count * 5 * MinFollowMatch)
            return null;
        double phaseX = last.OriginX + bestX - left,
            phaseY = last.OriginY + bestY - top;
        return ((phaseX % p + p) % p, (phaseY % p + p) % p);
    }

    static int ColouredNeighbour(CrabSprite s, int col, int row)
    {
        for (int y = row - 1; y <= row + 1; y++)
        for (int x = col - 1; x <= col + 1; x++)
            if (s.At(x, y) is >= 0 and var c && PixelArt.Saturation(c) > PixelArt.MinSaturation)
                return c;
        return -1;
    }

    bool Before(double x, double y, int c)
    {
        if (_last == null)
            return false;
        int prev = _last.At(
            (int)Math.Floor((x - _last.OriginX) / _last.Pitch),
            (int)Math.Floor((y - _last.OriginY) / _last.Pitch)
        );
        return prev >= 0 && PixelArt.Distance(prev, c) < SameColour;
    }

    void DropSmallScenery(bool[] keep, bool[] near, int cols, int rows)
    {
        var seen = Sized(ref _seen, keep.Length);
        Array.Clear(seen);
        var group = _group;
        var stack = _stack;
        stack.Clear();
        for (int k = 0; k < keep.Length; k++)
        {
            if (!keep[k] || near[k] || seen[k])
                continue;
            group.Clear();
            seen[k] = true;
            stack.Push(k);
            while (stack.Count > 0)
            {
                int q = stack.Pop(),
                    col = q % cols,
                    row = q / cols;
                group.Add(q);
                for (int y = Math.Max(row - 1, 0); y <= Math.Min(row + 1, rows - 1); y++)
                for (int x = Math.Max(col - 1, 0); x <= Math.Min(col + 1, cols - 1); x++)
                {
                    int n = y * cols + x;
                    if (!keep[n] || near[n] || seen[n])
                        continue;
                    seen[n] = true;
                    stack.Push(n);
                }
            }
            if (group.Count < MinScenery)
                foreach (int q in group)
                    keep[q] = false;
        }
    }

    bool[] Near(bool[] keep, byte[] kind, int cols, int rows)
    {
        var steps = Sized(ref _steps, keep.Length);
        Array.Fill(steps, -1);
        var queue = Sized(ref _queue, keep.Length);
        int head = 0,
            tail = 0;
        for (int k = 0; k < keep.Length; k++)
            if (kind[k] == 1)
            {
                steps[k] = 0;
                queue[tail++] = k;
            }
        while (head < tail)
        {
            int k = queue[head++],
                col = k % cols,
                row = k / cols;
            if (steps[k] == ObjectReach)
                continue;
            for (int y = Math.Max(row - 1, 0); y <= Math.Min(row + 1, rows - 1); y++)
            for (int x = Math.Max(col - 1, 0); x <= Math.Min(col + 1, cols - 1); x++)
            {
                int q = y * cols + x;
                if (!keep[q] || steps[q] >= 0)
                    continue;
                steps[q] = steps[k] + 1;
                queue[tail++] = q;
            }
        }
        var near = Sized(ref _near, keep.Length);
        for (int k = 0; k < near.Length; k++)
            near[k] = steps[k] >= 0;
        return near;
    }

    int[] Palette(bool[] keep, int[] colour)
    {
        var clusters = _clusters;
        clusters.Clear();
        var cluster = Sized(ref _cluster, keep.Length);
        for (int k = 0; k < keep.Length; k++)
        {
            if (!keep[k])
            {
                cluster[k] = -1;
                continue;
            }
            int c = colour[k],
                j = clusters.Count;
            double nearest = SameColour * SameColour;
            for (int i = 0; i < clusters.Count; i++)
            {
                var q = clusters[i];
                double dr = q.R / q.N - (c >> 16 & 255),
                    dg = q.G / q.N - (c >> 8 & 255),
                    db = q.B / q.N - (c & 255);
                double d = dr * dr + dg * dg + db * db;
                if (d < nearest)
                {
                    nearest = d;
                    j = i;
                }
            }
            if (j == clusters.Count)
                clusters.Add((0, 0, 0, 0));
            var e = clusters[j];
            clusters[j] = (e.R + (c >> 16 & 255), e.G + (c >> 8 & 255), e.B + (c & 255), e.N + 1);
            cluster[k] = j;
        }
        var means = Sized(ref _means, clusters.Count);
        var palette = _nextPalette;
        palette.Clear();
        for (int j = 0; j < clusters.Count; j++)
        {
            var q = clusters[j];
            int mean = PixelArt.Pack((float)(q.R / q.N), (float)(q.G / q.N), (float)(q.B / q.N));
            double closest = SameColour;
            int match = mean;
            foreach (int previous in _palette)
            {
                double distance = PixelArt.Distance(previous, mean);
                if (distance < closest)
                {
                    closest = distance;
                    match = previous;
                }
            }
            means[j] = match;
            palette.Add(match);
        }
        (_palette, _nextPalette) = (palette, _palette);
        var colours = new int[cluster.Length];
        for (int k = 0; k < colours.Length; k++)
            colours[k] = cluster[k] < 0 ? -1 : means[cluster[k]];
        return colours;
    }

    int EdgeMode(byte[] rgb, int w, int h)
    {
        int bins = 0;
        for (int x = 0; x < w; x++)
        {
            bins = AddToBin(rgb, x, bins);
            bins = AddToBin(rgb, (h - 1) * w + x, bins);
        }
        for (int y = 0; y < h; y++)
        {
            bins = AddToBin(rgb, y * w, bins);
            bins = AddToBin(rgb, y * w + w - 1, bins);
        }
        int best = _binOrder[0];
        for (int i = 1; i < bins; i++)
            if (_binCounts[_binOrder[i]] > _binCounts[best])
                best = _binOrder[i];
        long n = _binCounts[best];
        int mode =
            (int)(_binSums[best * 3] / n) << 16
            | (int)(_binSums[best * 3 + 1] / n) << 8
            | (int)(_binSums[best * 3 + 2] / n);
        for (int i = 0; i < bins; i++)
        {
            int key = _binOrder[i];
            _binCounts[key] = 0;
            _binSums[key * 3] = _binSums[key * 3 + 1] = _binSums[key * 3 + 2] = 0;
        }
        return mode;
    }

    int AddToBin(byte[] rgb, int i, int bins)
    {
        int r = rgb[i * 3],
            g = rgb[i * 3 + 1],
            b = rgb[i * 3 + 2],
            key = r >> 4 << 8 | g >> 4 << 4 | b >> 4;
        if (_binCounts[key]++ == 0)
            _binOrder[bins++] = key;
        _binSums[key * 3] += r;
        _binSums[key * 3 + 1] += g;
        _binSums[key * 3 + 2] += b;
        return bins;
    }

    static bool Solid(
        byte[] luma,
        int w,
        int h,
        double phaseX,
        double phaseY,
        double pitch,
        int col,
        int row
    )
    {
        int x0 = (int)Math.Ceiling(phaseX + col * pitch) + 1,
            x1 = (int)Math.Floor(phaseX + (col + 1) * pitch) - 2;
        int y0 = (int)Math.Ceiling(phaseY + row * pitch) + 1,
            y1 = (int)Math.Floor(phaseY + (row + 1) * pitch) - 2;
        x1 = Math.Max(x1, x0);
        y1 = Math.Max(y1, y0);
        int lo = 255,
            hi = 0;
        for (int y = Math.Max(y0, 0); y <= Math.Min(y1, h - 1); y++)
        for (int x = Math.Max(x0, 0); x <= Math.Min(x1, w - 1); x++)
        {
            int l = luma[y * w + x];
            lo = Math.Min(lo, l);
            hi = Math.Max(hi, l);
        }
        return hi - lo < UniformRange;
    }

    static (int, int, int, int) ColouredExtent(byte[] kind, int cols, int rows)
    {
        int c0 = cols,
            c1 = -1,
            r0 = rows,
            r1 = -1;
        for (int k = 0; k < kind.Length; k++)
        {
            if (kind[k] != 1)
                continue;
            int c = k % cols,
                r = k / cols;
            c0 = Math.Min(c0, c);
            c1 = Math.Max(c1, c);
            r0 = Math.Min(r0, r);
            r1 = Math.Max(r1, r);
        }
        return (c0, c1, r0, r1);
    }

    static int Step(byte[] rgb, int a, int b) =>
        Math.Abs(rgb[a * 3] - rgb[b * 3])
        + Math.Abs(rgb[a * 3 + 1] - rgb[b * 3 + 1])
        + Math.Abs(rgb[a * 3 + 2] - rgb[b * 3 + 2]);

    const int Reanchor = 256,
        Group = 8;

    readonly List<double> _pitches = new();

    static double[] Strengths(double[] g, List<double> pitches, double[] result)
    {
        Array.Clear(result);
        double sum = 0;
        foreach (double v in g)
            sum += v;
        if (sum == 0)
            return result;
        Span<double> lane = stackalloc double[Group],
            cosAt = stackalloc double[Group],
            sinAt = stackalloc double[Group];
        for (int first = 0; first < pitches.Count; first += Group)
        {
            int count = Math.Min(Group, pitches.Count - first);
            for (int k = 0; k < Group; k++)
                lane[k] = pitches[first + Math.Min(k, count - 1)];
            var cosStep0 = Vector256.Create(
                Math.Cos(2 * Math.PI / lane[0]),
                Math.Cos(2 * Math.PI / lane[1]),
                Math.Cos(2 * Math.PI / lane[2]),
                Math.Cos(2 * Math.PI / lane[3])
            );
            var cosStep1 = Vector256.Create(
                Math.Cos(2 * Math.PI / lane[4]),
                Math.Cos(2 * Math.PI / lane[5]),
                Math.Cos(2 * Math.PI / lane[6]),
                Math.Cos(2 * Math.PI / lane[7])
            );
            var sinStep0 = Vector256.Create(
                Math.Sin(2 * Math.PI / lane[0]),
                Math.Sin(2 * Math.PI / lane[1]),
                Math.Sin(2 * Math.PI / lane[2]),
                Math.Sin(2 * Math.PI / lane[3])
            );
            var sinStep1 = Vector256.Create(
                Math.Sin(2 * Math.PI / lane[4]),
                Math.Sin(2 * Math.PI / lane[5]),
                Math.Sin(2 * Math.PI / lane[6]),
                Math.Sin(2 * Math.PI / lane[7])
            );
            Vector256<double> re0 = default,
                re1 = default,
                im0 = default,
                im1 = default;
            for (int from = 0; from < g.Length; from += Reanchor)
            {
                for (int k = 0; k < Group; k++)
                {
                    double a = 2 * Math.PI * from / lane[k];
                    cosAt[k] = Math.Cos(a);
                    sinAt[k] = Math.Sin(a);
                }
                var cos0 = Vector256.Create<double>(cosAt);
                var cos1 = Vector256.Create<double>(cosAt[4..]);
                var sin0 = Vector256.Create<double>(sinAt);
                var sin1 = Vector256.Create<double>(sinAt[4..]);
                int to = Math.Min(from + Reanchor, g.Length);
                for (int i = from; i < to; i++)
                {
                    var v = Vector256.Create(g[i]);
                    re0 += v * cos0;
                    im0 += v * sin0;
                    re1 += v * cos1;
                    im1 += v * sin1;
                    (cos0, sin0) = (
                        cos0 * cosStep0 - sin0 * sinStep0,
                        sin0 * cosStep0 + cos0 * sinStep0
                    );
                    (cos1, sin1) = (
                        cos1 * cosStep1 - sin1 * sinStep1,
                        sin1 * cosStep1 + cos1 * sinStep1
                    );
                }
            }
            for (int k = 0; k < count; k++)
            {
                double re = k < 4 ? re0.GetElement(k) : re1.GetElement(k - 4),
                    im = k < 4 ? im0.GetElement(k) : im1.GetElement(k - 4);
                result[first + k] = Math.Sqrt(re * re + im * im) / sum;
            }
        }
        return result;
    }

    static (double Strength, double Phase) Coherence(double[] g, double p)
    {
        double re = 0,
            im = 0,
            sum = 0;
        for (int i = 0; i < g.Length; i++)
        {
            if (g[i] == 0)
                continue;
            double a = 2 * Math.PI * i / p;
            re += g[i] * Math.Cos(a);
            im += g[i] * Math.Sin(a);
            sum += g[i];
        }
        if (sum == 0)
            return (0, 0);
        double phase = Math.Atan2(im, re) / (2 * Math.PI) * p;
        return (Math.Sqrt(re * re + im * im) / sum, ((phase % p) + p) % p);
    }

    static int Median(Span<int> v)
    {
        if (v.Length != 9)
        {
            v.Sort();
            return v[v.Length / 2];
        }
        int a = v[0],
            b = v[1],
            c = v[2],
            d = v[3],
            e = v[4],
            f = v[5],
            g = v[6],
            h = v[7],
            i = v[8];
        Order(ref b, ref c);
        Order(ref e, ref f);
        Order(ref h, ref i);
        Order(ref a, ref b);
        Order(ref d, ref e);
        Order(ref g, ref h);
        Order(ref b, ref c);
        Order(ref e, ref f);
        Order(ref h, ref i);
        Order(ref a, ref d);
        Order(ref d, ref g);
        Order(ref e, ref h);
        Order(ref b, ref e);
        Order(ref e, ref h);
        Order(ref f, ref i);
        Order(ref c, ref f);
        Order(ref c, ref e);
        Order(ref e, ref g);
        Order(ref c, ref e);
        return e;
    }

    static void Order(ref int a, ref int b)
    {
        if (a > b)
            (a, b) = (b, a);
    }
}

static class CrabDraw
{
    /// <summary>
    /// Draws every pixel of <paramref name="sprite"/> where it lies in the picture, at the picture's scale, at the
    /// position <paramref name="place"/> gives: each block takes the sprite's colour at its centre. Blocks without one
    /// in cells that have one take the scene cell's background colour, or, under a block or solid cell, whichever of
    /// its two colours is closer to the average of the picture under the block.
    /// </summary>
    /// <param name="frame">The cell frame to draw into.</param>
    /// <param name="sprite">The crab sprite.</param>
    /// <param name="scene">The scaled picture the sprite is drawn over.</param>
    /// <param name="sceneW">Width of <paramref name="scene"/> in samples.</param>
    /// <param name="map">Where the shown section lies in the frame, and the scale and offset from frame pixels to samples.</param>
    /// <param name="place">The moves to whole cells and blocks, as <see cref="Place"/> returns them.</param>
    /// <param name="drawn">When given, set for every cell the sprite draws into.</param>
    /// <returns>The first and last column and row of the cells drawn into, or null when none.</returns>
    public static (int X0, int Y0, int X1, int Y1)? Draw(
        CellFrame frame,
        CrabSprite sprite,
        byte[] scene,
        int sceneW,
        (
            double CropX,
            double CropY,
            double ScaleX,
            double ScaleY,
            double OffsetX,
            double OffsetY
        ) map,
        (double SnapX, double SnapY) place,
        bool[]? drawn = null,
        GlyphSet glyphs = GlyphSet.Quadrants
    )
    {
        const int perCell = 2,
            blocks = 4;
        double blockW = AsciiAnalyzer.SamplesX / 2.0,
            blockH = (double)AsciiAnalyzer.SamplesY / perCell;
        int x0 = int.MaxValue,
            y0 = int.MaxValue,
            x1 = -1,
            y1 = -1;
        var (snapX, snapY) = place;
        if (Present(sprite) is not var (c0, c1, r0, r1))
            return null;
        double left =
            (sprite.OriginX + c0 * sprite.Pitch - map.CropX) * map.ScaleX + map.OffsetX + snapX;
        double right =
            (sprite.OriginX + (c1 + 1) * sprite.Pitch - map.CropX) * map.ScaleX
            + map.OffsetX
            + snapX;
        double top =
            (sprite.OriginY + r0 * sprite.Pitch - map.CropY) * map.ScaleY + map.OffsetY + snapY;
        double bottom =
            (sprite.OriginY + (r1 + 1) * sprite.Pitch - map.CropY) * map.ScaleY
            + map.OffsetY
            + snapY;
        int fromX = Math.Max((int)Math.Floor(left / AsciiAnalyzer.SamplesX) - 1, 0);
        int toX = Math.Min((int)Math.Ceiling(right / AsciiAnalyzer.SamplesX) + 1, frame.Cols - 1);
        int fromY = Math.Max((int)Math.Floor(top / AsciiAnalyzer.SamplesY) - 1, 0);
        int toY = Math.Min((int)Math.Ceiling(bottom / AsciiAnalyzer.SamplesY) + 1, frame.Rows - 1);
        Span<int> cells = stackalloc int[8];
        for (int cy = fromY; cy <= toY; cy++)
        for (int cx = fromX; cx <= toX; cx++)
        {
            bool any = false;
            for (int i = 0; i < blocks; i++)
            {
                int blockCol = i % 2,
                    blockRow = i / 2;
                double sx = cx * AsciiAnalyzer.SamplesX + (blockCol + 0.5) * blockW - snapX,
                    sy = cy * AsciiAnalyzer.SamplesY + (blockRow + 0.5) * blockH - snapY;
                double fx = (sx - map.OffsetX) / map.ScaleX + map.CropX,
                    fy = (sy - map.OffsetY) / map.ScaleY + map.CropY;
                cells[i] = sprite.At(
                    (int)Math.Floor((fx - sprite.OriginX) / sprite.Pitch),
                    (int)Math.Floor((fy - sprite.OriginY) / sprite.Pitch)
                );
                any |= cells[i] >= 0;
            }
            if (!any)
                continue;
            int o = cy * frame.Cols + cx;
            if (drawn != null)
                drawn[o] = true;
            (x0, y0, x1, y1) = (
                Math.Min(x0, cx),
                Math.Min(y0, cy),
                Math.Max(x1, cx),
                Math.Max(y1, cy)
            );
            int sceneBg = frame.Bg[o];
            int sceneFg = frame.Chars[o] == ' ' || !IsBlock(frame.Chars[o]) ? sceneBg : frame.Fg[o];
            for (int i = 0; i < blocks; i++)
                if (cells[i] < 0)
                {
                    int mean = SceneColour(scene, sceneW, cx, cy, i);
                    cells[i] =
                        Distance(mean, sceneFg) < Distance(mean, sceneBg) ? sceneFg : sceneBg;
                }
            if (glyphs == GlyphSet.Half)
            {
                int topCol = Blend(cells[0], cells[1]),
                    botCol = Blend(cells[2], cells[3]);
                if (topCol == botCol)
                {
                    frame.Chars[o] = ' ';
                    frame.Fg[o] = frame.Bg[o] = topCol;
                }
                else
                {
                    frame.Chars[o] = PixelArt.BlockChar(3);
                    frame.Fg[o] = topCol;
                    frame.Bg[o] = botCol;
                }
                continue;
            }
            var (mask, fg, bg) = TwoColours(cells[..blocks]);
            if (mask == 0 || mask == (1 << blocks) - 1)
            {
                frame.Chars[o] = ' ';
                frame.Fg[o] = frame.Bg[o] = mask == 0 ? bg : fg;
            }
            else
            {
                frame.Chars[o] = PixelArt.BlockChar(mask);
                frame.Fg[o] = fg;
                frame.Bg[o] = bg;
            }
        }
        return x1 < 0 ? null : (x0, y0, x1, y1);
    }

    /// <summary>
    /// Returns how far, in samples, <paramref name="sprite"/> moves from where it lies in the picture to lie on whole
    /// cells across and whole blocks down. The grid line nearest the middle of the sprite's solid body is the one
    /// rounded, so thin parts such as a rod do not move it. Given the place <paramref name="last"/> it was drawn at
    /// before (drawn and unrounded position of that line, in samples), the sprite keeps the rounding it had while the
    /// line lies within <paramref name="hold"/> of a step from it, and the new place is written back.
    /// </summary>
    public static (double SnapX, double SnapY) Place(
        CrabSprite sprite,
        (
            double CropX,
            double CropY,
            double ScaleX,
            double ScaleY,
            double OffsetX,
            double OffsetY
        ) map,
        ref (double X, double Y, double AtX, double AtY) last,
        double hold = 0.5
    )
    {
        double stepX = AsciiAnalyzer.SamplesX,
            stepY = AsciiAnalyzer.SamplesY / 2.0;
        var (middleX, middleY) = sprite.BodyMiddle();
        int col = (int)Math.Round(middleX),
            row = (int)Math.Round(middleY);
        double atX = (sprite.OriginX + col * sprite.Pitch - map.CropX) * map.ScaleX + map.OffsetX;
        double atY = (sprite.OriginY + row * sprite.Pitch - map.CropY) * map.ScaleY + map.OffsetY;
        double x = Hold(atX, last.X, last.AtX, stepX, hold),
            y = Hold(atY, last.Y, last.AtY, stepY, hold);
        last = (x, y, atX, atY);
        return (x - atX, y - atY);
    }

    static double Hold(double at, double drawn, double before, double step, double hold)
    {
        double kept = drawn + Math.Round((at - before) / step) * step;
        return Math.Abs(at - kept) < step * hold ? kept : Math.Round(at / step) * step;
    }

    static (int C0, int C1, int R0, int R1)? Present(CrabSprite sprite)
    {
        int c0 = sprite.Cols,
            c1 = -1,
            r0 = sprite.Rows,
            r1 = -1;
        for (int k = 0; k < sprite.Colours.Length; k++)
        {
            if (sprite.Colours[k] < 0)
                continue;
            int c = k % sprite.Cols,
                r = k / sprite.Cols;
            c0 = Math.Min(c0, c);
            c1 = Math.Max(c1, c);
            r0 = Math.Min(r0, r);
            r1 = Math.Max(r1, r);
        }
        return c1 < 0 ? null : (c0, c1, r0, r1);
    }

    static bool IsBlock(int ch) =>
        ch is >= 0x2580 and <= 0x259F and not (0x2591 or 0x2592 or 0x2593)
        || ch is >= 0x1FB00 and <= 0x1FBFF
        || ch is >= 0x1CC00 and <= 0x1CEBF;

    static int SceneColour(byte[] scene, int w, int cx, int cy, int i)
    {
        const int perCell = 2;
        int x0 = cx * AsciiAnalyzer.SamplesX + i % 2 * (AsciiAnalyzer.SamplesX / 2);
        int y0 = cy * AsciiAnalyzer.SamplesY + i / 2 * AsciiAnalyzer.SamplesY / perCell;
        int y1 = cy * AsciiAnalyzer.SamplesY + (i / 2 + 1) * AsciiAnalyzer.SamplesY / perCell;
        int r = 0,
            g = 0,
            b = 0,
            n = 0;
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x0 + AsciiAnalyzer.SamplesX / 2; x++)
        {
            int p = (y * w + x) * 3;
            r += scene[p];
            g += scene[p + 1];
            b += scene[p + 2];
            n++;
        }
        int count = Math.Max(n, 1),
            meanR = r / count,
            meanG = g / count,
            meanB = b / count;
        return PixelArt.Pack(meanR, meanG, meanB);
    }

    static (int Mask, int Fg, int Bg) TwoColours(ReadOnlySpan<int> c)
    {
        Span<int> distinct = stackalloc int[8];
        int n = 0;
        foreach (int v in c)
            if (!distinct[..n].Contains(v))
                distinct[n++] = v;
        if (n == 1)
            return ((1 << c.Length) - 1, distinct[0], distinct[0]);

        int bestMask = 0,
            bestFg = distinct[0],
            bestBg = distinct[1];
        double bestErr = double.MaxValue;
        for (int a = 0; a < n; a++)
        for (int b = a + 1; b < n; b++)
        {
            int mask = 0;
            double err = 0;
            for (int i = 0; i < c.Length; i++)
            {
                double da = Distance(c[i], distinct[a]),
                    db = Distance(c[i], distinct[b]);
                if (da <= db)
                {
                    mask |= 1 << i;
                    err += da;
                }
                else
                    err += db;
            }
            if (err < bestErr)
            {
                bestErr = err;
                bestMask = mask;
                bestFg = distinct[a];
                bestBg = distinct[b];
            }
        }
        return (bestMask, bestFg, bestBg);
    }

    static int Blend(int a, int b) =>
        ((((a >> 16) & 255) + ((b >> 16) & 255)) / 2) << 16
        | ((((a >> 8) & 255) + ((b >> 8) & 255)) / 2) << 8
        | (((a & 255) + (b & 255)) / 2);

    static double Distance(int a, int b)
    {
        int dr = (a >> 16 & 255) - (b >> 16 & 255),
            dg = (a >> 8 & 255) - (b >> 8 & 255),
            db = (a & 255) - (b & 255);
        double dl = Luma(a) - Luma(b);
        return dr * dr + dg * dg + db * db + 2 * 3 * dl * dl;
    }

    static float Luma(int c) =>
        0.299f * (c >> 16 & 255) + 0.587f * (c >> 8 & 255) + 0.114f * (c & 255);
}
