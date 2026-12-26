namespace ClaudeFm.Tests;

public class SceneFillTests
{
    const int W = 64,
        H = AsciiAnalyzer.SamplesY;
    const double CellPx = 8;

    static (byte[] Rgb, bool[] Hidden, byte[] Fill) Picture(
        Func<int, byte> colour,
        int from,
        int to
    )
    {
        var rgb = new byte[W * H * 3];
        var hidden = new bool[W * H];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int i = y * W + x;
            rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = colour(x);
            hidden[i] = x >= from && x < to;
        }
        return (rgb, hidden, new byte[rgb.Length]);
    }

    static double[] Offsets(double value) => Enumerable.Repeat(value, H).ToArray();

    [Fact]
    public void RepeatsThePatternInPhaseWithThePicture()
    {
        byte[] pattern = [10, 80, 150, 220];
        var (rgb, hidden, fill) = Picture(x => pattern[x % 4], 24, 40);
        new SceneFill().Fill(rgb, hidden, fill, W, H, Offsets(0), 0, CellPx, 0);
        for (int y = 0; y < H; y++)
        for (int x = 24; x < 40; x++)
            Assert.Equal(pattern[x % 4], fill[(y * W + x) * 3]);
    }

    [Theory]
    [InlineData(1.0, 50)]
    [InlineData(-1.0, 200)]
    public void TakesTheSideTheSceneryScrollsInFrom(double step, byte expected)
    {
        var (rgb, hidden, fill) = Picture(x => x < 32 ? (byte)50 : (byte)200, 24, 40);
        var sceneFill = new SceneFill();
        double offset = 4;
        for (int frame = 0; frame < 3; frame++, offset += step)
            sceneFill.Fill(rgb, hidden, fill, W, H, Offsets(offset), 0, CellPx, 0);
        for (int x = 24; x < 40; x++)
            Assert.Equal(expected, fill[x * 3]);
    }

    [Fact]
    public void FillsBackgroundWhenNoSceneryIsVisible()
    {
        var (rgb, hidden, fill) = Picture(_ => 90, 0, W);
        var stale = new bool[W * H];
        new SceneFill().Fill(rgb, hidden, fill, W, H, Offsets(0), 0, CellPx, 0x112233, stale);
        Assert.All(stale, Assert.True);
        Assert.Equal(new byte[] { 0x11, 0x22, 0x33 }, fill[..3]);
    }

    [Fact]
    public void HoldKeepsFilledCellsAndMovesThemWithTheScenery()
    {
        const int cols = 4,
            fw = cols * AsciiAnalyzer.SamplesX;
        var hidden = new bool[fw * AsciiAnalyzer.SamplesY];
        for (int y = 0; y < AsciiAnalyzer.SamplesY; y++)
        for (int x = AsciiAnalyzer.SamplesX; x < fw; x++)
            hidden[y * fw + x] = true;
        var hold = new FillHold();
        var first = new CellFrame(cols, 1);
        int[] firstChars = [1, 2, 3, 4];
        firstChars.CopyTo(first.Chars, 0);
        hold.Apply(first, hidden, fw, [0], 0);
        var second = new CellFrame(cols, 1);
        int[] secondChars = [5, 6, 7, 8];
        secondChars.CopyTo(second.Chars, 0);
        hold.Apply(second, hidden, fw, [1], 1 / 15.0);
        int[] expected = [5, 6, 2, 3];
        Assert.Equal(expected, second.Chars);
    }

    [Fact]
    public void HoldReadsCellsFreshAfterHalfASecond()
    {
        const int cols = 2,
            fw = cols * AsciiAnalyzer.SamplesX;
        var hidden = new bool[fw * AsciiAnalyzer.SamplesY];
        Array.Fill(hidden, true);
        var hold = new FillHold();
        CellFrame Frame(int ch, double time)
        {
            var f = new CellFrame(cols, 1);
            Array.Fill(f.Chars, ch);
            hold.Apply(f, hidden, fw, [0], time);
            return f;
        }
        Frame('#', 0);
        Assert.Equal('#', Frame(' ', 0.4).Chars[0]);
        Assert.Equal(' ', Frame(' ', 0.6).Chars[0]);
    }

    [Fact]
    public void MovesRowSpeedsWhenTheViewSlidesVertically()
    {
        const int cols = W / AsciiAnalyzer.SamplesX,
            rows = 2,
            h = rows * AsciiAnalyzer.SamplesY;
        var spec = new FrameSpec(cols, rows, cols, rows, 0, 0);
        var rgb = new byte[W * h * 3];
        var hidden = new bool[W * h];
        for (int y = 0; y < h; y++)
        for (int x = 0; x < W; x++)
        {
            int i = y * W + x;
            rgb[i * 3] = rgb[i * 3 + 1] = rgb[i * 3 + 2] = x < 32 ? (byte)50 : (byte)200;
            hidden[i] = x >= 24 && x < 40;
        }
        var fill = new byte[rgb.Length];
        var sceneFill = new SceneFill();
        var offsets = new double[h];
        double top = 4,
            bottom = 4;
        for (int frame = 0; frame < 3; frame++, top += 1, bottom -= 1)
        {
            Array.Fill(offsets, top, 0, AsciiAnalyzer.SamplesY);
            Array.Fill(offsets, bottom, AsciiAnalyzer.SamplesY, AsciiAnalyzer.SamplesY);
            sceneFill.Fill(rgb, hidden, fill, W, h, offsets, 0, CellPx, 0);
        }
        sceneFill.Shift(spec, 1);
        Array.Fill(offsets, bottom, 0, AsciiAnalyzer.SamplesY);
        Array.Fill(offsets, 4, AsciiAnalyzer.SamplesY, AsciiAnalyzer.SamplesY);
        sceneFill.Fill(rgb, hidden, fill, W, h, offsets, 0, CellPx, 0);
        for (int x = 24; x < 40; x++)
            Assert.Equal(200, fill[x * 3]);
    }
}
