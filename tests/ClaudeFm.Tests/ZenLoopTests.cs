namespace ClaudeFm.Tests;

public class ZenLoopTests
{
    [Fact]
    public void ShippedLoopHasTheDocumentedShape()
    {
        var loop = ZenLoop.Load();
        Assert.Equal(3, loop.Palette.Length);
        Assert.Equal(24, loop.Width);
        Assert.Equal(15, loop.Height);
        Assert.Equal(420, loop.Frames.Length);
        Assert.Equal(15, loop.Fps);
        Assert.All(loop.Palette, c => Assert.InRange(c, 0, 0xFFFFFF));
        Assert.All(loop.Frames, frame =>
        {
            Assert.Equal(loop.Width * loop.Height, frame.Length);
            Assert.All(frame, v => Assert.InRange(v, 0, loop.Palette.Length));
            Assert.Contains(frame, v => v != 0);
        });
    }

    [Fact]
    public void ShippedLoopReadsBackAsWritten()
    {
        var loop = ZenLoop.Load();
        var copy = new MemoryStream();
        loop.Write(copy);
        copy.Position = 0;
        var again = ZenLoop.Read(copy);
        Assert.Equal(loop.Palette, again.Palette);
        Assert.Equal(loop.Frames, again.Frames);
        Assert.Equal(Resources.Read("zen.bin"), copy.ToArray());
    }
}
