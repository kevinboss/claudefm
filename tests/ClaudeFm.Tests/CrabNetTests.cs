namespace ClaudeFm.Tests;

public class CrabNetTests
{
    const int Points = 8,
        Patch = 3 * Points * Points,
        Margin = 14,
        Block = 4;
    const float High = 0.7f;

    sealed record Network(
        int Width,
        int Layers,
        float[] Stem,
        float[] StemBias,
        float[][] Body,
        float[][] BodyBias,
        float[] Head,
        float[] HeadBias
    );

    static Network Parse(byte[] data)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        r.ReadBytes(4);
        r.ReadInt32();
        r.ReadInt32();
        int width = r.ReadInt32(),
            layers = r.ReadInt32();
        float[] Floats(int n)
        {
            var v = new float[n];
            for (int i = 0; i < n; i++)
                v[i] = r.ReadSingle();
            return v;
        }
        var stem = Floats(width * Patch);
        var stemBias = Floats(width);
        var body = new float[layers][];
        var bodyBias = new float[layers][];
        for (int l = 0; l < layers; l++)
            (body[l], bodyBias[l]) = (Floats(width * width * 9), Floats(width));
        var head = Floats(4 * width);
        return new Network(width, layers, stem, stemBias, body, bodyBias, head, Floats(4));
    }

    static float[] Across(byte[] rgb, int row, int w, double x0, double p, int count, int channel)
    {
        var line = new float[count];
        for (int j = 0; j < count; j++)
        {
            double x = x0 + (j + 0.5) * p / Points - 0.5,
                f = Math.Floor(x);
            int a = Math.Clamp((int)f, 0, w - 1),
                b = Math.Clamp((int)f + 1, 0, w - 1);
            float tx = (float)(x - f),
                sx = 1 - tx;
            line[j] = sx * rgb[(row * w + a) * 3 + channel] + tx * rgb[(row * w + b) * 3 + channel];
        }
        return line;
    }

    static float[,,] Sample(
        byte[] rgb,
        int w,
        int h,
        double x0,
        double y0,
        double p,
        int rows,
        int cols
    )
    {
        var patches = new float[rows, cols, Patch];
        for (int i = 0; i < rows * Points; i++)
        {
            double y = y0 + (i + 0.5) * p / Points - 0.5,
                f = Math.Floor(y);
            int ya = Math.Clamp((int)f, 0, h - 1),
                yb = Math.Clamp((int)f + 1, 0, h - 1);
            float ty = (float)(y - f),
                sy = 1 - (float)(y - f);
            for (int ch = 0; ch < 3; ch++)
            {
                var upper = Across(rgb, ya, w, x0, p, cols * Points, ch);
                var lower = Across(rgb, yb, w, x0, p, cols * Points, ch);
                for (int j = 0; j < cols * Points; j++)
                {
                    float v = Resources.Mad(sy, upper[j], ty * lower[j]);
                    patches[
                        i / Points,
                        j / Points,
                        ch * Points * Points + i % Points * Points + j % Points
                    ] = MathF.Round(v) / 255f;
                }
            }
        }
        return patches;
    }

    static float[,,] Forward(Network n, float[,,] patches, int rows, int cols)
    {
        var a = new float[rows, cols, n.Width];
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        for (int o = 0; o < n.Width; o++)
        {
            float acc = n.StemBias[o];
            for (int k = 0; k < Patch; k++)
                acc = Resources.Mad(patches[r, c, k], n.Stem[o * Patch + k], acc);
            a[r, c, o] = Math.Max(acc, 0);
        }
        for (int l = 0; l < n.Layers; l++)
        {
            var b = new float[rows, cols, n.Width];
            for (int r = l + 1; r < rows - l - 1; r++)
            for (int c = l + 1; c < cols - l - 1; c++)
            for (int o = 0; o < n.Width; o++)
            {
                float acc = n.BodyBias[l][o];
                for (int t = 0; t < 9; t++)
                for (int i = 0; i < n.Width; i++)
                    acc = Resources.Mad(
                        a[r + t / 3 - 1, c + t % 3 - 1, i],
                        n.Body[l][(o * n.Width + i) * 9 + t],
                        acc
                    );
                b[r, c, o] = Math.Max(acc, 0);
            }
            a = b;
        }
        var outs = new float[rows, cols, 4];
        for (int r = n.Layers; r < rows - n.Layers; r++)
        for (int c = n.Layers; c < cols - n.Layers; c++)
        for (int k = 0; k < 4; k++)
        {
            double acc = 0;
            for (int i = 0; i < n.Width; i++)
                acc += (double)a[r, c, i] * n.Head[k * n.Width + i];
            outs[r, c, k] = (float)(n.HeadBias[k] + acc);
        }
        return outs;
    }

    static float Sigmoid(float v) => 1 / (1 + MathF.Exp(-v));

    static bool NearRounding(float v) => Math.Abs(255 / (1 + MathF.Exp(-v)) % 1 - 0.5f) < 1e-3f;

    sealed record Case(
        int Width,
        int Height,
        int Left,
        int Top,
        double Pitch,
        double OriginX,
        double OriginY,
        int Cols,
        int Rows,
        (int, int, int, int) Coloured
    );

    public static TheoryData<int> Cases() => new() { 0, 1, 2, 3, 4 };

    static readonly Case[] All =
    [
        new(64, 64, 0, 0, 4.75, 0, 0, 14, 14, (2, 9, 3, 10)),
        new(41, 37, 100, 200, 5.1, 100.3, 199.2, 9, 8, (4, 4, 4, 4)),
        new(30, 30, 10, 10, 4.2, 10, 10, 7, 7, (3, 3, 3, 3)),
        new(97, 61, 0, 0, 4.75, -1.4, 0.6, 21, 13, (5, 15, 4, 8)),
        new(301, 157, 512, 300, 4.75, 512.7, 301.9, 63, 33, (20, 40, 10, 20)),
    ];

    [Theory]
    [MemberData(nameof(Cases))]
    public void DecidesLikeAScalarReference(int index)
    {
        var t = All[index];
        var reference = Parse(Resources.Read("crab.bin"));
        var rgb = new byte[t.Width * t.Height * 3];
        new Random(index + 11).NextBytes(rgb);
        var rules = new CrabSprite
        {
            Pitch = t.Pitch,
            OriginX = t.OriginX,
            OriginY = t.OriginY,
            Cols = t.Cols,
            Rows = t.Rows,
            Colours = Enumerable.Repeat(-1, t.Cols * t.Rows).ToArray(),
            Coloured = t.Coloured,
            Blends = new bool[t.Cols * t.Rows],
        };
        int ctx = reference.Layers;
        var (cc0, cc1, cr0, cr1) = t.Coloured;
        int c0 = Math.Max(cc0 - Margin - ctx, 0),
            c1 = Math.Min(cc1 + 1 + Margin + ctx, t.Cols);
        int r0 = Math.Max(cr0 - Margin - ctx, 0),
            r1 = Math.Min(cr1 + 1 + Margin + ctx, t.Rows);
        int cols = c1 - c0,
            rows = r1 - r0,
            padded = (cols + Block - 1) / Block * Block;
        var patches = Sample(
            rgb,
            t.Width,
            t.Height,
            t.OriginX + c0 * t.Pitch - t.Left,
            t.OriginY + r0 * t.Pitch - t.Top,
            t.Pitch,
            rows,
            cols
        );
        var expected = Forward(reference, patches, rows, cols);

        var results = new List<(int[] Colours, int[] Unsnapped, float[] Outputs)>();
        foreach (bool accelerated in new[] { true, false })
            Resources.WithAcceleration(accelerated, () =>
            {
                var net = CrabNet.Load();
                var sprite = net.Read(rules, rgb, t.Width, t.Height, t.Left, t.Top);
                results.Add(
                    (
                        sprite.Colours,
                        net.Unsnapped[..sprite.Colours.Length].ToArray(),
                        net.Outputs[..(rows * padded * 4)].ToArray()
                    )
                );
            });
        Assert.Equal(results[0].Colours, results[1].Colours);
        Assert.Equal(results[0].Outputs, results[1].Outputs);

        var (_, colours, outputs) = results[0];
        int compared = 0;
        for (int r = ctx; r < rows - ctx; r++)
        for (int c = ctx; c < cols - ctx; c++)
        {
            for (int k = 0; k < 4; k++)
                Assert.Equal(expected[r, c, k], outputs[(r * padded + c) * 4 + k], 1e-4f);
            float logit = expected[r, c, 0];
            if (
                Math.Abs(Sigmoid(logit) - High) < 1e-4f
                || Enumerable.Range(1, 3).Any(k => NearRounding(expected[r, c, k]))
            )
                continue;
            int want = -1;
            if (Sigmoid(logit) > High)
                want =
                    Channel(expected[r, c, 1]) << 16
                    | Channel(expected[r, c, 2]) << 8
                    | Channel(expected[r, c, 3]);
            Assert.Equal(want, colours[(r + r0) * t.Cols + c + c0]);
            compared++;
        }
        Assert.True(compared > 0);
    }

    static int Channel(float v) =>
        (int)Math.Clamp(MathF.Round(255 / (1 + MathF.Exp(-v)), MidpointRounding.ToEven), 0, 255);

    static byte[] Write(
        int version = 1,
        int points = Points,
        int width = 4,
        int layers = 2,
        int extraBytes = 0,
        int missingBytes = 0
    )
    {
        var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true))
        {
            w.Write("CNET"u8);
            w.Write(version);
            w.Write(points);
            w.Write(width);
            w.Write(layers);
            int floats =
                width * Patch + width + layers * (width * width * 9 + width) + 4 * width + 4;
            for (int i = 0; i < floats; i++)
                w.Write(0.01f * (i % 5));
            for (int i = 0; i < extraBytes; i++)
                w.Write((byte)0);
        }
        return stream.ToArray()[..^missingBytes];
    }

    [Fact]
    public void LoadsAWellFormedNetwork() => CrabNet.Load(new MemoryStream(Write()), "test.bin");

    public static TheoryData<string, byte[]> Malformed() =>
        new()
        {
            { "data ends early", Write(missingBytes: 4) },
            { "data after the head", Write(extraBytes: 1) },
            { "version", Write(version: 2) },
            { "points per square", Write(points: 4) },
            { "17 channels", Write(width: 17) },
            { "0 channels", Write(width: 0) },
            { "0 layers", Write(layers: 0) },
            { "not a crab network", [.. "CNEX"u8, .. Write()[4..]] },
        };

    [Theory]
    [MemberData(nameof(Malformed))]
    public void RejectsAMalformedNetwork(string problem, byte[] data)
    {
        var e = Assert.Throws<InvalidDataException>(() =>
            CrabNet.Load(new MemoryStream(data), "test.bin")
        );
        Assert.Contains("test.bin", e.Message);
        Assert.Contains(problem, e.Message);
    }
}
