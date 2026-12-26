namespace ClaudeFm.Tests;

public class SceneRecallTests
{
    const int W = 64,
        H = AsciiAnalyzer.SamplesY;

    static byte Scenery(int x) => (byte)(x * 37 % 256);

    static byte[] Picture(Func<int, byte> colour)
    {
        var rgb = new byte[W * H * 3];
        for (int y = 0; y < H; y++)
        for (int x = 0; x < W; x++)
        {
            int p = (y * W + x) * 3;
            rgb[p] = rgb[p + 1] = rgb[p + 2] = colour(x);
        }
        return rgb;
    }

    static bool[] Hidden(int from, int to)
    {
        var hidden = new bool[W * H];
        for (int y = 0; y < H; y++)
        for (int x = from; x < to; x++)
            hidden[y * W + x] = true;
        return hidden;
    }

    static byte FillAt(byte[] fill, int x) => fill[x * 3];

    [Fact]
    public void PutsBackSceneryThatScrolledBehindTheCrab()
    {
        var recall = new SceneRecall();
        recall.Apply(Picture(Scenery), null, null, W, H, null);
        var fill = new byte[W * H * 3];
        recall.Apply(Picture(x => Scenery(x + 4)), Hidden(24, 40), fill, W, H, null);
        for (int x = 24; x < 40; x++)
            Assert.Equal(Scenery(x + 4), FillAt(fill, x));
    }

    [Fact]
    public void LeavesTheFillAloneWhenTheRowDoesNotLineUp()
    {
        var recall = new SceneRecall();
        recall.Apply(Picture(Scenery), null, null, W, H, null);
        var random = new Random(3);
        var noise = Enumerable.Range(0, W).Select(_ => (byte)random.Next(256)).ToArray();
        var fill = new byte[W * H * 3];
        recall.Apply(Picture(x => noise[x]), Hidden(24, 40), fill, W, H, null);
        Assert.All(fill, b => Assert.Equal(0, b));
    }

    [Fact]
    public void DoesNotRememberSamplesNextToTheCrab()
    {
        var recall = new SceneRecall();
        recall.Apply(Picture(Scenery), Hidden(24, 40), new byte[W * H * 3], W, H, null);
        var fill = new byte[W * H * 3];
        recall.Apply(Picture(Scenery), Hidden(18, 46), fill, W, H, null);
        Assert.Equal(Scenery(18), FillAt(fill, 18));
        Assert.Equal(Scenery(19), FillAt(fill, 19));
        for (int x = 20; x < 24; x++)
            Assert.Equal(0, FillAt(fill, x));
    }

    [Fact]
    public void ForgetsEverythingOnReset()
    {
        var recall = new SceneRecall();
        recall.Apply(Picture(Scenery), null, null, W, H, null);
        recall.Reset();
        var fill = new byte[W * H * 3];
        recall.Apply(Picture(x => Scenery(x + 4)), Hidden(24, 40), fill, W, H, null);
        Assert.All(fill, b => Assert.Equal(0, b));
    }

    [Fact]
    public void KeepsRememberedSceneryWhenTheViewSlides()
    {
        const int cols = W / AsciiAnalyzer.SamplesX,
            rows = 2,
            h = rows * AsciiAnalyzer.SamplesY,
            dx = 2,
            dy = 1;
        var spec = new FrameSpec(cols, rows, cols, rows, 0, 0);
        byte[] Frame(int shiftX, int shiftY)
        {
            var rgb = new byte[W * h * 3];
            for (int y = 0; y < h; y++)
            for (int x = 0; x < W; x++)
            {
                int p = (y * W + x) * 3;
                byte v = Scenery(x + shiftX + (y + shiftY) * 5);
                rgb[p] = rgb[p + 1] = rgb[p + 2] = v;
            }
            return rgb;
        }
        var hidden = new bool[W * h];
        for (int y = 0; y < AsciiAnalyzer.SamplesY; y++)
        for (int x = 24; x < 40; x++)
            hidden[y * W + x] = true;

        var recall = new SceneRecall();
        recall.Apply(Frame(0, 0), null, null, W, h, null);
        recall.Shift(spec, dx, dy);
        var fill = new byte[W * h * 3];
        recall.Apply(
            Frame(dx * AsciiAnalyzer.SamplesX, dy * AsciiAnalyzer.SamplesY),
            hidden,
            fill,
            W,
            h,
            null
        );
        for (int x = 24; x < 40; x++)
            Assert.Equal(
                Scenery(x + dx * AsciiAnalyzer.SamplesX + dy * AsciiAnalyzer.SamplesY * 5),
                fill[x * 3]
            );
    }
}
