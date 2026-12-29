using System.Reflection;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ClaudeFm;

sealed unsafe class GlyphNet
{
    sealed record Layer(
        bool Pooled,
        int Out,
        int In,
        int Stride,
        bool Relu,
        float[] Weights,
        float[] Bias
    );

    sealed class Planes(int c, int h, int w, bool interleaved)
    {
        public float[]? Even,
            Odd;
        public readonly bool Interleaved = interleaved;
        public readonly int C = c,
            H = h,
            W = w,
            Stride = (w + 2 + 15) / 16 * 16 + 16,
            Rows = h + 2;
        public readonly float[] Data = interleaved
            ? new float[c * (h + 2) * ((w + 2 + 15) / 16 * 16 + 16) + 32]
            : [];

        public int At(int c, int y, int x) => (c * Rows + y + 1) * Stride + x + 1;
    }

    readonly Layer[] _layers;
    readonly Planes?[] _slots = new Planes?[16];
    int _slot;
    readonly int[] _chars;
    public IReadOnlyList<int> Glyphs => _chars;
    int[] _previous = [];
    int _cols,
        _rows;
    const float SpacePenalty = 1;
    const float Margin = 0.3f;
    static readonly Vector128<byte> EvenBytes = Vector128.Create<byte>([
        0,
        2,
        4,
        6,
        8,
        10,
        12,
        14,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
    ]);
    static readonly Vector128<byte> OddBytes = Vector128.Create<byte>([
        1,
        3,
        5,
        7,
        9,
        11,
        13,
        15,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
        0x80,
    ]);
    static readonly float[] Unit = Enumerable.Range(0, 256).Select(v => v / 255f).ToArray();

    GlyphNet(Layer[] layers, int[] chars) => (_layers, _chars) = (layers, chars);

    /// <summary>Sentinel character meaning a cell should be drawn as solid or partial blocks.</summary>
    public const int BlockGlyph = 0x2588;

    /// <summary>Loads the network for <paramref name="set"/> from its embedded resource.</summary>
    public static GlyphNet Load(GlyphSet set = GlyphSet.Quadrants)
    {
        string resource = GlyphSets.ResourceName(set),
            name = GlyphSets.FileName(set);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"{name} missing");
        return Load(stream, name);
    }

    /// <summary>
    /// Reads a network in the format of glyphs.bin from <paramref name="stream"/>. Throws
    /// <see cref="InvalidDataException"/>, naming <paramref name="name"/> and the layer, when the layers do not fit
    /// the kernels: the first layer must be a 3 x 3 convolution with stride 2 on the 3 colour channels, a 3 x 3
    /// convolution needs a multiple of 4 output channels and stride 1 or 2, a 1 x 1 layer stride 1 and only 1 x 1
    /// layers after it, each layer's inputs must be the previous layer's outputs, the layers must reduce the samples
    /// by 4 across and 8 down to one value per cell, and the last layer must give one score per character. Data that
    /// ends early or goes on after the last layer is rejected too.
    /// </summary>
    public static GlyphNet Load(Stream stream, string name)
    {
        using var r = new BinaryReader(stream);
        try
        {
            var chars = ReadCharacters(r, name);
            int count = r.ReadInt32();
            if (count is < 1 or > MaxLayers)
                throw new InvalidDataException(
                    $"{name}: {count} layers, expected 1 to {MaxLayers}"
                );
            var layers = new Layer[count];
            int channels = 3,
                across = 1,
                down = 1;
            bool pointwise = false;
            for (int l = 0; l < layers.Length; l++)
            {
                int kind = r.ReadInt32(),
                    oc = r.ReadInt32(),
                    ic = r.ReadInt32(),
                    k = r.ReadInt32(),
                    stride = r.ReadInt32();
                string at = $"{name}: layer {l}";
                if (kind == 1)
                {
                    if (l == 0)
                        throw new InvalidDataException($"{at}: the first layer cannot pool");
                    if (pointwise)
                        throw new InvalidDataException($"{at}: pooling after a 1 x 1 layer");
                    layers[l] = new Layer(true, 0, 0, 0, false, [], []);
                    down *= 2;
                    continue;
                }
                if (kind != 0)
                    throw new InvalidDataException($"{at}: unknown kind {kind}");
                if (oc is < 1 or > MaxChannels)
                    throw new InvalidDataException(
                        $"{at}: {oc} output channels, expected 1 to {MaxChannels}"
                    );
                if (ic != channels)
                    throw new InvalidDataException(
                        $"{at}: {ic} input channels, the layer before gives {channels}"
                    );
                if (k == 3)
                {
                    if (pointwise)
                        throw new InvalidDataException(
                            $"{at}: 3 x 3 convolution after a 1 x 1 layer"
                        );
                    if (oc % 4 != 0)
                        throw new InvalidDataException(
                            $"{at}: {oc} output channels, a 3 x 3 convolution needs a multiple of 4"
                        );
                    if (stride is not (1 or 2))
                        throw new InvalidDataException(
                            $"{at}: stride {stride}, a 3 x 3 convolution needs 1 or 2"
                        );
                    if (l == 0 && stride != 2)
                        throw new InvalidDataException($"{at}: the first layer needs stride 2");
                    across *= stride;
                    down *= stride;
                }
                else if (k == 1)
                {
                    if (l == 0)
                        throw new InvalidDataException(
                            $"{at}: the first layer must be a 3 x 3 convolution"
                        );
                    if (stride != 1)
                        throw new InvalidDataException(
                            $"{at}: stride {stride}, a 1 x 1 layer needs 1"
                        );
                    pointwise = true;
                }
                else
                    throw new InvalidDataException($"{at}: kernel size {k}, expected 1 or 3");
                bool relu = r.ReadInt32() != 0;
                var w = new float[oc * ic * k * k];
                for (int i = 0; i < w.Length; i++)
                    w[i] = r.ReadSingle();
                var b = new float[(oc + 3) / 4 * 4];
                for (int i = 0; i < oc; i++)
                    b[i] = r.ReadSingle();
                layers[l] = new Layer(
                    false,
                    oc,
                    ic,
                    k == 1 ? 0 : stride,
                    relu,
                    Pack(w, oc, ic * k * k),
                    b
                );
                channels = oc;
            }
            if (across != AsciiAnalyzer.SamplesX || down != AsciiAnalyzer.SamplesY)
                throw new InvalidDataException(
                    $"{name}: the layers reduce the samples by {across} across and {down} down, expected {AsciiAnalyzer.SamplesX} and {AsciiAnalyzer.SamplesY}"
                );
            if (channels != chars.Length)
                throw new InvalidDataException(
                    $"{name}: the last layer gives {channels} scores for {chars.Length} characters"
                );
            if (stream.CanSeek && stream.Position != stream.Length)
                throw new InvalidDataException($"{name}: data after the last layer");
            return new GlyphNet(layers, chars);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException($"{name}: data ends early");
        }
    }

    const int MaxLayers = 15,
        MaxChannels = 1024,
        MaxCharacters = 1024;

    /// <summary>Reads the characters the network picks from, as code points, for <paramref name="set"/>.</summary>
    public static int[] Characters(GlyphSet set = GlyphSet.Quadrants)
    {
        string resource = GlyphSets.ResourceName(set),
            name = GlyphSets.FileName(set);
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resource)
            ?? throw new InvalidOperationException($"{name} missing");
        using var r = new BinaryReader(stream);
        return ReadCharacters(r, name);
    }

    static int[] ReadCharacters(BinaryReader r, string name)
    {
        if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(4)) != "GNET")
            throw new InvalidDataException($"{name}: not a character network");
        int count = r.ReadInt32();
        if (count is < 1 or > MaxCharacters)
            throw new InvalidDataException(
                $"{name}: {count} characters, expected 1 to {MaxCharacters}"
            );
        var chars = new int[count];
        for (int i = 0; i < chars.Length; i++)
            if ((chars[i] = r.ReadInt32()) is < 0 or > 0xFFFF)
                throw new InvalidDataException($"{name}: character {i} is outside the basic plane");
        return chars;
    }

    static float[] Pack(float[] w, int oc, int per)
    {
        var packed = new float[(oc + 3) / 4 * per * 4];
        for (int o = 0; o < oc; o++)
        for (int k = 0; k < per; k++)
            packed[(o / 4 * per + k) * 4 + o % 4] = w[o * per + k];
        return packed;
    }

    /// <summary>
    /// Picks a character for every cell of an RGB24 picture of <paramref name="cols"/> x <paramref name="rows"/> cells
    /// at 4 x 8 samples per cell, with the row loops run through <see cref="Par.For"/>. A cell keeps its previous
    /// character while that scores within a fixed margin of the best.
    /// </summary>
    /// <returns>Per cell, the index of its character in <see cref="Glyphs"/>.</returns>
    public int[] Run(byte[] rgb, int cols, int rows, bool invert = false)
    {
        if (cols != _cols || rows != _rows)
        {
            (_cols, _rows) = (cols, rows);
            _previous = new int[cols * rows];
            Array.Fill(_previous, -1);
        }
        _slot = 0;
        var logits = Forward(Input(rgb, rows * 8, cols * 4, invert));
        int n = _chars.Length,
            plane = logits.Rows * logits.Stride,
            space = Array.IndexOf(_chars, ' ');
        var result = new int[cols * rows];
        int lanes = (cols + 7) / 8 * 8;
        Par.For(rows, y =>
        {
            Span<float> bestScore = stackalloc float[lanes];
            Span<int> bestIndex = stackalloc int[lanes];
            fixed (float* data = logits.Data)
            fixed (float* scores = bestScore)
            fixed (int* indices = bestIndex)
            {
                float* row = data + logits.At(0, y, 0);
                for (int x = 0; x < lanes; x += 8)
                {
                    var bestV = Vector256.Create(float.MinValue);
                    var best = Vector256<int>.Zero;
                    for (int k = 0; k < n; k++)
                    {
                        var v = Vector256.Load(row + k * plane + x);
                        if (k == space)
                            v -= Vector256.Create(SpacePenalty);
                        var better = Vector256.GreaterThan(v, bestV);
                        bestV = Vector256.ConditionalSelect(better, v, bestV);
                        best = Vector256.ConditionalSelect(
                            better.AsInt32(),
                            Vector256.Create(k),
                            best
                        );
                    }
                    bestV.Store(scores + x);
                    best.Store(indices + x);
                }
                for (int x = 0; x < cols; x++)
                {
                    int o = y * cols + x,
                        best = indices[x];
                    float bestV = scores[x];
                    int prev = _previous[o];
                    if (
                        prev >= 0
                        && row[prev * plane + x] - (prev == space ? SpacePenalty : 0)
                            >= bestV - Margin
                    )
                        best = prev;
                    _previous[o] = best;
                    result[o] = best;
                }
            }
        });
        return result;
    }

    /// <summary>Forgets the characters of the last frame, so the next one takes the best character in every cell.</summary>
    public void Forget() => Array.Fill(_previous, -1);

    /// <summary>
    /// Moves the characters of the last frame within <paramref name="rect"/> (in cells) by whole cells: each cell takes
    /// the character of the cell <paramref name="dx"/> columns right of and <paramref name="dy"/> rows below it, and
    /// cells without one take the best character in the next frame. Does nothing when the last frame had another size
    /// than <paramref name="cols"/> x <paramref name="rows"/>.
    /// </summary>
    public void Shift(int cols, int rows, (int X, int Y, int W, int H) rect, int dx, int dy)
    {
        if (cols == _cols && rows == _rows)
            CellGrid.Shift(_previous, cols, 1, rect, dx, dy, -1);
    }

    Planes Take(int c, int h, int w, bool interleaved = true)
    {
        var p = _slots[_slot];
        if (p == null || p.C != c || p.H != h || p.W != w || p.Interleaved != interleaved)
            _slots[_slot] = p = new Planes(c, h, w, interleaved);
        _slot++;
        return p;
    }

    Planes Input(byte[] rgb, int h, int w, bool invert)
    {
        var p = Take(3, h, w, interleaved: false);
        int half = p.Stride / 2;
        var even = p.Even ??= new float[3 * p.Rows * half + 32];
        var odd = p.Odd ??= new float[3 * p.Rows * half + 32];
        var flip = Vector128.Create((byte)0xFF);
        Par.For(h, y =>
        {
            fixed (byte* src = rgb)
            fixed (
                float* ev = even,
                    od = odd
            )
            {
                byte* s = src + y * w * 3;
                int x0 = 0;
                if (Pixels.Accelerated)
                    for (; x0 + 16 <= w; x0 += 16)
                    {
                        Pixels.Split(s + x0 * 3, out var r, out var g, out var b);
                        if (invert)
                        {
                            r = Sse2.Xor(r, flip);
                            g = Sse2.Xor(g, flip);
                            b = Sse2.Xor(b, flip);
                        }
                        for (int c = 0; c < 3; c++)
                        {
                            var v =
                                c == 0 ? r
                                : c == 1 ? g
                                : b;
                            float* e = ev + (c * p.Rows + y + 1) * half,
                                o = od + (c * p.Rows + y + 1) * half;
                            Avx.Store(o + x0 / 2, Unit8(Ssse3.Shuffle(v, EvenBytes)));
                            Avx.Store(e + x0 / 2 + 1, Unit8(Ssse3.Shuffle(v, OddBytes)));
                        }
                    }
                for (int c = 0; c < 3; c++)
                {
                    float* e = ev + (c * p.Rows + y + 1) * half,
                        o = od + (c * p.Rows + y + 1) * half;
                    for (int x = x0; x < w; x += 2)
                    {
                        byte v0 = s[3 * x + c],
                            v1 = s[3 * x + 3 + c];
                        o[x / 2] = Unit[invert ? 255 - v0 : v0];
                        e[x / 2 + 1] = Unit[invert ? 255 - v1 : v1];
                    }
                }
            }
        });
        return p;
    }

    static Vector256<float> Unit8(Vector128<byte> bytes) =>
        Vector256.ConvertToSingle(Avx2.ConvertToVector256Int32(bytes)) / Vector256.Create(255f);

    static void Split(Planes x, float[] even, float[] odd)
    {
        int half = x.Stride / 2;
        Par.For(x.C * x.Rows, cy =>
        {
            fixed (
                float* src = x.Data,
                    ev = even,
                    od = odd
            )
            {
                float* row = src + cy * x.Stride,
                    e = ev + cy * half,
                    o = od + cy * half;
                int i = 0;
                if (Pixels.Accelerated)
                    for (; i + 8 <= half; i += 8)
                    {
                        var lo = Avx.LoadVector256(row + 2 * i);
                        var hi = Avx.LoadVector256(row + 2 * i + 8);
                        var a = Avx.Shuffle(lo, hi, 0b10_00_10_00).AsDouble();
                        var b = Avx.Shuffle(lo, hi, 0b11_01_11_01).AsDouble();
                        Avx.Store(e + i, Avx2.Permute4x64(a, 0b11_01_10_00).AsSingle());
                        Avx.Store(o + i, Avx2.Permute4x64(b, 0b11_01_10_00).AsSingle());
                    }
                for (; i < half; i++)
                {
                    e[i] = row[2 * i];
                    o[i] = row[2 * i + 1];
                }
            }
        });
    }

    Planes Forward(Planes x)
    {
        foreach (var layer in _layers)
        {
            if (layer.Pooled)
                x = Pool(x);
            else if (layer.Stride == 0)
                x = Point(layer, x);
            else
                x = Conv(layer, x);
        }
        return x;
    }

    Planes Pool(Planes x)
    {
        var o = Take(x.C, x.H / 2, x.W);
        var half = Vector256.Create(0.5f);
        Par.For(x.C * o.H, k =>
        {
            int c = k / o.H,
                y = k % o.H;
            fixed (
                float* src = x.Data,
                    dst = o.Data
            )
            {
                float* a = src + x.At(c, 2 * y, 0),
                    b = src + x.At(c, 2 * y + 1, 0),
                    d = dst + o.At(c, y, 0);
                for (int i = 0; i < x.W; i += 8)
                    ((Vector256.Load(a + i) + Vector256.Load(b + i)) * half).Store(d + i);
            }
        });
        return o;
    }

    Planes Conv(Layer l, Planes x)
    {
        int s = l.Stride,
            oh = s == 2 ? (x.H + 1) / 2 : x.H,
            ow = s == 2 ? (x.W + 1) / 2 : x.W;
        float[] even = x.Data,
            odd = x.Data;
        int rowLen = x.Stride;
        if (s == 2)
        {
            rowLen = x.Stride / 2;
            even = x.Even ??= new float[x.C * x.Rows * rowLen + 32];
            odd = x.Odd ??= new float[x.C * x.Rows * rowLen + 32];
            if (x.Interleaved)
                Split(x, even, odd);
        }
        var o = Take(l.Out, oh, ow);
        int per = l.In * 9;
        Par.For(oh, y =>
        {
            fixed (
                float* ev = even,
                    od = odd,
                    dst = o.Data,
                    wts = l.Weights,
                    bias = l.Bias
            )
            {
                for (int oc = 0; oc < l.Out; oc += 4)
                {
                    float* wb = wts + oc / 4 * per * 4;
                    for (int x0 = 0; x0 < ow; x0 += 16)
                    {
                        var a0 = Vector256.Create(bias[oc]);
                        var a1 = Vector256.Create(bias[oc + 1]);
                        var a2 = Vector256.Create(bias[oc + 2]);
                        var a3 = Vector256.Create(bias[oc + 3]);
                        Vector256<float> b0 = a0,
                            b1 = a1,
                            b2 = a2,
                            b3 = a3;
                        float* w = wb;
                        for (int ic = 0; ic < l.In; ic++)
                        for (int ky = 0; ky < 3; ky++)
                        {
                            int row = (ic * x.Rows + s * y + ky) * rowLen + x0;
                            Vector256<float> p0,
                                p1,
                                p2,
                                q0,
                                q1,
                                q2;
                            if (s == 2)
                            {
                                p0 = Vector256.Load(ev + row);
                                p1 = Vector256.Load(od + row);
                                p2 = Vector256.Load(ev + row + 1);
                                q0 = Vector256.Load(ev + row + 8);
                                q1 = Vector256.Load(od + row + 8);
                                q2 = Vector256.Load(ev + row + 9);
                            }
                            else
                            {
                                p0 = Vector256.Load(ev + row);
                                p1 = Vector256.Load(ev + row + 1);
                                p2 = Vector256.Load(ev + row + 2);
                                q0 = Vector256.Load(ev + row + 8);
                                q1 = Vector256.Load(ev + row + 9);
                                q2 = Vector256.Load(ev + row + 10);
                            }
                            a0 = Mad(p0, w[0], a0);
                            b0 = Mad(q0, w[0], b0);
                            a1 = Mad(p0, w[1], a1);
                            b1 = Mad(q0, w[1], b1);
                            a2 = Mad(p0, w[2], a2);
                            b2 = Mad(q0, w[2], b2);
                            a3 = Mad(p0, w[3], a3);
                            b3 = Mad(q0, w[3], b3);
                            a0 = Mad(p1, w[4], a0);
                            b0 = Mad(q1, w[4], b0);
                            a1 = Mad(p1, w[5], a1);
                            b1 = Mad(q1, w[5], b1);
                            a2 = Mad(p1, w[6], a2);
                            b2 = Mad(q1, w[6], b2);
                            a3 = Mad(p1, w[7], a3);
                            b3 = Mad(q1, w[7], b3);
                            a0 = Mad(p2, w[8], a0);
                            b0 = Mad(q2, w[8], b0);
                            a1 = Mad(p2, w[9], a1);
                            b1 = Mad(q2, w[9], b1);
                            a2 = Mad(p2, w[10], a2);
                            b2 = Mad(q2, w[10], b2);
                            a3 = Mad(p2, w[11], a3);
                            b3 = Mad(q2, w[11], b3);
                            w += 12;
                        }
                        float* d = dst + o.At(oc, y, 0) + x0;
                        int plane = o.Rows * o.Stride;
                        Store(l, a0, d);
                        Store(l, b0, d + 8);
                        Store(l, a1, d + plane);
                        Store(l, b1, d + plane + 8);
                        Store(l, a2, d + 2 * plane);
                        Store(l, b2, d + 2 * plane + 8);
                        Store(l, a3, d + 3 * plane);
                        Store(l, b3, d + 3 * plane + 8);
                    }
                }
                for (int c = 0; c < l.Out; c++)
                {
                    float* outRow = dst + o.At(c, y, 0);
                    for (int i = ow; i < (ow + 15) / 16 * 16; i++)
                        outRow[i] = 0;
                }
            }
        });
        return o;
    }

    static void Store(Layer l, Vector256<float> acc, float* at) =>
        (l.Relu ? Vector256.Max(acc, Vector256<float>.Zero) : acc).Store(at);

    Planes Point(Layer l, Planes x)
    {
        var o = Take(l.Out, x.H, x.W);
        Par.For(o.H, y =>
        {
            fixed (
                float* src = x.Data,
                    dst = o.Data,
                    wts = l.Weights,
                    bias = l.Bias
            )
                for (int oc = 0; oc < l.Out; oc += 4)
                {
                    int n = Math.Min(4, l.Out - oc);
                    float* wb = wts + oc / 4 * l.In * 4;
                    for (int x0 = 0; x0 < o.W; x0 += 16)
                    {
                        var a0 = Vector256.Create(bias[oc]);
                        var a1 = Vector256.Create(bias[oc + 1]);
                        var a2 = Vector256.Create(bias[oc + 2]);
                        var a3 = Vector256.Create(bias[oc + 3]);
                        Vector256<float> b0 = a0,
                            b1 = a1,
                            b2 = a2,
                            b3 = a3;
                        for (int ic = 0; ic < l.In; ic++)
                        {
                            float* p = src + x.At(ic, y, 0) + x0,
                                w = wb + ic * 4;
                            var v = Vector256.Load(p);
                            var u = Vector256.Load(p + 8);
                            a0 = Mad(v, w[0], a0);
                            b0 = Mad(u, w[0], b0);
                            a1 = Mad(v, w[1], a1);
                            b1 = Mad(u, w[1], b1);
                            a2 = Mad(v, w[2], a2);
                            b2 = Mad(u, w[2], b2);
                            a3 = Mad(v, w[3], a3);
                            b3 = Mad(u, w[3], b3);
                        }
                        float* d = dst + o.At(oc, y, 0) + x0;
                        int plane = o.Rows * o.Stride;
                        Store(l, a0, d);
                        Store(l, b0, d + 8);
                        if (n > 1)
                        {
                            Store(l, a1, d + plane);
                            Store(l, b1, d + plane + 8);
                        }
                        if (n > 2)
                        {
                            Store(l, a2, d + 2 * plane);
                            Store(l, b2, d + 2 * plane + 8);
                        }
                        if (n > 3)
                        {
                            Store(l, a3, d + 3 * plane);
                            Store(l, b3, d + 3 * plane + 8);
                        }
                    }
                }
        });
        return o;
    }

    static Vector256<float> Mad(Vector256<float> a, float w, Vector256<float> acc) =>
        Fma.IsSupported
            ? Fma.MultiplyAdd(a, Vector256.Create(w), acc)
            : acc + a * Vector256.Create(w);
}
