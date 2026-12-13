using System.Collections.Concurrent;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using FFmpeg.AutoGen;

namespace ClaudeFm;

sealed unsafe class ScrollFollow
{
    const int MaxShift = 3;
    const double Smoothing = 0.3;
    const double MinTexture = 0.6;
    const double MinGain = 0.2;
    const double MinSpeed = 0.25;
    const double MaxCut = 0.002;
    const int MaxBandRows = 255;
    const double Settle = 0.1;
    const double Join = 0.05;
    const double Stay = 0.08;
    const int Warm = 10;
    const int Lag = 30;
    const int Reach = 3;
    const int Margin = Lag * MaxShift + Reach + 2;
    const int Near = 3;
    const double Snap = 0.05;
    const double Switch = 0.1;
    const int Hold = 8;
    const double MaxMurk = 0.8;

    int _width,
        _height,
        _span,
        _bands;
    double _top = -1;
    int[] _first = [],
        _count = [];
    ushort[] _sums = [];
    int[]?[]?[] _history = [];
    int[] _head = [],
        _held = [];
    double[] _speed = [],
        _slow = [],
        _moved = [],
        _pace = [],
        _murk = [];
    int[] _age = [],
        _group = [],
        _size = [],
        _doubt = [];
    int[] _ageBefore = [],
        _ageAfter = [];
    int _nextId;
    int[] _taps = [];
    float[] _weights = [];
    int _srcRows,
        _dstRows,
        _availRows,
        _lumaSpan,
        _chromaSpan;
    double _shiftRows = double.NaN;
    bool _shortFilters;
    int[] _lumaFirst = [],
        _lumaCount = [],
        _chromaFirst = [],
        _chromaCount = [];
    float[] _lumaRows = [],
        _chromaRows = [];
    readonly Scratch[] _scratch = new Scratch[Par.MaxRanges];

    sealed class Scratch
    {
        public int[] Starts = [],
            Lanes = [];
        public float[] LumaTaps = [],
            ChromaTaps = [],
            Y = [],
            U = [],
            V = [];
    }

    public double[] RowOffsets { get; private set; } = [];

    /// <summary>
    /// Measures how fast each band moves sideways, from the frame's luma plane. There is one band per cell row of the
    /// shown section, <paramref name="viewHeight"/> frame rows from the exact position <paramref name="viewTop"/> split
    /// into <paramref name="cellRows"/> rows, and each band holds the frame rows its cell row samples. Band edges are
    /// counted in whole cells from the top of the frame, so a section that moves by whole cells keeps them. Each band
    /// matches its column profile against the one from up to 30 calls before and divides the shift by the number of
    /// calls between them. A band with too little texture or an unclear match keeps its last speed; one whose matches
    /// are mostly unclear counts as still. When the section moves, a band that covers the same frame rows as one
    /// before keeps its movement, speed, group, profiles and the state of its last matches; the others start over.
    /// Neighbouring bands that have moved at the same speed for a while form a group and share one total, so their
    /// cell rows shift by a cell in the same frame. A band whose speed lies apart from the groups near it joins the
    /// group whose speed matches it as well as its own.
    /// </summary>
    public void Measure(AVFrame* frame, double viewTop, int viewHeight, int cellRows)
    {
        var format = (AVPixelFormat)frame->format;
        if (
            format
            is not (
                AVPixelFormat.AV_PIX_FMT_YUV420P
                or AVPixelFormat.AV_PIX_FMT_YUVJ420P
                or AVPixelFormat.AV_PIX_FMT_NV12
                or AVPixelFormat.AV_PIX_FMT_YUV422P
                or AVPixelFormat.AV_PIX_FMT_YUV444P
            )
        )
            return;
        int w = frame->width,
            h = frame->height;
        if (w != _width || h != _height)
        {
            (_width, _height) = (w, h);
            _bands = 0;
            _top = -1;
        }
        if (
            cellRows < 1
            || viewHeight < cellRows
            || viewTop < 0
            || Math.Round(viewTop + viewHeight) > h
        )
        {
            _bands = 0;
            return;
        }
        if (viewTop != _top || viewHeight != _span || cellRows != _bands)
            Layout(viewTop, viewHeight, cellRows, w);

        byte* luma = frame->data[0];
        int stride = frame->linesize[0];
        Par.For(_bands, b =>
        {
            fixed (ushort* sums = _sums)
            {
                ushort* at = sums + b * w;
                new Span<ushort>(at, w).Clear();
                int step = Step(b);
                for (int r = _first[b]; r < _first[b] + _count[b]; r += step)
                {
                    byte* line = luma + (long)r * stride;
                    int x = 0;
                    for (; x + 32 <= w; x += 32)
                    {
                        var (lo, hi) = Vector256.Widen(Vector256.Load(line + x));
                        (Vector256.Load(at + x) + lo).Store(at + x);
                        (Vector256.Load(at + x + 16) + hi).Store(at + x + 16);
                    }
                    for (; x < w; x++)
                        at[x] += line[x];
                }
            }
        });

        if (_ageBefore.Length != _bands)
            (_ageBefore, _ageAfter) = (new int[_bands], new int[_bands]);
        for (int b = 0; b < _bands; b++)
            (_ageBefore[b], _ageAfter[b]) = (_age[b], _held[b] > 0 ? _age[b] + 1 : _age[b]);
        Par.For(_bands, b =>
        {
            var ring = _history[b] ??= new int[Lag + 1][];
            int slot = (_head[b] + 1) % ring.Length;
            var profile =
                ring[slot] is { Length: var n } kept && n == w - 1
                    ? kept
                    : ring[slot] = new int[w - 1];
            Profile(profile, b, w);
            bool textured = Textured(profile, (_count[b] + Step(b) - 1) / Step(b));
            if (_held[b] > 0)
            {
                double shift = textured ? Track(b, ring, slot) : double.NaN;
                if (!double.IsNaN(shift))
                {
                    _speed[b] += (shift - _speed[b]) * Smoothing;
                    _slow[b] = _age[b] == 0 ? _speed[b] : _slow[b] + (shift - _slow[b]) * Settle;
                }
                _age[b]++;
            }
            _head[b] = slot;
            _held[b] = Math.Min(_held[b] + 1, Lag);
        });
        Group();
    }

    /// <summary>
    /// Starts every band over at a scene cut found after <see cref="Measure"/> ran on the cut's first frame: splits
    /// all groups, sets the speeds to still and forgets the profiles of the frames before, so the next frame is
    /// measured against this one alone. The sampling offsets keep their place. Bands group again once they have moved
    /// at the same speed for a while.
    /// </summary>
    public void Cut()
    {
        for (int b = 0; b < _bands; b++)
        {
            (_age[b], _group[b], _held[b]) = (0, _nextId++, Math.Min(_held[b], 1));
            (_speed[b], _slow[b], _pace[b], _size[b], _murk[b], _doubt[b]) = (0, 0, 0, 1, 0, 0);
        }
    }

    void Group()
    {
        int lastId = -1;
        for (int s = 0, e; s < _bands; s = e + 1)
        {
            e = s;
            if (_age[s] >= Warm)
            {
                double lo = _slow[s],
                    hi = lo;
                while (e + 1 < _bands && _age[e + 1] >= Warm)
                {
                    double v = _slow[e + 1],
                        limit = _group[e + 1] == _group[e] ? Stay : Join;
                    if (Math.Max(hi, v) - Math.Min(lo, v) >= limit)
                        break;
                    (lo, hi) = (Math.Min(lo, v), Math.Max(hi, v));
                    e++;
                }
            }
            int from = s,
                most = 0;
            for (int i = s; i <= e; i++)
            {
                int count = 0;
                for (int j = s; j <= e; j++)
                    if (_group[j] == _group[i])
                        count++;
                if (count > most)
                    (from, most) = (i, count);
            }
            int id = _group[from] == lastId ? _nextId++ : _group[from];
            double total = _moved[from],
                speed = 0;
            for (int i = s; i <= e; i++)
                speed += _speed[i];
            speed /= e - s + 1;
            if (Math.Abs(speed) >= MinSpeed)
                total += speed;
            for (int i = s; i <= e; i++)
                (_moved[i], _group[i], _pace[i], _size[i]) = (total, id, speed, e - s + 1);
            lastId = id;
        }
    }

    void Profile(int[] profile, int band, int w)
    {
        fixed (ushort* sums = _sums)
        fixed (int* p = profile)
        {
            ushort* at = sums + band * w;
            int x = 0;
            for (; x + 9 <= w; x += 8)
                (
                    Vector256.WidenLower(Vector128.Load(at + x + 1).ToVector256Unsafe()).AsInt32()
                    - Vector256.WidenLower(Vector128.Load(at + x).ToVector256Unsafe()).AsInt32()
                ).Store(p + x);
            for (; x < w - 1; x++)
                p[x] = at[x + 1] - at[x];
        }
    }

    static bool Textured(int[] profile, int rows)
    {
        int n = profile.Length - 2 * Margin;
        if (n <= 0)
            return false;
        var span = profile.AsSpan(Margin, n);
        var total = Vector256<int>.Zero;
        int i = 0;
        for (; i + 8 <= n; i += 8)
            total += Vector256.Abs(Vector256.Create(span.Slice(i, 8)));
        long energy = Vector256.Sum(total);
        for (; i < n; i++)
            energy += Math.Abs(span[i]);
        return (double)energy / n > MinTexture * rows;
    }

    int Step(int band) => (_count[band] + MaxBandRows - 1) / MaxBandRows;

    void Layout(double top, int height, int bands, int w)
    {
        var first = new int[bands];
        var count = new int[bands];
        double cell = (double)height / bands,
            at = Math.Round(top / cell),
            rest = top - at * cell;
        if (Math.Abs(rest) < 1e-6)
            rest = 0;
        for (int b = 0; b < bands; b++)
        {
            first[b] = (int)Math.Round((at + b) * cell + rest);
            count[b] = (int)Math.Round((at + b + 1) * cell + rest) - first[b];
        }
        var history = new int[]?[]?[bands];
        var head = new int[bands];
        var held = new int[bands];
        var speed = new double[bands];
        var pace = new double[bands];
        var size = new int[bands];
        var moved = new double[bands];
        var slow = new double[bands];
        var age = new int[bands];
        var group = new int[bands];
        var doubt = new int[bands];
        var murk = new double[bands];
        bool regroup = height != _span || bands != _bands;
        for (int b = 0; b < bands; b++)
        {
            int best = -1,
                most = 0;
            for (int o = 0; o < _bands; o++)
            {
                int overlap =
                    Math.Min(first[b] + count[b], _first[o] + _count[o])
                    - Math.Max(first[b], _first[o]);
                if (overlap > most)
                    (best, most) = (o, overlap);
            }
            group[b] = _nextId++;
            if (best < 0 || most * 2 < count[b])
                continue;
            speed[b] = _speed[best];
            moved[b] = _moved[best];
            if (regroup)
                continue;
            (slow[b], age[b], group[b], pace[b], size[b]) = (
                _slow[best],
                _age[best],
                _group[best],
                _pace[best],
                _size[best]
            );
            if (_first[best] == first[b] && _count[best] == count[b])
                (history[b], head[b], held[b], doubt[b], murk[b]) = (
                    _history[best],
                    _head[best],
                    _held[best],
                    _doubt[best],
                    _murk[best]
                );
        }
        (_top, _span, _bands, _first, _count) = (top, height, bands, first, count);
        (_history, _head, _held, _speed, _slow, _moved, _age, _group) = (
            history,
            head,
            held,
            speed,
            slow,
            moved,
            age,
            group
        );
        (_pace, _size, _doubt, _murk) = (pace, size, doubt, murk);
        if (_sums.Length != bands * w + 16)
            _sums = new ushort[bands * w + 16];
    }

    double Track(int b, int[]?[] ring, int slot)
    {
        var now = ring[slot]!;
        int lag = _held[b];
        Span<long> error = stackalloc long[2 * MaxShift + 1];
        while (true)
        {
            var before = ring[(slot - lag + ring.Length) % ring.Length]!;
            int reach = lag == 1 ? MaxShift : Reach;
            int center =
                lag == 1
                    ? 0
                    : Math.Clamp((int)Math.Round(lag * _speed[b]), reach - Margin, Margin - reach);
            var errors = error[..(2 * reach + 1)];
            for (int i = 0; i < errors.Length; i++)
                errors[i] = Sad(now, before, center - reach + i);
            int best = 0;
            for (int i = 1; i < errors.Length; i++)
                if (errors[i] < errors[best])
                    best = i;
            if (lag > 1 && (best == 0 || best == errors.Length - 1))
            {
                _held[b] = lag = 1;
                continue;
            }
            bool clear = errors[best] < Math.Max(errors[0], errors[^1]) * (1 - MinGain);
            _murk[b] += ((clear ? 0 : 1) - _murk[b]) * Settle;
            if (!clear)
                return _murk[b] > MaxMurk ? 0 : double.NaN;
            double fraction = 0;
            if (best > 0 && best < errors.Length - 1)
            {
                double a = errors[best - 1],
                    c = errors[best + 1],
                    d = 2 * (Math.Max(a, c) - errors[best]);
                if (d > 0)
                    fraction = (a - c) / d;
            }
            return Choose(
                b,
                now,
                before,
                lag,
                (center - reach + best + fraction) / lag,
                errors[best]
            );
        }
    }

    double Choose(int b, int[] now, int[] before, int lag, double own, double error)
    {
        Span<int> seen = stackalloc int[2 * Near + 1];
        int seenCount = 0,
            pick = -1;
        bool matched = false;
        double pickError = double.MaxValue;
        for (int j = Math.Max(b - Near, 0); j <= Math.Min(b + Near, _bands - 1); j++)
        {
            if (
                (j < b ? _ageAfter[j] : _ageBefore[j]) < Warm
                || _size[j] < 2
                || seen[..seenCount].Contains(_group[j])
            )
                continue;
            seen[seenCount++] = _group[j];
            if (Math.Abs(_pace[j] - own) < Join)
            {
                matched = true;
                continue;
            }
            double e = Sad(now, before, lag * _pace[j]);
            if (e < pickError)
                (pick, pickError) = (j, e);
        }
        if (pick < 0 || pickError > error * (matched ? 1 - Switch : 1 + Snap))
        {
            _doubt[b] = 0;
            return own;
        }
        if (matched && ++_doubt[b] < Hold)
            return own;
        _doubt[b] = 0;
        _speed[b] = _slow[b] = _pace[pick];
        return _pace[pick];
    }

    static double Sad(int[] now, int[] before, double shift)
    {
        shift = Math.Clamp(shift, 1 - Margin, Margin - 1);
        int low = (int)Math.Floor(shift);
        long a = Sad(now, before, low),
            c = Sad(now, before, low + 1);
        return a + (shift - low) * (c - a);
    }

    static long Sad(int[] now, int[] before, int shift)
    {
        int n = now.Length - 2 * Margin;
        if (n <= 0)
            return 0;
        var a = now.AsSpan(Margin + shift, n);
        var c = before.AsSpan(Margin, n);
        var acc = Vector256<long>.Zero;
        int i = 0;
        for (; i + 8 <= n; i += 8)
        {
            var d = Vector256.Abs(
                Vector256.Create(a.Slice(i, 8)) - Vector256.Create(c.Slice(i, 8))
            );
            var (dl, dh) = Vector256.Widen(d);
            acc += dl + dh;
        }
        long e = Vector256.Sum(acc);
        for (; i < n; i++)
            e += Math.Abs(a[i] - c[i]);
        return e;
    }

    /// <summary>
    /// Narrows <paramref name="wide"/>, an RGB24 picture at its final height and full width
    /// (<paramref name="cw"/> pixels a row), to <paramref name="w"/> samples a row covering <paramref name="sampled"/>
    /// pixels from <paramref name="left"/>. All rows of a cell row start at the offset of its band within one cell.
    /// Pixels at the edges of a sample count by their share.
    /// </summary>
    public void Narrow(byte[] wide, int cw, int h, byte[] rgb, int w, int sampled, double left)
    {
        if (RowOffsets.Length != h)
            RowOffsets = new double[h];
        double width = (double)sampled / w,
            cellPx = AsciiAnalyzer.SamplesX * width;
        int span = (int)Math.Ceiling(width) + 2;
        if (_taps.Length != w * span)
        {
            _taps = new int[w * span];
            _weights = new float[w * span];
        }
        double weightsFor = double.NaN;
        fixed (
            byte* src = wide,
                dst = rgb
        )
        fixed (int* taps = _taps)
        fixed (float* weights = _weights)
            for (int y = 0; y < h; y++)
            {
                double offset = Offset(y, h, cellPx);
                RowOffsets[y] = offset;
                if (offset.CompareTo(weightsFor) != 0)
                {
                    weightsFor = offset;
                    Taps(taps, weights, w, span, width, offset + left, cw);
                }
                byte* line = src + (long)y * cw * 3,
                    o = dst + (long)y * w * 3;
                int x = 0;
                if (Pixels.Accelerated)
                {
                    int end = w;
                    while (
                        end > 0
                        && (
                            (long)y * cw * 3 + taps[(end - 1) * span + span - 1] + 4 > wide.Length
                            || ((long)y * w + end - 1) * 3 + 4 > rgb.Length
                        )
                    )
                        end--;
                    var half = Vector128.Create(0.5f);
                    for (; x < end; x++)
                    {
                        int* t = taps + x * span;
                        float* k = weights + x * span;
                        var acc = half;
                        for (int i = 0; i < span; i++)
                        {
                            var p = Sse2.ConvertToVector128Single(
                                Sse41.ConvertToVector128Int32(line + t[i])
                            );
                            acc = Fma.IsSupported
                                ? Fma.MultiplyAdd(p, Vector128.Create(k[i]), acc)
                                : acc + p * Vector128.Create(k[i]);
                        }
                        var n = Sse2.ConvertToVector128Int32WithTruncation(acc);
                        var s16 = Sse2.PackSignedSaturate(n, n);
                        *(uint*)(o + x * 3) = Sse2.PackUnsignedSaturate(s16, s16)
                            .AsUInt32()
                            .ToScalar();
                    }
                }
                for (; x < w; x++)
                {
                    float r = 0.5f,
                        g = 0.5f,
                        b = 0.5f;
                    for (int i = 0; i < span; i++)
                    {
                        float weight = weights[x * span + i];
                        byte* p = line + taps[x * span + i];
                        r += p[0] * weight;
                        g += p[1] * weight;
                        b += p[2] * weight;
                    }
                    o[x * 3] = (byte)r;
                    o[x * 3 + 1] = (byte)g;
                    o[x * 3 + 2] = (byte)b;
                }
            }
    }

    /// <summary>
    /// Scales <paramref name="frame"/>, a YUV 4:2:0 picture with planar (YUV420P, YUVJ420P) or interleaved (NV12,
    /// NV21) chroma, to <paramref name="h"/> rows of <paramref name="w"/> RGB24
    /// samples in <paramref name="rgb"/>, covering <paramref name="sampledW"/> x <paramref name="sampledH"/> pixels from
    /// (<paramref name="left"/>, <paramref name="top"/>); pixels past the frame's edge repeat its last ones. Rows are
    /// scaled like swscale's area filter, columns like <see cref="Narrow"/>,
    /// and only the samples are converted to RGB, with the tables swscale uses for its default BT.601 matrix. Returns
    /// false without writing any samples when the frame has another pixel format, or when swscale would scale the rows
    /// with filters of one or two taps, for which it rounds differently.
    /// </summary>
    public bool Resample(
        AVFrame* frame,
        int h,
        byte[] rgb,
        int w,
        int sampledW,
        int sampledH,
        double left,
        double top
    )
    {
        var format = (AVPixelFormat)frame->format;
        if (
            format
            is not (
                AVPixelFormat.AV_PIX_FMT_YUV420P
                or AVPixelFormat.AV_PIX_FMT_YUVJ420P
                or AVPixelFormat.AV_PIX_FMT_NV12
                or AVPixelFormat.AV_PIX_FMT_NV21
            )
        )
            return false;
        bool interleaved = format is AVPixelFormat.AV_PIX_FMT_NV12 or AVPixelFormat.AV_PIX_FMT_NV21;
        bool swapped = format == AVPixelFormat.AV_PIX_FMT_NV21;
        int cw = frame->width,
            ch = frame->height,
            chromaW = (cw + 1) >> 1,
            chromaH = (ch + 1) >> 1;
        if (RowOffsets.Length != h)
            RowOffsets = new double[h];
        if (
            sampledH != _srcRows
            || h != _dstRows
            || ch != _availRows
            || top.CompareTo(_shiftRows) != 0
        )
        {
            (_srcRows, _dstRows, _availRows, _shiftRows) = (sampledH, h, ch, top);
            _lumaSpan = Rows(
                sampledH,
                ch,
                h,
                top,
                out _lumaFirst,
                out _lumaCount,
                out _lumaRows,
                out int lumaSize
            );
            _chromaSpan = Rows(
                (sampledH + 1) >> 1,
                chromaH,
                h,
                top / 2,
                out _chromaFirst,
                out _chromaCount,
                out _chromaRows,
                out int chromaSize
            );
            _shortFilters = lumaSize == 1 && chromaSize <= 2 || lumaSize == 2 && chromaSize == 2;
        }
        if (_shortFilters)
            return false;
        double width = (double)sampledW / w,
            cellPx = AsciiAnalyzer.SamplesX * width;
        int taps = (int)Math.Ceiling(width) + 1,
            chromaTaps = taps / 2 + 1;
        int lumaPad = taps + (int)Math.Ceiling(cellPx) + 24,
            chromaPad = lumaPad / 2 + 16;
        int blocks = w / 8,
            padded = (w + 7) & ~7;
        var table = Tables.GetOrAdd(format, Table);
        byte* lumaPlane = frame->data[0],
            uPlane = frame->data[1],
            vPlane = frame->data[2];
        int lumaStride = frame->linesize[0],
            uStride = frame->linesize[1],
            vStride = frame->linesize[2];
        for (int y = 0; y < h; y++)
            RowOffsets[y] = Offset(y, h, cellPx);
        Par.Ranges(h, 1, (first, end, part) =>
        {
            var scratch = _scratch[part] ??= new Scratch();
            if (scratch.Y.Length != cw + lumaPad)
                scratch.Y = new float[cw + lumaPad];
            if (scratch.U.Length != chromaW + chromaPad)
            {
                scratch.U = new float[chromaW + chromaPad];
                scratch.V = new float[chromaW + chromaPad];
            }
            if (
                scratch.Starts.Length != w
                || scratch.LumaTaps.Length != padded * taps
                || scratch.ChromaTaps.Length != padded * chromaTaps
            )
                (scratch.Starts, scratch.LumaTaps, scratch.ChromaTaps, scratch.Lanes) = (
                    new int[w],
                    new float[padded * taps],
                    new float[padded * chromaTaps],
                    new int[2 * w]
                );
            long limit = Math.Min((long)end * w * 3, rgb.Length);
            double weightsFor = double.NaN;
            bool lanes = false;
            fixed (byte* dst = rgb)
            fixed (
                int* starts = scratch.Starts,
                    lumaFirst = _lumaFirst,
                    chromaFirst = _chromaFirst,
                    lane = scratch.Lanes
            )
            fixed (
                float* lumaRows = _lumaRows,
                    chromaRows = _chromaRows,
                    lumaWeights = scratch.LumaTaps,
                    chromaWeights = scratch.ChromaTaps
            )
            fixed (
                float* ys = scratch.Y,
                    us = scratch.U,
                    vs = scratch.V
            )
                for (int y = first; y < end; y++)
                {
                    double offset = RowOffsets[y] + left;
                    if (offset.CompareTo(weightsFor) != 0)
                    {
                        weightsFor = offset;
                        lanes = Columns(
                            starts,
                            lumaWeights,
                            taps,
                            chromaWeights,
                            chromaTaps,
                            lane,
                            w,
                            padded,
                            width,
                            offset
                        );
                    }
                    Blend(
                        lumaPlane,
                        lumaStride,
                        cw,
                        lumaFirst[y],
                        _lumaCount[y],
                        lumaRows + y * _lumaSpan,
                        ys,
                        lumaPad
                    );
                    if (interleaved)
                        BlendPair(
                            uPlane,
                            uStride,
                            chromaW,
                            chromaFirst[y],
                            _chromaCount[y],
                            chromaRows + y * _chromaSpan,
                            swapped ? vs : us,
                            swapped ? us : vs,
                            chromaPad
                        );
                    else
                    {
                        Blend(
                            uPlane,
                            uStride,
                            chromaW,
                            chromaFirst[y],
                            _chromaCount[y],
                            chromaRows + y * _chromaSpan,
                            us,
                            chromaPad
                        );
                        Blend(
                            vPlane,
                            vStride,
                            chromaW,
                            chromaFirst[y],
                            _chromaCount[y],
                            chromaRows + y * _chromaSpan,
                            vs,
                            chromaPad
                        );
                    }

                    byte* o = dst + (long)y * w * 3;
                    int x = 0;
                    if (Pixels.Accelerated && lanes)
                    {
                        int stop =
                            ((long)y * w + blocks * 8) * 3 + 4 <= limit ? blocks : blocks - 1;
                        for (int b = 0; b < stop; b++, x += 8)
                            Block(
                                ys + starts[x],
                                us + (starts[x] >> 1),
                                vs + (starts[x] >> 1),
                                lane + x,
                                lane + w + x,
                                lumaWeights + x * taps,
                                taps,
                                chromaWeights + x * chromaTaps,
                                chromaTaps,
                                table,
                                o + x * 3
                            );
                    }
                    for (; x < w; x++)
                    {
                        float sy = 0,
                            su = 0,
                            sv = 0;
                        int start = starts[x],
                            block = x & ~7,
                            at = x & 7;
                        for (int k = 0; k < taps; k++)
                            sy += ys[start + k] * lumaWeights[(block * taps) + k * 8 + at];
                        for (int k = 0; k < chromaTaps; k++)
                        {
                            float weight = chromaWeights[(block * chromaTaps) + k * 8 + at];
                            su += us[(start >> 1) + k] * weight;
                            sv += vs[(start >> 1) + k] * weight;
                        }
                        int ly = (int)(sy + 0.5f),
                            lu = (int)(su + 0.5f),
                            lv = (int)(sv + 0.5f);
                        o[x * 3] = table.Level(table.R + ly + (lv * table.Crv >> 16));
                        o[x * 3 + 1] = table.Level(
                            table.G + ly + (lu * table.Cgu >> 16) + (lv * table.Cgv >> 16)
                        );
                        o[x * 3 + 2] = table.Level(table.B + ly + (lu * table.Cbu >> 16));
                    }
                }
        });
        return true;
    }

    static readonly Vector256<byte> Compact = Vector256.Create(
        (byte)0,
        1,
        2,
        4,
        5,
        6,
        8,
        9,
        10,
        12,
        13,
        14,
        0x80,
        0x80,
        0x80,
        0x80,
        0,
        1,
        2,
        4,
        5,
        6,
        8,
        9,
        10,
        12,
        13,
        14,
        0x80,
        0x80,
        0x80,
        0x80
    );

    static void Block(
        float* ys,
        float* us,
        float* vs,
        int* lumaLane,
        int* chromaLane,
        float* lumaWeights,
        int taps,
        float* chromaWeights,
        int chromaTaps,
        Conversion table,
        byte* o
    )
    {
        var lo = Vector256.Load(ys);
        var hi = Vector256.Load(ys + 8);
        var u = Vector256.Load(us);
        var v = Vector256.Load(vs);
        var at = Vector256.Load(lumaLane);
        var chromaAt = Vector256.Load(chromaLane);
        var seven = Vector256.Create(7);
        var sy = Vector256<float>.Zero;
        for (int k = 0; k < taps; k++, at += Vector256<int>.One)
        {
            var pick = Avx.BlendVariable(
                Avx2.PermuteVar8x32(lo, at),
                Avx2.PermuteVar8x32(hi, at),
                Avx2.CompareGreaterThan(at, seven).AsSingle()
            );
            sy += pick * Vector256.Load(lumaWeights + k * 8);
        }
        var su = Vector256<float>.Zero;
        var sv = Vector256<float>.Zero;
        for (int k = 0; k < chromaTaps; k++, chromaAt += Vector256<int>.One)
        {
            var weight = Vector256.Load(chromaWeights + k * 8);
            su += Avx2.PermuteVar8x32(u, chromaAt) * weight;
            sv += Avx2.PermuteVar8x32(v, chromaAt) * weight;
        }
        var half = Vector256.Create(0.5f);
        var ly = Avx.ConvertToVector256Int32WithTruncation(sy + half);
        var lu = Avx.ConvertToVector256Int32WithTruncation(su + half);
        var lv = Avx.ConvertToVector256Int32WithTruncation(sv + half);
        var r = table.Level(Vector256.Create(table.R) + ly + ((lv * table.Crv) >> 16));
        var g = table.Level(
            Vector256.Create(table.G) + ly + ((lu * table.Cgu) >> 16) + ((lv * table.Cgv) >> 16)
        );
        var b = table.Level(Vector256.Create(table.B) + ly + ((lu * table.Cbu) >> 16));
        var packed = Avx2.Shuffle((r | (g << 8) | (b << 16)).AsByte(), Compact);
        packed.GetLower().Store(o);
        packed.GetUpper().Store(o + 12);
    }

    static readonly ConcurrentDictionary<AVPixelFormat, Conversion> Tables = new();

    sealed record Conversion(
        int R,
        int G,
        int B,
        int Crv,
        int Cgu,
        int Cgv,
        int Cbu,
        int Cy,
        int Origin
    )
    {
        public byte Level(int index) => (byte)Math.Clamp((Origin + index * Cy) >> 16, 0, 255);

        public Vector256<int> Level(Vector256<int> index) =>
            Vector256.Min(
                Vector256.Max((Vector256.Create(Origin) + index * Cy) >> 16, Vector256<int>.Zero),
                Vector256.Create(255)
            );
    }

    static Conversion Table(AVPixelFormat format)
    {
        const int headroom = 512;
        var coefficients = ffmpeg.sws_getCoefficients(ffmpeg.SWS_CS_DEFAULT);
        bool full = format == AVPixelFormat.AV_PIX_FMT_YUVJ420P;
        long crv = coefficients[0],
            cbu = coefficients[1],
            cgu = -coefficients[2],
            cgv = -coefficients[3],
            cy = 1 << 16,
            oy = 0;
        if (full)
            (crv, cbu, cgu, cgv) = (
                crv * 224 / 255,
                cbu * 224 / 255,
                cgu * 224 / 255,
                cgv * 224 / 255
            );
        else
            (cy, oy) = (cy * 255 / 219, 16 << 16);
        (crv, cbu, cgu, cgv) = (
            (crv * 65536 + 0x8000) / cy,
            (cbu * 65536 + 0x8000) / cy,
            (cgu * 65536 + 0x8000) / cy,
            (cgv * 65536 + 0x8000) / cy
        );
        int offset = (full ? 384 : 326) + headroom;
        return new Conversion(
            offset - (int)(crv >> 9),
            offset - (int)(cgu >> 9) - (int)(cgv >> 9),
            offset - (int)(cbu >> 9),
            (int)crv,
            (int)cgu,
            (int)cgv,
            (int)cbu,
            (int)cy,
            (int)(-(384 << 16) - headroom * cy - oy + 0x8000)
        );
    }

    static int Rows(
        int src,
        int available,
        int dst,
        double shift,
        out int[] first,
        out int[] count,
        out float[] weights,
        out int size
    )
    {
        size = 0;
        long inc = (((long)src << 16) + (dst >> 1)) / dst;
        double ratio = inc / 65536.0;
        bool area = inc > 1 << 16;
        int span = area ? (int)Math.Ceiling(ratio) + 3 : 2;
        first = new int[dst];
        count = new int[dst];
        weights = new float[dst * span];
        var raw = new double[span];
        for (int i = 0; i < dst; i++)
        {
            double center = (i + 0.5) * ratio - 0.5 + shift;
            int lo = (int)Math.Floor(area ? center - ratio / 2 - 0.5 : center);
            int a = Math.Clamp(lo, 0, available - 1);
            Array.Clear(raw);
            double sum = 0;
            for (int k = 0; k < span; k++)
            {
                int j = lo + k;
                double weight = area
                    ? Math.Clamp(ratio / 2 + 0.5 - Math.Abs(j - center), 0, 1)
                    : Math.Max(1 - Math.Abs(j - center), 0);
                raw[Math.Clamp(j, 0, available - 1) - a] += weight;
                sum += weight;
            }
            int from = 0,
                to = span - 1;
            while (from < to && raw[from] == 0)
                from++;
            while (to > from && raw[to] == 0)
                to--;
            first[i] = a + from;
            count[i] = to - from + 1;
            for (int k = from; k <= to; k++)
                weights[i * span + k - from] = (float)(raw[k] / sum);
            double cut = 0;
            while (from < to && (cut += Math.Min(raw[from], raw[to]) / sum) <= MaxCut)
                if (raw[from] <= raw[to])
                    from++;
                else
                    to--;
            size = Math.Max(size, to - from + 1);
        }
        return span;
    }

    static bool Columns(
        int* starts,
        float* luma,
        int taps,
        float* chroma,
        int chromaTaps,
        int* lanes,
        int w,
        int padded,
        double width,
        double offset
    )
    {
        new Span<float>(luma, padded * taps).Clear();
        new Span<float>(chroma, padded * chromaTaps).Clear();
        for (int x = 0; x < w; x++)
        {
            double start = x * width + offset,
                end = start + width;
            int first = (int)start,
                block = x & ~7,
                at = x & 7;
            starts[x] = first;
            for (int i = first; i < end; i++)
            {
                float weight = (float)((Math.Min(end, i + 1) - Math.Max(start, i)) / width);
                luma[block * taps + (i - first) * 8 + at] = weight;
                chroma[block * chromaTaps + ((i >> 1) - (first >> 1)) * 8 + at] += weight;
            }
        }
        bool fits = true;
        for (int x = 0; x < w; x++)
        {
            int x0 = x & ~7;
            lanes[x] = starts[x] - starts[x0];
            lanes[w + x] = (starts[x] >> 1) - (starts[x0] >> 1);
            if (lanes[x] + taps > 16 || lanes[w + x] + chromaTaps > 8)
                fits = false;
        }
        return fits;
    }

    static void Blend(
        byte* plane,
        int stride,
        int width,
        int first,
        int count,
        float* weights,
        float* row,
        int pad
    )
    {
        int x = 0;
        if (Pixels.Accelerated)
            for (; x + 8 <= width; x += 8)
            {
                byte* line = plane + (long)first * stride + x;
                var acc =
                    Vector256.ConvertToSingle(Avx2.ConvertToVector256Int32(line))
                    * Vector256.Create(weights[0]);
                for (int k = 1; k < count; k++)
                    acc +=
                        Vector256.ConvertToSingle(
                            Avx2.ConvertToVector256Int32(line + (long)k * stride)
                        ) * Vector256.Create(weights[k]);
                acc.Store(row + x);
            }
        for (; x < width; x++)
        {
            float acc = 0;
            for (int k = 0; k < count; k++)
                acc += plane[(long)(first + k) * stride + x] * weights[k];
            row[x] = acc;
        }
        new Span<float>(row + width, pad).Fill(row[width - 1]);
    }

    static readonly Vector128<byte> Deinterleave = Vector128.Create(
        (byte)0,
        2,
        4,
        6,
        8,
        10,
        12,
        14,
        1,
        3,
        5,
        7,
        9,
        11,
        13,
        15
    );

    static void BlendPair(
        byte* plane,
        int stride,
        int width,
        int first,
        int count,
        float* weights,
        float* even,
        float* odd,
        int pad
    )
    {
        int x = 0;
        if (Pixels.Accelerated)
            for (; x + 8 <= width; x += 8)
            {
                byte* line = plane + (long)first * stride + 2 * x;
                var split = Ssse3.Shuffle(Vector128.Load(line), Deinterleave);
                var weight = Vector256.Create(weights[0]);
                var accEven =
                    Vector256.ConvertToSingle(Avx2.ConvertToVector256Int32(split)) * weight;
                var accOdd =
                    Vector256.ConvertToSingle(
                        Avx2.ConvertToVector256Int32(Sse2.ShiftRightLogical128BitLane(split, 8))
                    ) * weight;
                for (int k = 1; k < count; k++)
                {
                    split = Ssse3.Shuffle(Vector128.Load(line + (long)k * stride), Deinterleave);
                    weight = Vector256.Create(weights[k]);
                    accEven +=
                        Vector256.ConvertToSingle(Avx2.ConvertToVector256Int32(split)) * weight;
                    accOdd +=
                        Vector256.ConvertToSingle(
                            Avx2.ConvertToVector256Int32(Sse2.ShiftRightLogical128BitLane(split, 8))
                        ) * weight;
                }
                accEven.Store(even + x);
                accOdd.Store(odd + x);
            }
        for (; x < width; x++)
        {
            float accEven = 0,
                accOdd = 0;
            for (int k = 0; k < count; k++)
            {
                byte* pair = plane + (long)(first + k) * stride + 2 * x;
                accEven += pair[0] * weights[k];
                accOdd += pair[1] * weights[k];
            }
            even[x] = accEven;
            odd[x] = accOdd;
        }
        new Span<float>(even + width, pad).Fill(even[width - 1]);
        new Span<float>(odd + width, pad).Fill(odd[width - 1]);
    }

    double Offset(int y, int h, double cellPx)
    {
        if (_bands * AsciiAnalyzer.SamplesY != h)
            return 0;
        double moved = _moved[y / AsciiAnalyzer.SamplesY];
        return moved - Math.Floor(moved / cellPx) * cellPx;
    }

    static void Taps(
        int* taps,
        float* weights,
        int w,
        int span,
        double width,
        double offset,
        int cw
    )
    {
        for (int x = 0; x < w; x++)
        {
            double start = x * width + offset,
                end = start + width;
            for (int k = 0; k < span; k++)
            {
                int i = (int)start + k;
                taps[x * span + k] = Math.Min(i, cw - 1) * 3;
                weights[x * span + k] =
                    i < end ? (float)((Math.Min(end, i + 1) - Math.Max(start, i)) / width) : 0;
            }
        }
    }
}
