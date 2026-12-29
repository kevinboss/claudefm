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

    static byte[] SearchFrame(int cx, int cy)
    {
        var rgb = new byte[CrabTracker.SearchWidth * CrabTracker.SearchHeight * 3];
        for (int y = cy - 3; y < cy + 3; y++)
        for (int x = cx - 3; x < cx + 3; x++)
        {
            int i = (y * CrabTracker.SearchWidth + x) * 3;
            rgb[i] = 217;
            rgb[i + 1] = 119;
            rgb[i + 2] = 87;
        }
        return rgb;
    }

    [Fact]
    public void DefaultScaleUsesTypicalCrabWidthBeforeFirstReading()
    {
        var tracker = new CrabTracker();
        var (_, _, w, _, _, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0);
        Assert.Equal(600, w);
    }

    [Fact]
    public void HoldsStillInsideTheDeadzoneAndSnapsHardOnCrossing()
    {
        const double columnPx = 6;
        var tracker = new CrabTracker();
        tracker.Update(SearchFrame(160, 90));
        var (x0, _, _, _, fx0, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        double start = x0 + fx0;

        for (int offset = 1; offset <= 8; offset++)
        {
            tracker.Update(SearchFrame(160 + offset, 90));
            var (x, _, _, _, fx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
            Assert.Equal(start, x + fx, 6);
        }

        tracker.Update(SearchFrame(169, 90));
        var (sx, _, _, _, sfx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        Assert.Equal(start + 9 * columnPx, sx + sfx, 6);

        tracker.Update(SearchFrame(170, 90));
        var (nx, _, _, _, nfx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        Assert.Equal(start + 10 * columnPx, nx + nfx, 6);
    }

    [Fact]
    public void ReEnablesTheDeadzoneAfterSettling()
    {
        const double columnPx = 6;
        var tracker = new CrabTracker();
        tracker.Update(SearchFrame(160, 90));
        var (x0, _, _, _, fx0, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        double start = x0 + fx0;

        tracker.Update(SearchFrame(169, 90));
        var (lx, _, _, _, lfx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        Assert.Equal(start + 9 * columnPx, lx + lfx, 6);

        for (int i = 0; i < 20; i++)
            tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);

        tracker.Update(SearchFrame(173, 90));
        var (mx, _, _, _, mfx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        double moved = mx + mfx;
        Assert.Equal(start + 13 * columnPx, moved, 6);

        for (int i = 0; i < 20; i++)
            tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);

        tracker.Update(SearchFrame(174, 90));
        var (sx, _, _, _, sfx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        double settled = sx + sfx;
        Assert.Equal(moved + columnPx, settled, 6);

        for (int i = 0; i < 31; i++)
            tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);

        tracker.Update(SearchFrame(180, 90));
        var (rx, _, _, _, rfx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        Assert.Equal(settled, rx + rfx, 6);
    }

    [Fact]
    public void HoldsTheCurrentCellAgainstSubCellJitterWhileLocked()
    {
        const double columnPx = 12;
        var tracker = new CrabTracker();
        tracker.Update(SearchFrame(160, 90));
        tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);

        tracker.Update(SearchFrame(178, 90));
        var (x0, _, _, _, fx0, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
        double locked = x0 + fx0;

        for (int i = 0; i < 10; i++)
        {
            tracker.Update(SearchFrame(i % 2 == 0 ? 179 : 178, 90));
            var (x, _, _, _, fx, _) = tracker.Crop(1920, 1080, 120, 34, 2, 1 / 15.0, columnPx);
            Assert.Equal(locked, x + fx, 6);
        }
    }

    [Fact]
    public void IgnoresASmallerColouredPatchFarFromTheCrab()
    {
        var tracker = new CrabTracker();
        var rgb = SearchFrame(160, 90);
        for (int y = 87; y <= 92; y++)
        for (int x = 250; x <= 253; x++)
        {
            int i = (y * CrabTracker.SearchWidth + x) * 3;
            rgb[i] = 217;
            rgb[i + 1] = 119;
            rgb[i + 2] = 87;
        }
        tracker.Update(rgb);
        var (x0, _, w, _, fx0, _) = tracker.Crop(1920, 1080, 58, 55, 2, 1 / 15.0, 5);
        double centre = x0 + fx0 + w / 2.0;
        double crab = (160 + 0.5) * (1920.0 / CrabTracker.SearchWidth);
        Assert.InRange(Math.Abs(centre - crab), 0, 10);
    }

    static void Paint(byte[] rgb, int x0, int y0, int x1, int y1, byte r, byte g, byte b)
    {
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
        {
            int i = (y * CrabTracker.SearchWidth + x) * 3;
            rgb[i] = r;
            rgb[i + 1] = g;
            rgb[i + 2] = b;
        }
    }

    [Fact]
    public void IgnoresALargerNonCrabColouredProp()
    {
        var tracker = new CrabTracker();
        var rgb = SearchFrame(150, 120);
        Paint(rgb, 250, 112, 270, 128, 209, 82, 77);
        Paint(rgb, 258, 112, 262, 128, 240, 210, 80);
        Paint(rgb, 40, 60, 65, 85, 60, 120, 220);
        tracker.Update(rgb);
        var (x0, _, w, _, fx0, _) = tracker.Crop(1920, 1080, 58, 55, 2, 1 / 15.0, 5);
        double centre = x0 + fx0 + w / 2.0;
        double crab = (150 + 0.5) * (1920.0 / CrabTracker.SearchWidth);
        Assert.InRange(Math.Abs(centre - crab), 0, 10);
    }

    [Fact]
    public void PicksTheLargestGroupInTwoDimensions()
    {
        var tracker = new CrabTracker();
        var rgb = SearchFrame(160, 120);
        Paint(rgb, 48, 38, 52, 42, 217, 119, 87);
        Paint(rgb, 268, 38, 272, 42, 217, 119, 87);
        tracker.Update(rgb);
        Assert.NotNull(tracker.Box);
        var box = tracker.Box!.Value;
        double cy = (box.Y0 + box.Y1) / 2.0 * CrabTracker.SearchHeight;
        Assert.InRange(Math.Abs(cy - 120), 0, 2);
    }

    [Fact]
    public void AcceleratedAndScalarTrackingAgree()
    {
        var random = new Random(17);
        var rgb = new byte[CrabTracker.SearchWidth * CrabTracker.SearchHeight * 3];
        random.NextBytes(rgb);
        Paint(rgb, 148, 114, 165, 128, 217, 119, 87);
        Paint(rgb, 260, 114, 280, 130, 209, 82, 77);
        Paint(rgb, 210, 5, 230, 25, 217, 119, 87);

        (double X0, double Y0, double X1, double Y1)? vector = null,
            scalar = null;
        Resources.WithAcceleration(true, () =>
        {
            var tracker = new CrabTracker();
            tracker.Update(rgb);
            vector = tracker.Box;
        });
        Resources.WithAcceleration(false, () =>
        {
            var tracker = new CrabTracker();
            tracker.Update(rgb);
            scalar = tracker.Box;
        });
        Assert.NotNull(vector);
        Assert.Equal(scalar, vector);
    }
}
