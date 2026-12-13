namespace ClaudeFm.Tests;

public class ShadePaletteTests
{
    const int Body = 0xD87C61,
        Outline = 0xC5735A;

    static int Shift(int colour, int by) =>
        Math.Clamp((colour >> 16 & 255) + by, 0, 255) << 16
        | Math.Clamp((colour >> 8 & 255) + by, 0, 255) << 8
        | Math.Clamp((colour & 255) + by, 0, 255);

    [Fact]
    public void DrawsNearbyColoursInOneShade()
    {
        var palette = new ShadePalette();
        palette.Begin();
        int[] shades =
        [
            palette.Add(Body),
            palette.Add(Shift(Body, 3)),
            palette.Add(Shift(Body, -3)),
        ];
        palette.End();
        Assert.Single(shades.Select(palette.Colour).Distinct());
    }

    [Fact]
    public void KeepsBodyAndOutlineApart()
    {
        var palette = new ShadePalette();
        palette.Begin();
        int body = palette.Add(Body),
            outline = palette.Add(Outline);
        palette.End();
        Assert.NotEqual(palette.Colour(body), palette.Colour(outline));
    }

    [Fact]
    public void KeepsTheLastShadeForAColourHalfwayBetween()
    {
        var palette = new ShadePalette();
        palette.Begin();
        for (int i = 0; i < 20; i++)
        {
            palette.Add(Body);
            palette.Add(Outline);
        }
        palette.End();
        int halfway = PixelArt.Pack(
            ((Body >> 16 & 255) + (Outline >> 16 & 255)) / 2f + 1,
            ((Body >> 8 & 255) + (Outline >> 8 & 255)) / 2f,
            ((Body & 255) + (Outline & 255)) / 2f
        );
        palette.Begin();
        int shade = palette.Add(halfway);
        palette.End();
        int other = palette.Colour(shade) == Body ? Outline : Body;
        Assert.Equal(other, palette.Colour(shade, halfway, other));
    }
}
