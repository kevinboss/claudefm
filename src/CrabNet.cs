using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ClaudeFm;

sealed unsafe class CrabNet
{
    const int Points = 8;
    const int Patch = 3 * Points * Points;
    const int Lanes = 16;
    const int Block = 4;
    const int Margin = 14;
    const float High = 0.7f,
        Low = 0.3f;
    const float ThinFloor = 0.2f;

    readonly int _width,
        _layers;
    readonly float[] _stem,
        _stemBias,
        _head,
        _headBias;
    readonly float[][] _body,
        _bodyBias;

    float[] _patches = [],
        _a = [],
        _b = [],
        _xt = [],
        _out = [],
        _upper = [],
        _lower = [];
    internal ReadOnlySpan<float> Outputs => _out;
    int[] _xa = [],
        _xb = [];
    int[] _own = [],
        _lastOwn = [];
    float[] _prob = [];
    int[] _shadeOf = [],
        _raw = [],
        _before = [];
    internal ReadOnlySpan<int> Unsnapped => _raw;
    readonly ShadePalette _shades = new();
    int _lastCols,
        _lastRows;
    double _lastPitch,
        _lastX,
        _lastY;
    bool _hasLast;

    CrabNet(
        int width,
        int layers,
        float[] stem,
        float[] stemBias,
        float[][] body,
        float[][] bodyBias,
        float[] head,
        float[] headBias
    )
    {
        (_width, _layers, _stem, _stemBias, _body, _bodyBias, _head, _headBias) = (
            width,
            layers,
            stem,
            stemBias,
            body,
            bodyBias,
            head,
            headBias
        );
    }

    /// <summary>Loads the network from the embedded resource crab.bin.</summary>
    public static CrabNet Load()
    {
        using var stream = Assembly
            .GetExecutingAssembly()
            .GetManifestResourceStream("ClaudeFm.crab.bin")
            ?? throw new InvalidOperationException("crab.bin missing");
        return Load(stream, "crab.bin");
    }

    /// <summary>
    /// Reads a network in the format of crab.bin from <paramref name="stream"/>. Throws
    /// <see cref="InvalidDataException"/>, naming <paramref name="name"/>, when it does not fit the kernels: format
    /// version 1, a first layer that reads 8 x 8 points per square with a stride of one square, 1 to 16 channels and
    /// 1 to 14 layers of 3 x 3 convolutions over squares, followed by the head of 4 outputs. Data that ends early or
    /// goes on after the head is rejected too.
    /// </summary>
    public static CrabNet Load(Stream stream, string name)
    {
        using var r = new BinaryReader(stream);
        try
        {
            return Read(r, stream, name);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException($"{name}: data ends early");
        }
    }

    static CrabNet Read(BinaryReader r, Stream stream, string name)
    {
        if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(4)) != "CNET")
            throw new InvalidDataException($"{name}: not a crab network");
        int version = r.ReadInt32();
        if (version != 1)
            throw new InvalidDataException($"{name}: version {version}, expected 1");
        int points = r.ReadInt32();
        if (points != Points)
            throw new InvalidDataException(
                $"{name}: first layer reads {points} x {points} points per square, expected {Points} x {Points}"
            );
        int width = r.ReadInt32(),
            layers = r.ReadInt32();
        if (width is < 1 or > Lanes)
            throw new InvalidDataException($"{name}: {width} channels, expected 1 to {Lanes}");
        if (layers is < 1 or > Margin)
            throw new InvalidDataException($"{name}: {layers} layers, expected 1 to {Margin}");
        var stem = new float[Patch * Lanes];
        for (int o = 0; o < width; o++)
        for (int k = 0; k < Patch; k++)
            stem[k * Lanes + o] = r.ReadSingle();
        var stemBias = Bias(r, width, Lanes);
        var body = new float[layers][];
        var bodyBias = new float[layers][];
        for (int l = 0; l < layers; l++)
        {
            var w = body[l] = new float[9 * Lanes * Lanes];
            for (int o = 0; o < width; o++)
            for (int i = 0; i < width; i++)
            for (int t = 0; t < 9; t++)
                w[(t * Lanes + i) * Lanes + o] = r.ReadSingle();
            bodyBias[l] = Bias(r, width, Lanes);
        }
        var head = new float[4 * Lanes];
        for (int o = 0; o < 4; o++)
        for (int i = 0; i < width; i++)
            head[o * Lanes + i] = r.ReadSingle();
        var headBias = Bias(r, 4, 4);
        if (stream.CanSeek && stream.Position != stream.Length)
            throw new InvalidDataException($"{name}: data after the head");
        return new CrabNet(width, layers, stem, stemBias, body, bodyBias, head, headBias);
    }

    static float[] Bias(BinaryReader r, int n, int size)
    {
        var b = new float[size];
        for (int i = 0; i < n; i++)
            b[i] = r.ReadSingle();
        return b;
    }

    /// <summary>Forgets the last frame's decisions.</summary>
    public void Reset()
    {
        _hasLast = false;
        _shades.Reset();
    }

    /// <summary>
    /// Returns the network's squares on the grid of <paramref name="rules"/>: for the squares within 14 of the
    /// coloured squares, it reads 8 x 8 points per square of the RGB24 picture <paramref name="rgb"/> of
    /// <paramref name="w"/> x <paramref name="h"/> taken at frame position (<paramref name="left"/>,
    /// <paramref name="top"/>) and decides whether each square is solid and its colour. A square solid in the last
    /// frame stays solid while its probability is over 0.3, others need 0.7, and its colour snaps to one
    /// of the crab's shades (see <see cref="ShadePalette"/>). Colourless squares of the rules next to the network's squares are kept when their
    /// probability is at least 0.2. Squares further out have none. Coloured squares of the rules the network drops
    /// are marked as blends. Without coloured squares the rules' squares are returned unchanged.
    /// </summary>
    public CrabSprite Read(CrabSprite rules, byte[] rgb, int w, int h, int left, int top)
    {
        var (cc0, cc1, cr0, cr1) = rules.Coloured;
        int ctx = _layers;
        int c0 = Math.Max(cc0 - Margin - ctx, 0),
            c1 = Math.Min(cc1 + 1 + Margin + ctx, rules.Cols);
        int r0 = Math.Max(cr0 - Margin - ctx, 0),
            r1 = Math.Min(cr1 + 1 + Margin + ctx, rules.Rows);
        int cols = c1 - c0,
            rows = r1 - r0;
        if (cc1 < 0 || cols < 2 * ctx + 1 || rows < 2 * ctx + 1)
        {
            _hasLast = false;
            return rules;
        }
        double p = rules.Pitch;
        int padded = (cols + Block - 1) / Block * Block;
        Sample(
            rgb,
            w,
            h,
            rules.OriginX + c0 * p - left,
            rules.OriginY + r0 * p - top,
            p,
            rows,
            cols,
            padded
        );
        Forward(rows, cols, padded);

        int n = rules.Cols * rules.Rows;
        if (_own.Length < n)
            _own = new int[n];
        if (_prob.Length < n)
            _prob = new float[n];
        if (_shadeOf.Length < n)
            (_shadeOf, _raw, _before) = (new int[n], new int[n], new int[n]);
        Array.Fill(_own, -1, 0, n);
        Array.Clear(_prob, 0, n);
        var colours = new int[n];
        Array.Fill(colours, -1);
        Decide(rules, colours, c0 + ctx, r0 + ctx, c1 - ctx, r1 - ctx, padded);
        KeepThin(rules, colours, c0 + ctx, r0 + ctx, c1 - ctx, r1 - ctx);
        (_own, _lastOwn) = (_lastOwn, _own);
        (_lastCols, _lastRows, _lastPitch, _lastX, _lastY, _hasLast) = (
            rules.Cols,
            rules.Rows,
            p,
            rules.OriginX,
            rules.OriginY,
            true
        );
        return new CrabSprite
        {
            Pitch = p,
            OriginX = rules.OriginX,
            OriginY = rules.OriginY,
            Cols = rules.Cols,
            Rows = rules.Rows,
            Colours = colours,
            Coloured = ColouredExtent(colours, rules.Cols),
            Blends = Blends(rules, colours),
        };
    }

    void Decide(CrabSprite rules, int[] colours, int c0, int r0, int c1, int r1, int padded)
    {
        int ctx = _layers;
        double p = rules.Pitch;
        _shades.Begin();
        for (int r = r0; r < r1; r++)
        for (int c = c0; c < c1; c++)
        {
            int o = ((r - r0 + ctx) * padded + c - c0 + ctx) * 4,
                k = r * rules.Cols + c;
            float prob = _prob[k] = 1 / (1 + MathF.Exp(-_out[o]));
            int before = Before(rules.OriginX + (c + 0.5) * p, rules.OriginY + (r + 0.5) * p);
            int colour = -1;
            if (before >= 0 ? prob > Low : prob > High)
                colour =
                    Channel(_out[o + 1]) << 16 | Channel(_out[o + 2]) << 8 | Channel(_out[o + 3]);
            _shadeOf[k] = colour < 0 ? -1 : _shades.Add(colour);
            (_raw[k], _before[k]) = (colour, before);
        }
        _shades.End();
        for (int r = r0; r < r1; r++)
        for (int c = c0; c < c1; c++)
        {
            int k = r * rules.Cols + c;
            colours[k] = _own[k] =
                _shadeOf[k] < 0 ? -1 : _shades.Colour(_shadeOf[k], _raw[k], _before[k]);
        }
    }

    void KeepThin(CrabSprite rules, int[] colours, int c0, int r0, int c1, int r1)
    {
        for (int r = r0; r < r1; r++)
        for (int c = c0; c < c1; c++)
        {
            int k = r * rules.Cols + c,
                rule = rules.Colours[k];
            if (
                _own[k] >= 0
                || rule < 0
                || PixelArt.Saturation(rule) > PixelArt.MinSaturation
                || _prob[k] < ThinFloor
            )
                continue;
            bool near = false;
            for (int y = Math.Max(r - 1, r0); y <= Math.Min(r + 1, r1 - 1) && !near; y++)
            for (int x = Math.Max(c - 1, c0); x <= Math.Min(c + 1, c1 - 1) && !near; x++)
                near = _own[y * rules.Cols + x] >= 0;
            if (near)
                colours[k] = rule;
        }
    }

    int Before(double x, double y)
    {
        if (!_hasLast)
            return -1;
        int col = (int)Math.Floor((x - _lastX) / _lastPitch),
            row = (int)Math.Floor((y - _lastY) / _lastPitch);
        return col >= 0 && row >= 0 && col < _lastCols && row < _lastRows
            ? _lastOwn[row * _lastCols + col]
            : -1;
    }

    static bool[] Blends(CrabSprite rules, int[] colours)
    {
        var blends =
            rules.Blends.Length == colours.Length
                ? (bool[])rules.Blends.Clone()
                : new bool[colours.Length];
        for (int k = 0; k < colours.Length; k++)
            if (
                colours[k] < 0
                && rules.Colours[k] >= 0
                && PixelArt.Saturation(rules.Colours[k]) > PixelArt.MinSaturation
            )
                blends[k] = true;
        return blends;
    }

    static int Channel(float v) =>
        (int)Math.Clamp(MathF.Round(255 / (1 + MathF.Exp(-v)), MidpointRounding.ToEven), 0, 255);

    static (int, int, int, int) ColouredExtent(int[] colours, int cols)
    {
        int c0 = cols,
            c1 = -1,
            r0 = int.MaxValue,
            r1 = -1;
        for (int k = 0; k < colours.Length; k++)
        {
            int c = colours[k];
            if (c < 0)
                continue;
            if (PixelArt.Saturation(c) <= PixelArt.MinSaturation)
                continue;
            int x = k % cols,
                y = k / cols;
            c0 = Math.Min(c0, x);
            c1 = Math.Max(c1, x);
            r0 = Math.Min(r0, y);
            r1 = Math.Max(r1, y);
        }
        return c1 < 0 ? (cols, -1, 0, -1) : (c0, c1, r0, r1);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Sample(
        byte[] rgb,
        int w,
        int h,
        double x0,
        double y0,
        double p,
        int rows,
        int cols,
        int padded
    )
    {
        int sw = cols * Points;
        if (_xa.Length < sw)
        {
            _xa = new int[sw];
            _xb = new int[sw];
            _xt = new float[sw];
            _upper = new float[3 * sw];
            _lower = new float[3 * sw];
        }
        for (int j = 0; j < sw; j++)
        {
            double x = x0 + (j + 0.5) * p / Points - 0.5,
                f = Math.Floor(x);
            _xa[j] = Math.Clamp((int)f, 0, w - 1) * 3;
            _xb[j] = Math.Clamp((int)f + 1, 0, w - 1) * 3;
            _xt[j] = (float)(x - f);
        }
        int size = rows * padded * Patch;
        if (_patches.Length < size)
            _patches = new float[size];
        int upperRow = -1,
            lowerRow = -1;
        var scale = Vector256.Create(255f);
        fixed (float* patches = _patches)
        {
            for (int i = 0; i < rows * Points; i++)
            {
                double y = y0 + (i + 0.5) * p / Points - 0.5,
                    f = Math.Floor(y);
                int ya = Math.Clamp((int)f, 0, h - 1),
                    yb = Math.Clamp((int)f + 1, 0, h - 1);
                if (ya == lowerRow && ya != upperRow)
                {
                    (_upper, _lower) = (_lower, _upper);
                    (upperRow, lowerRow) = (lowerRow, upperRow);
                }
                if (ya != upperRow)
                {
                    Across(rgb, ya * w * 3, sw, _upper);
                    upperRow = ya;
                }
                if (yb != lowerRow)
                {
                    Across(rgb, yb * w * 3, sw, _lower);
                    lowerRow = yb;
                }
                var ty = Vector256.Create((float)(y - f));
                var sy = Vector256.Create(1 - (float)(y - f));
                float* row = patches + i / Points * padded * Patch + i % Points * Points;
                fixed (
                    float* up = _upper,
                        lo = _lower
                )
                    for (int ch = 0; ch < 3; ch++)
                    for (int sq = 0; sq < cols; sq++)
                    {
                        int at = ch * sw + sq * Points;
                        var v = Mad(sy, Vector256.Load(up + at), ty * Vector256.Load(lo + at));
                        (Vector256.Round(v) / scale).Store(row + sq * Patch + ch * Points * Points);
                    }
            }
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Across(byte[] rgb, int offset, int sw, float[] into)
    {
        fixed (byte* src = rgb)
        fixed (
            float* d = into,
                xt = _xt
        )
        fixed (
            int* xa = _xa,
                xb = _xb
        )
        {
            byte* s = src + offset;
            int j = 0;
            if (Pixels.Accelerated && rgb.Length - offset >= 4)
            {
                var one = Vector256.Create(1f);
                var low = Vector256.Create(255);
                var eight = Vector256.Create(8);
                for (; j + 8 <= sw; j += 8)
                {
                    var tx = Vector256.Load(xt + j);
                    var sx = one - tx;
                    var (a, b) = (
                        Gather(s, Vector256.Load(xa + j), eight),
                        Gather(s, Vector256.Load(xb + j), eight)
                    );
                    Vector256.Store(
                        sx * Vector256.ConvertToSingle(a & low)
                            + tx * Vector256.ConvertToSingle(b & low),
                        d + j
                    );
                    Vector256.Store(
                        sx * Vector256.ConvertToSingle(a >>> 8 & low)
                            + tx * Vector256.ConvertToSingle(b >>> 8 & low),
                        d + sw + j
                    );
                    Vector256.Store(
                        sx * Vector256.ConvertToSingle(a >>> 16 & low)
                            + tx * Vector256.ConvertToSingle(b >>> 16 & low),
                        d + 2 * sw + j
                    );
                }
            }
            for (; j < sw; j++)
            {
                float tx = xt[j],
                    sx = 1 - tx;
                byte* a = s + xa[j],
                    b = s + xb[j];
                d[j] = sx * a[0] + tx * b[0];
                d[sw + j] = sx * a[1] + tx * b[1];
                d[2 * sw + j] = sx * a[2] + tx * b[2];
            }
        }
    }

    static Vector256<int> Gather(byte* row, Vector256<int> at, Vector256<int> eight)
    {
        var from = Vector256.Max(at - Vector256<int>.One, Vector256<int>.Zero);
        var shift = (at - from) * eight;
        return Avx2.ShiftRightLogicalVariable(
            Avx2.GatherVector256((int*)row, from, 1),
            shift.AsUInt32()
        );
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Forward(int rows, int cols, int padded)
    {
        int stride = (padded + 2 + Block) * Lanes,
            size = (rows + 2) * stride;
        if (_a.Length < size)
        {
            _a = new float[size];
            _b = new float[size];
        }
        Par.For(rows, r =>
        {
            fixed (
                float* a = _a,
                    patches = _patches,
                    wts = _stem,
                    bias = _stemBias
            )
                for (int c = 0; c < padded; c += Block)
                {
                    float* s = patches + (r * padded + c) * Patch;
                    Dot(s, Patch, Patch, wts, bias, a + (r + 1) * stride + (c + 1) * Lanes);
                }
        });
        for (int l = 0; l < _layers; l++)
        {
            int layer = l;
            Par.For(Math.Max(rows - 2 * l - 2, 0), i =>
            {
                int r = layer + 1 + i;
                fixed (
                    float* src = _a,
                        dst = _b,
                        wts = _body[layer],
                        bias = _bodyBias[layer]
                )
                    for (int c = layer + 1; c < cols - layer - 1; c += Block)
                        Conv(
                            src + r * stride + c * Lanes,
                            stride,
                            wts,
                            bias,
                            dst + (r + 1) * stride + (c + 1) * Lanes
                        );
            });
            (_a, _b) = (_b, _a);
        }
        if (_out.Length < rows * padded * 4)
            _out = new float[rows * padded * 4];
        Par.For(Math.Max(rows - 2 * _layers, 0), i =>
        {
            int r = _layers + i;
            fixed (
                float* map = _a,
                    head = _head,
                    bias = _headBias,
                    outs = _out
            )
                for (int c = _layers; c < cols - _layers; c++)
                {
                    float* f = map + (r + 1) * stride + (c + 1) * Lanes,
                        o = outs + (r * padded + c) * 4;
                    var lo = Vector256.Load(f);
                    var hi = Vector256.Load(f + 8);
                    for (int k = 0; k < 4; k++)
                        o[k] =
                            bias[k]
                            + Vector256.Sum(
                                lo * Vector256.Load(head + k * Lanes)
                                    + hi * Vector256.Load(head + k * Lanes + 8)
                            );
                }
        });
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    static void Dot(float* s, int step, int n, float* w, float* bias, float* dst)
    {
        var b0 = Vector256.Load(bias);
        var b1 = Vector256.Load(bias + 8);
        Vector256<float> a00 = b0,
            a01 = b1,
            a10 = b0,
            a11 = b1,
            a20 = b0,
            a21 = b1,
            a30 = b0,
            a31 = b1;
        float* s1 = s + step,
            s2 = s + 2 * step,
            s3 = s + 3 * step;
        for (int k = 0; k < n; k++)
        {
            var w0 = Vector256.Load(w + k * Lanes);
            var w1 = Vector256.Load(w + k * Lanes + 8);
            var v = Vector256.Create(s[k]);
            a00 = Mad(v, w0, a00);
            a01 = Mad(v, w1, a01);
            v = Vector256.Create(s1[k]);
            a10 = Mad(v, w0, a10);
            a11 = Mad(v, w1, a11);
            v = Vector256.Create(s2[k]);
            a20 = Mad(v, w0, a20);
            a21 = Mad(v, w1, a21);
            v = Vector256.Create(s3[k]);
            a30 = Mad(v, w0, a30);
            a31 = Mad(v, w1, a31);
        }
        Relu(a00, dst);
        Relu(a01, dst + 8);
        Relu(a10, dst + Lanes);
        Relu(a11, dst + Lanes + 8);
        Relu(a20, dst + 2 * Lanes);
        Relu(a21, dst + 2 * Lanes + 8);
        Relu(a30, dst + 3 * Lanes);
        Relu(a31, dst + 3 * Lanes + 8);
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    void Conv(float* src, int stride, float* w, float* bias, float* dst)
    {
        var b0 = Vector256.Load(bias);
        var b1 = Vector256.Load(bias + 8);
        Vector256<float> a00 = b0,
            a01 = b1,
            a10 = b0,
            a11 = b1,
            a20 = b0,
            a21 = b1,
            a30 = b0,
            a31 = b1;
        for (int t = 0; t < 9; t++)
        {
            float* s = src + t / 3 * stride + t % 3 * Lanes;
            float* wt = w + t * Lanes * Lanes;
            for (int i = 0; i < _width; i++)
            {
                var w0 = Vector256.Load(wt + i * Lanes);
                var w1 = Vector256.Load(wt + i * Lanes + 8);
                var v = Vector256.Create(s[i]);
                a00 = Mad(v, w0, a00);
                a01 = Mad(v, w1, a01);
                v = Vector256.Create(s[Lanes + i]);
                a10 = Mad(v, w0, a10);
                a11 = Mad(v, w1, a11);
                v = Vector256.Create(s[2 * Lanes + i]);
                a20 = Mad(v, w0, a20);
                a21 = Mad(v, w1, a21);
                v = Vector256.Create(s[3 * Lanes + i]);
                a30 = Mad(v, w0, a30);
                a31 = Mad(v, w1, a31);
            }
        }
        Relu(a00, dst);
        Relu(a01, dst + 8);
        Relu(a10, dst + Lanes);
        Relu(a11, dst + Lanes + 8);
        Relu(a20, dst + 2 * Lanes);
        Relu(a21, dst + 2 * Lanes + 8);
        Relu(a30, dst + 3 * Lanes);
        Relu(a31, dst + 3 * Lanes + 8);
    }

    static void Relu(Vector256<float> v, float* at) =>
        Vector256.Max(v, Vector256<float>.Zero).Store(at);

    static Vector256<float> Mad(Vector256<float> a, Vector256<float> w, Vector256<float> acc) =>
        Fma.IsSupported ? Fma.MultiplyAdd(a, w, acc) : acc + a * w;
}
