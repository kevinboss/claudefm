namespace ClaudeFm.Tests;

public class AsciiAnalyzerTests
{
    static byte[] Canvas(int cols, int rows, byte r, byte g, byte b)
    {
        var rgb = new byte[cols * AsciiAnalyzer.SamplesX * rows * AsciiAnalyzer.SamplesY * 3];
        for (int i = 0; i < rgb.Length; i += 3)
        {
            rgb[i] = r;
            rgb[i + 1] = g;
            rgb[i + 2] = b;
        }
        return rgb;
    }

    static void FillRect(
        byte[] rgb,
        int cols,
        int cx,
        int cy,
        int sx0,
        int sx1,
        int sy0,
        int sy1,
        byte r,
        byte g,
        byte b
    )
    {
        int stride = cols * AsciiAnalyzer.SamplesX;
        for (int sy = sy0; sy < sy1; sy++)
        for (int sx = sx0; sx < sx1; sx++)
        {
            int p =
                ((cy * AsciiAnalyzer.SamplesY + sy) * stride + cx * AsciiAnalyzer.SamplesX + sx)
                * 3;
            rgb[p] = r;
            rgb[p + 1] = g;
            rgb[p + 2] = b;
        }
    }

    static bool IsBlockElement(int ch) =>
        ch is (>= 0x2580 and <= 0x2590) or (>= 0x2594 and <= 0x259F);

    static bool IsHalfOrSpace(int ch) => ch is ' ' or 0x2580 or 0x2584;

    [Fact]
    public void HalfModeUsesOnlyHalfBlocksForBlocksAndColour()
    {
        const int cols = 12,
            rows = 8;
        var rgb = Canvas(cols, rows, 240, 240, 232);
        for (int cy = 1; cy < 6; cy++)
        for (int cx = 1; cx < 6; cx++)
            FillRect(rgb, cols, cx, cy, 0, 4, 0, 8, 20, 20, 18);
        FillRect(rgb, cols, 8, 3, 0, 2, 0, 4, 220, 110, 40);

        var analyzer = new AsciiAnalyzer(GlyphSet.Half);
        analyzer.Measure(rgb);
        var frame = analyzer.Analyze(rgb, cols, rows);

        foreach (int ch in frame.Chars)
            if (IsBlockElement(ch))
                Assert.True(IsHalfOrSpace(ch), $"Unexpected block U+{ch:X4}");
    }

    [Theory]
    [InlineData(false, "xterm-256color", null, null, null, null, GlyphSet.Quadrants)]
    [InlineData(false, "linux", null, null, null, null, GlyphSet.Half)]
    [InlineData(false, "xterm-256color", null, "Apple_Terminal", null, null, GlyphSet.Half)]
    [InlineData(true, null, null, null, null, null, GlyphSet.Half)]
    [InlineData(true, null, "wt-1", null, null, null, GlyphSet.Quadrants)]
    public void DetectsTerminalGlyphSet(
        bool isWindows,
        string? term,
        string? wtSession,
        string? termProgram,
        string? conEmuPid,
        string? ansicon,
        GlyphSet expected
    )
    {
        Assert.Equal(
            expected,
            GlyphSets.Detect(isWindows, term, wtSession, termProgram, conEmuPid, ansicon)
        );
    }
}
