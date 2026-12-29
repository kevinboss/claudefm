using System.Numerics;
using System.Runtime.Intrinsics;

namespace ClaudeFm;

sealed class CrabTracker
{
    public const int SearchWidth = 320,
        SearchHeight = 180;

    const int MinSaturation = 60;
    const int MinPixels = 12;
    const double DeadzoneCols = 8;
    const double SettleCols = 3;
    const double SettleSeconds = 2;
    const int ClusterGap = 8;

    const int FullWidthCols = 384;

    const double CellHold = 0.75;

    const double GridApart = 0.25;

    double _cx = 0.5,
        _cy = 0.5;
    double _vx = double.NaN,
        _vy;
    bool _locked;
    double _stillX,
        _stillY,
        _stillSeconds;
    double _snapX = double.NaN,
        _snapY = double.NaN;
    (double X, double Y)? _grid;
    double _cellW,
        _cellH;

    /// <summary>
    /// Aligns the cell borders of the section from <see cref="Crop"/> with the pixel grid of <paramref name="crab"/> so
    /// a stationary crab lies on whole cells across and whole blocks (half cells) down. <paramref name="crab"/> is a
    /// fresh reading of the crab. The first reading sets the grid. After that, only the first reading after a scene cut
    /// (<paramref name="cut"/>) moves the grid, and only where the crab's grid is more than a quarter of a cell across
    /// or of a block down from the stored grid. In between, the section moves by whole cells.
    /// </summary>
    public void Align(CrabSprite crab, bool cut)
    {
        var (middleX, middleY) = crab.BodyMiddle();
        double x = crab.OriginX + Math.Round(middleX) * crab.Pitch,
            y = crab.OriginY + Math.Round(middleY) * crab.Pitch;
        double stepX = _cellW > 0 ? _cellW : crab.Pitch,
            stepY = _cellH > 0 ? _cellH / 2 : crab.Pitch;
        if (
            _grid is not { } grid
            || cut && (Off(x - grid.X, stepX) > GridApart || Off(y - grid.Y, stepY) > GridApart)
        )
            _grid = (x, y);
    }

    static double Off(double distance, double step) =>
        Math.Abs(distance / step - Math.Round(distance / step));

    /// <summary>Looks for the crab in an RGB24 frame of <see cref="SearchWidth"/> x <see cref="SearchHeight"/>.</summary>
    public void Update(byte[] rgb)
    {
        Span<int> xs = stackalloc int[SearchWidth],
            ys = stackalloc int[SearchHeight];
        xs.Clear();
        ys.Clear();
        int count = Pixels.Accelerated ? CountVector(rgb, xs, ys) : CountScalar(rgb, xs, ys);
        if (count < MinPixels)
        {
            Box = null;
            return;
        }

        var (cx, x0, x1) = Span(xs);
        var (cy, y0, y1) = Span(ys);

        _cx = cx;
        _cy = cy;
        Box = (x0, y0, x1, y1);
    }

    static int CountScalar(byte[] rgb, Span<int> xs, Span<int> ys)
    {
        int count = 0;
        for (int y = 0; y < SearchHeight; y++)
        for (int x = 0; x < SearchWidth; x++)
        {
            if (x > SearchWidth * 0.68 && y < SearchHeight * 0.13)
                continue;
            int p = (y * SearchWidth + x) * 3;
            int r = rgb[p],
                g = rgb[p + 1],
                b = rgb[p + 2];
            if (Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) < MinSaturation)
                continue;
            xs[x]++;
            ys[y]++;
            count++;
        }
        return count;
    }

    static unsafe int CountVector(byte[] rgb, Span<int> xs, Span<int> ys)
    {
        int count = 0,
            cornerStart = 0;
        while (cornerStart < SearchWidth && !(cornerStart > SearchWidth * 0.68))
            cornerStart++;
        fixed (byte* src = rgb)
            for (int y = 0; y < SearchHeight; y++)
            {
                int end = y < SearchHeight * 0.13 ? cornerStart : SearchWidth;
                for (int x0 = 0; x0 < end; x0 += 16)
                {
                    Pixels.Split(src + (y * SearchWidth + x0) * 3, out var r, out var g, out var b);
                    var weak = Vector128.LessThan(
                        Vector128.Max(r, Vector128.Max(g, b))
                            - Vector128.Min(r, Vector128.Min(g, b)),
                        Vector128.Create((byte)MinSaturation)
                    );
                    uint bits = ~weak.ExtractMostSignificantBits() & 0xFFFF;
                    if (end - x0 < 16)
                        bits &= (1u << end - x0) - 1;
                    count += BitOperations.PopCount(bits);
                    ys[y] += BitOperations.PopCount(bits);
                    for (; bits != 0; bits &= bits - 1)
                        xs[x0 + BitOperations.TrailingZeroCount(bits)]++;
                }
            }
        return count;
    }

    static (double Mid, double Lo, double Hi) Span(ReadOnlySpan<int> histogram)
    {
        int bestStart = 0,
            bestEnd = -1,
            bestCount = 0;
        int start = -1,
            end = -1,
            count = 0;
        for (int i = 0; i < histogram.Length; i++)
        {
            int n = histogram[i];
            if (n == 0)
                continue;
            if (start < 0 || i - end > ClusterGap)
            {
                if (count > bestCount)
                    (bestStart, bestEnd, bestCount) = (start, end, count);
                start = i;
                count = 0;
            }
            end = i;
            count += n;
        }
        if (count > bestCount)
            (bestStart, bestEnd, bestCount) = (start, end, count);

        var slice = histogram.Slice(bestStart, bestEnd - bestStart + 1);
        int lo = bestCount / 50,
            hi = bestCount - 1 - bestCount / 50;
        double mid =
            (bestStart + Rank(slice, lo) + bestStart + Rank(slice, hi) + 1)
            / 2.0
            / histogram.Length;
        int el = bestCount / 200,
            eh = bestCount - 1 - bestCount / 200;
        return (
            mid,
            (double)(bestStart + Rank(slice, el)) / histogram.Length,
            (bestStart + Rank(slice, eh) + 1.0) / histogram.Length
        );
    }

    static int Rank(ReadOnlySpan<int> histogram, int rank)
    {
        int seen = 0,
            value = 0;
        while ((seen += histogram[value]) <= rank)
            value++;
        return value;
    }

    public (double X0, double Y0, double X1, double Y1)? Box { get; private set; }

    /// <summary>
    /// Section of a <paramref name="frameW"/> x <paramref name="frameH"/> frame to show in a
    /// terminal area of <paramref name="cols"/> x <paramref name="rows"/> cells, each
    /// <paramref name="cellRatio"/> times higher than wide. The section's exact position lies a whole number of cells
    /// of the shown picture from the grid of <see cref="Align"/>, or from the frame's corner before the first
    /// alignment, unless the frame's edge stops it, so it moves by whole cells. The returned coordinates and sizes are
    /// even, for the half-size chroma planes. The exact position lies the returned fraction (0 to 2 pixels) right of
    /// and below the returned coordinates.
    /// </summary>
    /// <param name="frameW">Width of the frame in pixels.</param>
    /// <param name="frameH">Height of the frame in pixels.</param>
    /// <param name="cols">Width of the terminal area in cells.</param>
    /// <param name="rows">Height of the terminal area in cells.</param>
    /// <param name="cellRatio">Height of a cell divided by its width.</param>
    /// <param name="seconds">Time since the previous section, used to tell when the crab has settled.</param>
    /// <param name="columnPx">Frame pixels per column. When 0, the scale puts 384 columns across the frame's width.</param>
    /// <returns>The section's even x, y, width and height in frame pixels, and how far its exact position lies
    /// right of and below the even one.</returns>
    public (int X, int Y, int W, int H, double FracX, double FracY) Crop(
        int frameW,
        int frameH,
        int cols,
        int rows,
        double cellRatio,
        double seconds,
        double columnPx = 0
    )
    {
        double perCol = columnPx > 0 ? columnPx : (double)frameW / FullWidthCols;
        var fit = FrameSpec.Fit(cols, rows, cellRatio, (double)frameW / frameH);
        if (fit.ImageCols >= frameW / perCol)
        {
            _snapX = _snapY = double.NaN;
            _vx = double.NaN;
            _locked = false;
            return (0, 0, frameW & ~1, frameH & ~1, 0, 0);
        }

        double w = Math.Min(cols * perCol, frameW);
        double h = Math.Min(rows * cellRatio * perCol, frameH);

        int iw = Math.Clamp((int)Math.Round(w / 2) * 2, 2, frameW & ~1);
        int ih = Math.Clamp((int)Math.Round(h / 2) * 2, 2, frameH & ~1);
        double px = _cx * frameW,
            py = _cy * frameH;
        double deadzone = DeadzoneCols * perCol;
        double settle = SettleCols * perCol;
        if (double.IsNaN(_vx))
        {
            _vx = px;
            _vy = py;
            _locked = false;
        }
        else if (!_locked)
        {
            if (Outside(px - _vx, py - _vy, deadzone))
            {
                _locked = true;
                _vx = px;
                _vy = py;
                _stillX = px;
                _stillY = py;
                _stillSeconds = 0;
            }
        }
        else
        {
            _vx = px;
            _vy = py;
            if (Outside(px - _stillX, py - _stillY, settle))
            {
                _stillX = px;
                _stillY = py;
                _stillSeconds = 0;
            }
            else if (seconds > 0)
            {
                _stillSeconds += seconds;
                if (_stillSeconds >= SettleSeconds)
                    _locked = false;
            }
        }

        var shown = FrameSpec.Fit(cols, rows, cellRatio, (double)iw / ih);
        double cellW = (double)iw / shown.ImageCols,
            cellH = (double)ih / shown.ImageRows;
        (_cellW, _cellH) = (cellW, cellH);
        var (gridX, gridY) = _grid ?? (0, 0);
        double x = Math.Clamp(Snap(_vx - iw / 2.0, gridX, cellW, ref _snapX), 0, frameW - iw);
        double y = Math.Clamp(Snap(_vy - ih / 2.0, gridY, cellH, ref _snapY), 0, frameH - ih);
        int ex = (int)Math.Floor(x / 2) * 2,
            ey = (int)Math.Floor(y / 2) * 2;
        return (ex, ey, iw, ih, x - ex, y - ey);
    }

    static bool Outside(double dx, double dy, double radius) => dx * dx + dy * dy > radius * radius;

    static double Snap(double target, double grid, double cell, ref double held)
    {
        double at = (target - grid) / cell;
        if (!double.IsNaN(held))
        {
            double prev = (held - grid) / cell;
            if (Math.Abs(prev - Math.Round(prev)) < 1e-6 && Math.Abs(at - prev) < CellHold)
                return held;
        }
        held = grid + Math.Round(at) * cell;
        return held;
    }
}
