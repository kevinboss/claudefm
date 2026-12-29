namespace ClaudeFm.Tests;

public class GlyphNetTests
{
    const float SpacePenalty = 1,
        Margin = 0.3f;

    sealed record Layer(
        bool Pool,
        int Out,
        int In,
        int Kernel,
        int Stride,
        bool Relu,
        float[] Weights,
        float[] Bias
    );

    sealed record Network(int[] Chars, Layer[] Layers);

    static Network Parse(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        r.ReadBytes(4);
        var chars = new int[r.ReadInt32()];
        for (int i = 0; i < chars.Length; i++)
            chars[i] = r.ReadInt32();
        var layers = new Layer[r.ReadInt32()];
        for (int l = 0; l < layers.Length; l++)
        {
            int kind = r.ReadInt32(),
                oc = r.ReadInt32(),
                ic = r.ReadInt32(),
                k = r.ReadInt32(),
                stride = r.ReadInt32();
            if (kind == 1)
            {
                layers[l] = new Layer(true, 0, 0, 0, 0, false, [], []);
                continue;
            }
            bool relu = r.ReadInt32() != 0;
            var w = new float[oc * ic * k * k];
            for (int i = 0; i < w.Length; i++)
                w[i] = r.ReadSingle();
            var b = new float[oc];
            for (int i = 0; i < oc; i++)
                b[i] = r.ReadSingle();
            layers[l] = new Layer(false, oc, ic, k, stride, relu, w, b);
        }
        return new Network(chars, layers);
    }

    static float[,,] Forward(Network net, byte[] rgb, int cols, int rows)
    {
        int h = rows * AsciiAnalyzer.SamplesY,
            w = cols * AsciiAnalyzer.SamplesX;
        var x = new float[3, h, w];
        for (int y = 0; y < h; y++)
        for (int i = 0; i < w; i++)
        for (int c = 0; c < 3; c++)
            x[c, y, i] = rgb[(y * w + i) * 3 + c] / 255f;
        foreach (var layer in net.Layers)
            x =
                layer.Pool ? Pool(x)
                : layer.Kernel == 1 ? Point(layer, x)
                : Conv(layer, x);
        return x;
    }

    static float[,,] Pool(float[,,] x)
    {
        int c = x.GetLength(0),
            h = x.GetLength(1) / 2,
            w = x.GetLength(2);
        var o = new float[c, h, w];
        for (int k = 0; k < c; k++)
        for (int y = 0; y < h; y++)
        for (int i = 0; i < w; i++)
            o[k, y, i] = (x[k, 2 * y, i] + x[k, 2 * y + 1, i]) * 0.5f;
        return o;
    }

    static float[,,] Conv(Layer l, float[,,] x)
    {
        int h = x.GetLength(1),
            w = x.GetLength(2),
            s = l.Stride;
        int oh = s == 2 ? (h + 1) / 2 : h,
            ow = s == 2 ? (w + 1) / 2 : w;
        var o = new float[l.Out, oh, ow];
        for (int oc = 0; oc < l.Out; oc++)
        for (int y = 0; y < oh; y++)
        for (int i = 0; i < ow; i++)
        {
            float acc = l.Bias[oc];
            for (int ic = 0; ic < l.In; ic++)
            for (int ky = 0; ky < 3; ky++)
            for (int kx = 0; kx < 3; kx++)
            {
                int sy = s * y + ky - 1,
                    sx = s * i + kx - 1;
                float v = sy >= 0 && sy < h && sx >= 0 && sx < w ? x[ic, sy, sx] : 0;
                acc = Resources.Mad(v, l.Weights[((oc * l.In + ic) * 3 + ky) * 3 + kx], acc);
            }
            o[oc, y, i] = l.Relu ? Math.Max(acc, 0) : acc;
        }
        return o;
    }

    static float[,,] Point(Layer l, float[,,] x)
    {
        int h = x.GetLength(1),
            w = x.GetLength(2);
        var o = new float[l.Out, h, w];
        for (int oc = 0; oc < l.Out; oc++)
        for (int y = 0; y < h; y++)
        for (int i = 0; i < w; i++)
        {
            float acc = l.Bias[oc];
            for (int ic = 0; ic < l.In; ic++)
                acc = Resources.Mad(x[ic, y, i], l.Weights[oc * l.In + ic], acc);
            o[oc, y, i] = l.Relu ? Math.Max(acc, 0) : acc;
        }
        return o;
    }

    static int[] Choose(Network net, float[,,] logits, int[] previous)
    {
        int rows = logits.GetLength(1),
            cols = previous.Length / rows,
            space = Array.IndexOf(net.Chars, ' ');
        var chosen = new int[previous.Length];
        for (int y = 0; y < rows; y++)
        for (int x = 0; x < cols; x++)
        {
            float Score(int k) => logits[k, y, x] - (k == space ? SpacePenalty : 0);
            int best = 0;
            for (int k = 1; k < net.Chars.Length; k++)
                if (Score(k) > Score(best))
                    best = k;
            int o = y * cols + x,
                prev = previous[o];
            if (prev >= 0 && Score(prev) >= Score(best) - Margin)
                best = prev;
            chosen[o] = previous[o] = best;
        }
        return chosen;
    }

    static byte[] Picture(Random random, int cols, int rows)
    {
        var rgb = new byte[cols * AsciiAnalyzer.SamplesX * rows * AsciiAnalyzer.SamplesY * 3];
        random.NextBytes(rgb);
        return rgb;
    }

    static void Perturb(Random random, byte[] rgb)
    {
        for (int i = 0; i < rgb.Length; i++)
            rgb[i] = (byte)Math.Clamp(rgb[i] + random.Next(-12, 13), 0, 255);
    }

    [Theory]
    [InlineData(1, 1, true)]
    [InlineData(1, 1, false)]
    [InlineData(3, 2, true)]
    [InlineData(7, 5, true)]
    [InlineData(7, 5, false)]
    [InlineData(17, 3, true)]
    [InlineData(33, 9, true)]
    [InlineData(33, 9, false)]
    public void PicksTheSameCharactersAsAScalarReference(int cols, int rows, bool accelerated)
    {
        var reference = Parse(Resources.Read("glyphs.bin"));
        var random = new Random(cols * 1000 + rows);
        var rgb = Picture(random, cols, rows);
        var previous = Enumerable.Repeat(-1, cols * rows).ToArray();
        Resources.WithAcceleration(accelerated, () =>
        {
            var net = GlyphNet.Load();
            Assert.Equal(reference.Chars, net.Glyphs);
            for (int frame = 0; frame < 3; frame++)
            {
                var expected = Choose(reference, Forward(reference, rgb, cols, rows), previous);
                var actual = net.Run(rgb, cols, rows);
                Assert.Equal(expected, actual);
                Perturb(random, rgb);
            }
        });
    }

    [Fact]
    public void GivesTheSameCharactersWithAndWithoutAcceleration()
    {
        var rgb = Picture(new Random(5), 29, 7);
        int[] with = [],
            without = [];
        Resources.WithAcceleration(true, () => with = GlyphNet.Load().Run(rgb, 29, 7));
        Resources.WithAcceleration(false, () => without = GlyphNet.Load().Run(rgb, 29, 7));
        Assert.Equal(with, without);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void InvertMatchesComplementInput(bool accelerated)
    {
        var rgb = Picture(new Random(9), 19, 5);
        var flipped = rgb.Select(v => (byte)(255 - v)).ToArray();
        Resources.WithAcceleration(accelerated, () =>
        {
            var direct = GlyphNet.Load().Run(flipped, 19, 5, invert: false);
            var inverted = GlyphNet.Load().Run(rgb, 19, 5, invert: true);
            Assert.Equal(direct, inverted);
        });
    }

    [Theory]
    [InlineData(GlyphSet.Quadrants)]
    [InlineData(GlyphSet.Half)]
    public void LoadsEveryGlyphSetWithValidCharacters(GlyphSet set)
    {
        var net = GlyphNet.Load(set);
        Assert.Equal(GlyphNet.Characters(set), net.Glyphs);
        Assert.Contains(GlyphNet.BlockGlyph, net.Glyphs);
        var rgb = Picture(new Random((int)set + 1), 7, 4);
        Assert.Equal(7 * 4, net.Run(rgb, 7, 4).Length);
    }

    sealed record Spec(int Kind, int Out, int In, int Kernel, int Stride);

    static byte[] Write(int chars, IEnumerable<Spec> layers, int extraBytes = 0)
    {
        var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("GNET"u8);
            w.Write(chars);
            for (int i = 0; i < chars; i++)
                w.Write(i == 0 ? ' ' : 'a' + i);
            var list = layers.ToList();
            w.Write(list.Count);
            foreach (var l in list)
            {
                w.Write(l.Kind);
                w.Write(l.Out);
                w.Write(l.In);
                w.Write(l.Kernel);
                w.Write(l.Stride);
                if (l.Kind == 1)
                    continue;
                w.Write(1);
                for (int i = 0; i < l.Out * l.In * l.Kernel * l.Kernel + l.Out; i++)
                    w.Write(0.01f * (i % 7));
            }
            for (int i = 0; i < extraBytes; i++)
                w.Write((byte)0);
        }
        return stream.ToArray();
    }

    static readonly Spec[] Valid =
    [
        new(0, 4, 3, 3, 2),
        new(0, 8, 4, 3, 2),
        new(1, 0, 0, 0, 0),
        new(0, 8, 8, 3, 1),
        new(0, 5, 8, 1, 1),
    ];

    static Spec[] With(int index, Spec spec)
    {
        var layers = (Spec[])Valid.Clone();
        layers[index] = spec;
        return layers;
    }

    static GlyphNet Load(byte[] data) => GlyphNet.Load(new MemoryStream(data), "test.bin");

    [Fact]
    public void LoadsAWellFormedNetwork()
    {
        var net = Load(Write(5, Valid));
        Assert.Equal(2 * 3, net.Run(new byte[2 * 4 * 3 * 8 * 3], 2, 3).Length);
    }

    public static TheoryData<string, byte[]> Malformed() =>
        new()
        {
            { "data ends early", Write(5, Valid)[..^4] },
            { "data after the last layer", Write(5, Valid, extraBytes: 1) },
            { "multiple of 4", Write(5, With(1, new(0, 6, 4, 3, 2))) },
            { "input channels", Write(5, With(3, new(0, 8, 6, 3, 1))) },
            { "kernel size", Write(5, With(3, new(0, 8, 8, 5, 1))) },
            { "needs 1 or 2", Write(5, With(3, new(0, 8, 8, 3, 3))) },
            { "first layer needs stride 2", Write(5, With(0, new(0, 4, 3, 3, 1))) },
            { "first layer cannot pool", Write(5, [new(1, 0, 0, 0, 0), .. Valid]) },
            { "reduce the samples", Write(5, Valid.Where(l => l.Kind != 1)) },
            { "scores for", Write(6, Valid) },
            {
                "after a 1 x 1 layer",
                Write(
                    5,
                    [.. Valid[..4], new(0, 8, 8, 1, 1), new(0, 8, 8, 3, 1), new(0, 5, 8, 1, 1)]
                )
            },
            { "unknown kind", Write(5, With(2, new(2, 0, 0, 0, 0))) },
            { "not a character network", [.. "GNEX"u8, .. Write(5, Valid)[4..]] },
        };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void RejectsAMalformedNetwork(string problem, byte[] data)
    {
        var e = Assert.Throws<InvalidDataException>(() => Load(data));
        Assert.Contains("test.bin", e.Message);
        Assert.Contains(problem, e.Message);
    }
}
