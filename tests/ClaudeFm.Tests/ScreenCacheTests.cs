namespace ClaudeFm.Tests;

public class ScreenCacheTests
{
    const int Cols = 40,
        Rows = 1;
    const int Body = 0xD87C61,
        Outline = 0xCE7A5F;

    static ScreenCache Shown(int colour)
    {
        var screen = new ScreenCache();
        screen.Resize(Cols, Rows);
        screen.Begin(null);
        for (int col = 0; col < Cols; col++)
            screen.Take(0, col, ' ', 0, colour);
        return screen;
    }

    [Fact]
    public void SkipsSmallChangesOutsideTheCrab()
    {
        var screen = Shown(Outline);
        screen.Begin(null);
        Assert.False(screen.Take(0, 30, ' ', 0, Body));
        Assert.Equal(Outline, screen.Bg[30]);
    }

    [Fact]
    public void SendsSmallChangesInTheCrab()
    {
        var screen = Shown(Outline);
        screen.Begin((2, 0, 5, 0));
        Assert.True(screen.Take(0, 3, ' ', 0, Body));
        Assert.Equal(Body, screen.Bg[3]);
    }

    [Fact]
    public void SendsSmallChangesWhereTheCrabWasLastFrame()
    {
        var screen = Shown(Outline);
        screen.Begin((2, 0, 5, 0));
        screen.Begin((10, 0, 12, 0));
        Assert.True(screen.Take(0, 3, ' ', 0, Body));
    }

    [Fact]
    public void SendsSmallChangesEverywhereInAnExactFrame()
    {
        var screen = Shown(Outline);
        screen.Begin(null, exact: true);
        Assert.True(screen.Take(0, 30, ' ', 0, Body));
    }

    [Fact]
    public void SkipsUnchangedCrabCells()
    {
        var screen = Shown(Body);
        screen.Begin((2, 0, 5, 0));
        Assert.False(screen.Take(0, 3, ' ', 0, Body));
    }
}
