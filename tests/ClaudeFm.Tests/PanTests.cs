namespace ClaudeFm.Tests;

public class PanTests
{
    [Fact]
    public void GridShiftMovesValuesWithinTheRectangle()
    {
        int[] grid = Enumerable.Range(0, 6 * 4).ToArray();
        CellGrid.Shift(grid, 6, 1, (1, 1, 4, 2), 1, 1, -1);
        int[] expected =
        [
            0,
            1,
            2,
            3,
            4,
            5,
            6,
            14,
            15,
            16,
            -1,
            11,
            12,
            -1,
            -1,
            -1,
            -1,
            17,
            18,
            19,
            20,
            21,
            22,
            23,
        ];
        Assert.Equal(expected, grid);
    }

    [Fact]
    public void GridShiftMovesWholePoints()
    {
        byte[] grid = [1, 2, 3, 4, 5, 6];
        CellGrid.Shift(grid, 3, 2, (0, 0, 3, 1), -1, 0, (byte)0);
        Assert.Equal(new byte[] { 0, 0, 1, 2, 3, 4 }, grid);
    }

    [Fact]
    public void ShiftedCellsKeepTheirCharactersWhenThePictureSlides()
    {
        const int cols = 24,
            rows = 10,
            dx = 3,
            dy = 1;
        int w = cols * AsciiAnalyzer.SamplesX,
            h = rows * AsciiAnalyzer.SamplesY;
        var random = new Random(7);
        var wide = new byte[
            (w + dx * AsciiAnalyzer.SamplesX) * (h + dy * AsciiAnalyzer.SamplesY) * 3
        ];
        int wideW = w + dx * AsciiAnalyzer.SamplesX;
        for (int i = 0; i < wide.Length; i += 3)
        {
            byte v = (byte)(random.Next(3) == 0 ? random.Next(256) : 230);
            wide[i] = wide[i + 1] = wide[i + 2] = v;
        }
        byte[] Window(int left, int top)
        {
            var rgb = new byte[w * h * 3];
            for (int y = 0; y < h; y++)
                Array.Copy(wide, ((top + y) * wideW + left) * 3, rgb, y * w * 3, w * 3);
            return rgb;
        }

        var spec = new FrameSpec(cols, rows, cols, rows, 0, 0);
        var analyzer = new AsciiAnalyzer();
        var before = Window(0, 0);
        CellFrame first = null!;
        for (int i = 0; i < 2; i++)
        {
            analyzer.Measure(before);
            first = analyzer.Analyze(before, cols, rows);
        }

        analyzer.Shift(spec, dx, dy);
        var after = Window(dx * AsciiAnalyzer.SamplesX, dy * AsciiAnalyzer.SamplesY);
        analyzer.Measure(after);
        var second = analyzer.Analyze(after, cols, rows);

        Assert.False(analyzer.Cut);
        for (int y = 0; y < rows - dy; y++)
        for (int x = 0; x < cols - dx; x++)
        {
            int now = y * cols + x,
                then = (y + dy) * cols + x + dx;
            Assert.Equal(first.Chars[then], second.Chars[now]);
            Assert.Equal(first.Fg[then], second.Fg[now]);
            Assert.Equal(first.Bg[then], second.Bg[now]);
        }
    }

    [Fact]
    public void AlignedSectionLiesOnWholeCellsFromTheCrabGrid()
    {
        var colours = Enumerable.Repeat(0xD97757, 5 * 5).ToArray();
        var crab = new CrabSprite
        {
            Pitch = 4.75,
            OriginX = 901.3,
            OriginY = 517.8,
            Cols = 5,
            Rows = 5,
            Colours = colours,
            Coloured = (0, 4, 0, 4),
        };
        var tracker = new CrabTracker();
        tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, 4.75);
        tracker.Align(crab, false);
        var (x, y, w, h, fx, fy) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, 4.75);
        var shown = FrameSpec.Fit(120, 34, 2, (double)w / h);
        double cellW = (double)w / shown.ImageCols,
            cellH = (double)h / shown.ImageRows;
        var (middleX, middleY) = crab.BodyMiddle();
        double lineX = crab.OriginX + Math.Round(middleX) * crab.Pitch,
            lineY = crab.OriginY + Math.Round(middleY) * crab.Pitch;
        double cellsX = (lineX - x - fx) / cellW,
            cellsY = (lineY - y - fy) / cellH;
        Assert.Equal(Math.Round(cellsX), cellsX, 6);
        Assert.Equal(Math.Round(cellsY), cellsY, 6);
        Assert.Equal(0, x % 2);
        Assert.Equal(0, y % 2);
        Assert.InRange(fx, 0, 2);
        Assert.InRange(fy, 0, 2);
    }
}
