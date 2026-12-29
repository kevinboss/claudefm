using System.Numerics;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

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
    const int CellShift = 3;
    const int CellSize = 1 << CellShift;
    const int GridWidth = SearchWidth / CellSize;
    const int GridHeight = (SearchHeight + CellSize - 1) / CellSize;
    const int Chunks = SearchWidth / 16;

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
    readonly ushort[] _mask = new ushort[SearchHeight * Chunks];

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
        Array.Clear(_mask);
        Span<int> cells = stackalloc int[GridWidth * GridHeight];
        cells.Clear();
        int count = Pixels.Accelerated ? CountVector(rgb, cells) : CountScalar(rgb, cells);
        if (count < MinPixels)
        {
            Box = null;
            return;
        }

        Span<int> labels = stackalloc int[GridWidth * GridHeight];
        labels.Clear();
        var (bestLabel, bestCount) = LargestGroup(cells, labels);
        if (bestCount < MinPixels)
        {
            Box = null;
            return;
        }

        Span<int> xs = stackalloc int[SearchWidth],
            ys = stackalloc int[SearchHeight];
        xs.Clear();
        ys.Clear();
        for (int gy = 0; gy < GridHeight; gy++)
        {
            int py0 = gy << CellShift,
                py1 = Math.Min(py0 + CellSize, SearchHeight);
            for (int gx = 0; gx < GridWidth; gx++)
            {
                if (labels[gy * GridWidth + gx] != bestLabel)
                    continue;
                int chunk = gx >> 1,
                    shift = (gx & 1) << 3,
                    px0 = gx << CellShift;
                for (int y = py0; y < py1; y++)
                {
                    uint bits = (uint)(_mask[y * Chunks + chunk] >> shift) & 0xFF;
                    if (bits == 0)
                        continue;
                    ys[y] += BitOperations.PopCount(bits);
                    for (; bits != 0; bits &= bits - 1)
                        xs[px0 + BitOperations.TrailingZeroCount(bits)]++;
                }
            }
        }

        var (cx, x0, x1) = Span(xs, bestCount);
        var (cy, y0, y1) = Span(ys, bestCount);

        _cx = cx;
        _cy = cy;
        Box = (x0, y0, x1, y1);
    }

    static bool IsCrab(int r, int g, int b)
    {
        // Matches the crab's terracotta coral (#D97757: (g - b) / (r - b) ≈ 0.25) while
        // excluding red, yellow, green, blue and pink props.
        int drb = r - b;
        if (drb < MinSaturation)
            return false;
        int dgb = g - b;
        return dgb >= (drb >> 3) && dgb <= (drb >> 2) + (drb >> 3);
    }

    int CountScalar(byte[] rgb, Span<int> cells)
    {
        int count = 0;
        for (int y = 0; y < SearchHeight; y++)
        {
            int maskRow = y * Chunks,
                cellRow = (y >> CellShift) * GridWidth;
            for (int x = 0; x < SearchWidth; x++)
            {
                if (x > SearchWidth * 0.68 && y < SearchHeight * 0.13)
                    continue;
                int p = (y * SearchWidth + x) * 3;
                if (!IsCrab(rgb[p], rgb[p + 1], rgb[p + 2]))
                    continue;
                _mask[maskRow + (x >> 4)] |= (ushort)(1u << (x & 15));
                cells[cellRow + (x >> CellShift)]++;
                count++;
            }
        }
        return count;
    }

    unsafe int CountVector(byte[] rgb, Span<int> cells)
    {
        int count = 0,
            cornerStart = 0;
        while (cornerStart < SearchWidth && !(cornerStart > SearchWidth * 0.68))
            cornerStart++;
        var minSat = Vector128.Create((byte)MinSaturation);
        var mask1F = Vector128.Create((byte)0x1F);
        var mask3F = Vector128.Create((byte)0x3F);
        fixed (byte* src = rgb)
            for (int y = 0; y < SearchHeight; y++)
            {
                int end = y < SearchHeight * 0.13 ? cornerStart : SearchWidth;
                int maskRow = y * Chunks,
                    cellRow = (y >> CellShift) * GridWidth;
                for (int x0 = 0; x0 < end; x0 += 16)
                {
                    Pixels.Split(src + (y * SearchWidth + x0) * 3, out var r, out var g, out var b);
                    var drb = Sse2.SubtractSaturate(r, b);
                    var dgb = Sse2.SubtractSaturate(g, b);
                    var eighth = Sse2.ShiftRightLogical(drb.AsUInt16(), 3).AsByte() & mask1F;
                    var quarter = Sse2.ShiftRightLogical(drb.AsUInt16(), 2).AsByte() & mask3F;
                    var match =
                        ~Vector128.LessThan(drb, minSat)
                        & ~Vector128.LessThan(dgb, eighth)
                        & ~Vector128.GreaterThan(dgb, quarter + eighth);
                    uint bits = match.ExtractMostSignificantBits() & 0xFFFF;
                    if (end - x0 < 16)
                        bits &= (1u << end - x0) - 1;
                    int chunk = x0 >> 4;
                    _mask[maskRow + chunk] = (ushort)bits;
                    if (bits != 0)
                    {
                        int lo = BitOperations.PopCount(bits & 0xFF);
                        int hi = BitOperations.PopCount(bits >> 8);
                        cells[cellRow + chunk * 2] += lo;
                        cells[cellRow + chunk * 2 + 1] += hi;
                        count += lo + hi;
                    }
                }
            }
        return count;
    }

    static (int Label, int Count) LargestGroup(ReadOnlySpan<int> cells, Span<int> labels)
    {
        Span<int> stack = stackalloc int[GridWidth * GridHeight];
        int nextLabel = 0,
            bestLabel = 0,
            bestCount = 0;
        for (int start = 0; start < cells.Length; start++)
        {
            if (cells[start] == 0 || labels[start] != 0)
                continue;
            int label = ++nextLabel,
                top = 0,
                group = 0;
            labels[start] = label;
            stack[top++] = start;
            while (top > 0)
            {
                int at = stack[--top];
                group += cells[at];
                int gx = at % GridWidth,
                    gy = at / GridWidth;
                int y0 = Math.Max(gy - 1, 0),
                    y1 = Math.Min(gy + 1, GridHeight - 1),
                    x0 = Math.Max(gx - 1, 0),
                    x1 = Math.Min(gx + 1, GridWidth - 1);
                for (int ny = y0; ny <= y1; ny++)
                for (int nx = x0; nx <= x1; nx++)
                {
                    int n = ny * GridWidth + nx;
                    if (cells[n] > 0 && labels[n] == 0)
                    {
                        labels[n] = label;
                        stack[top++] = n;
                    }
                }
            }
            if (group > bestCount)
            {
                bestCount = group;
                bestLabel = label;
            }
        }
        return (bestLabel, bestCount);
    }

    static (double Mid, double Lo, double Hi) Span(ReadOnlySpan<int> histogram, int count)
    {
        long sum = 0;
        for (int i = 0; i < histogram.Length; i++)
            sum += (long)i * histogram[i];
        double mid = ((double)sum / count + 0.5) / histogram.Length;
        int el = count / 200,
            eh = count - 1 - count / 200;
        return (
            mid,
            (double)Rank(histogram, el) / histogram.Length,
            (Rank(histogram, eh) + 1.0) / histogram.Length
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
