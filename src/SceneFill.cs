namespace ClaudeFm;

/// <summary>
/// Fills the scene behind the crab in each sample row by repeating the pattern on the side the scenery scrolls in from.
/// Also tracks how far each row's scenery jumped this frame.
/// </summary>
sealed class SceneFill
{
    const int Beyond = AsciiAnalyzer.SamplesX;
    const int Segment = 12 * AsciiAnalyzer.SamplesX;
    const int MinSegment = AsciiAnalyzer.SamplesX;
    const double Smoothing = 0.1;
    const double Moving = 0.02;
    const double Repeating = 25;
    const double Closer = 3;

    double[] _rowOffset = [];
    double[] _speed = [];
    int _h;

    /// <summary>
    /// How many cells the scenery of each cell row moved right in the last <see cref="Fill"/>: 1, -1 or 0.
    /// </summary>
    public int[] Shifts { get; private set; } = [];

    /// <summary>Forgets each row's speed, after a cut or when the view jumps.</summary>
    public void Reset()
    {
        Array.Clear(_speed);
        Array.Clear(Shifts);
        Array.Fill(_rowOffset, double.NaN);
    }

    /// <summary>
    /// Moves each row's remembered scroll offset and speed in the picture part of <paramref name="spec"/> by
    /// <paramref name="dy"/> cells up. Rows that come into view start fresh.
    /// </summary>
    public void Shift(FrameSpec spec, int dy)
    {
        if (dy == 0)
            return;
        int h = spec.Rows * AsciiAnalyzer.SamplesY;
        if (_h != h)
            return;
        var rect = (
            0,
            spec.OffsetY * AsciiAnalyzer.SamplesY,
            1,
            spec.ImageRows * AsciiAnalyzer.SamplesY
        );
        int sdy = dy * AsciiAnalyzer.SamplesY;
        CellGrid.Shift(_rowOffset, 1, 1, rect, 0, sdy, double.NaN);
        CellGrid.Shift(_speed, 1, 1, rect, 0, sdy, 0.0);
    }

    /// <summary>
    /// Writes the scene behind the crab into <paramref name="fill"/> for every hidden sample of <paramref name="rgb"/>
    /// (<paramref name="w"/> x <paramref name="h"/> samples). Each run of hidden samples in a row takes the visible
    /// strip on the side the row's scenery comes from. The method finds the strip's repeat period and repeats it across
    /// the hidden run, lined up with the picture's columns so the fill stays put while the crab moves. A row that stands still takes the side with more room. Without a strip of
    /// at least four visible samples on either side the run takes the background colour.
    /// </summary>
    /// <param name="rgb">The scaled picture.</param>
    /// <param name="hidden">Samples to fill.</param>
    /// <param name="fill">Receives the scene behind the hidden samples.</param>
    /// <param name="w">Width of the picture in samples.</param>
    /// <param name="h">Height of the picture in samples.</param>
    /// <param name="rowOffsets">Scroll offset of each picture row in frame pixels; picture row 0 is sample row <paramref name="oy"/>.</param>
    /// <param name="oy">Sample row where the picture starts.</param>
    /// <param name="cellPx">Width of a cell in frame pixels: the offsets wrap at this.</param>
    /// <param name="background">Colour for runs with no visible strip beside them.</param>
    /// <param name="stale">When given, set for every sample filled with <paramref name="background"/> and cleared for all others.</param>
    public void Fill(
        byte[] rgb,
        bool[] hidden,
        byte[] fill,
        int w,
        int h,
        double[] rowOffsets,
        int oy,
        double cellPx,
        int background,
        bool[]? stale = null
    )
    {
        byte br = (byte)(background >> 16),
            bg = (byte)(background >> 8),
            bb = (byte)background;
        if (h != _h)
        {
            _h = h;
            _rowOffset = new double[h];
            _speed = new double[h];
            Shifts = new int[h / AsciiAnalyzer.SamplesY];
            Array.Fill(_rowOffset, double.NaN);
        }
        if (stale != null)
            Array.Clear(stale);
        Par.For(h, y =>
        {
            double offset = Offset(rowOffsets, y - oy);
            double step = double.IsNaN(_rowOffset[y]) ? 0 : offset - _rowOffset[y];
            _rowOffset[y] = offset;
            bool jumped = Math.Abs(step) > cellPx / 2;
            if (jumped)
                step -= Math.Sign(step) * cellPx;
            _speed[y] += Smoothing * (step - _speed[y]);
            if (y % AsciiAnalyzer.SamplesY == 0 && y / AsciiAnalyzer.SamplesY < Shifts.Length)
                Shifts[y / AsciiAnalyzer.SamplesY] =
                    !jumped ? 0
                    : offset < cellPx / 2 ? 1
                    : -1;
            FillRow(rgb, hidden, fill, y * w, w, _speed[y], br, bg, bb, stale);
        });
    }

    static void FillRow(
        byte[] rgb,
        bool[] hidden,
        byte[] fill,
        int row,
        int w,
        double speed,
        byte br,
        byte bg,
        byte bb,
        bool[]? stale
    )
    {
        int x = 0;
        while (x < w)
        {
            if (!hidden[row + x])
            {
                x++;
                continue;
            }
            int a = x;
            while (x < w && hidden[row + x])
                x++;
            int side =
                speed > Moving ? -1
                : speed < -Moving ? 1
                : w - x >= a ? 1
                : -1;
            if (
                Repeat(rgb, hidden, fill, row, w, a, x, side)
                || Repeat(rgb, hidden, fill, row, w, a, x, -side)
            )
                continue;
            for (int i = a; i < x; i++)
            {
                int p = (row + i) * 3;
                fill[p] = br;
                fill[p + 1] = bg;
                fill[p + 2] = bb;
                if (stale != null)
                    stale[row + i] = true;
            }
        }
    }

    static bool Repeat(
        byte[] rgb,
        bool[] hidden,
        byte[] fill,
        int row,
        int w,
        int a,
        int b,
        int side
    )
    {
        var (start, len) =
            side > 0 ? Strip(hidden, row, w, b, 1) : Strip(hidden, row, w, a - 1, -1);
        if (len < MinSegment)
            return false;
        int period = Period(rgb, row, start, len),
            end = start + len;
        for (int i = a; i < b; i++)
        {
            int s = side > 0 ? start + Mod(i - start, period) : end - 1 - Mod(end - 1 - i, period);
            int p = (row + i) * 3,
                q = (row + s) * 3;
            fill[p] = rgb[q];
            fill[p + 1] = rgb[q + 1];
            fill[p + 2] = rgb[q + 2];
        }
        return true;
    }

    /// <summary>
    /// Finds the first run of at least four visible samples starting from column <paramref name="from"/> in direction
    /// <paramref name="dir"/>, skipping up to four samples at its near end when the run is longer than four, so the
    /// crab's smeared edge is left out. Returns the strip's first column and length, at most 12 cells.
    /// </summary>
    static (int Start, int Len) Strip(bool[] hidden, int row, int w, int from, int dir)
    {
        for (int x = from; x >= 0 && x < w; )
        {
            while (x >= 0 && x < w && hidden[row + x])
                x += dir;
            int run = 0;
            while (x + run * dir >= 0 && x + run * dir < w && !hidden[row + x + run * dir])
                run++;
            if (run >= MinSegment)
            {
                int skip = Math.Min(Beyond, run - MinSegment);
                int near = x + skip * dir,
                    len = Math.Min(run - skip, Segment);
                return dir > 0 ? (near, len) : (near - len + 1, len);
            }
            x += run * dir;
        }
        return (0, 0);
    }

    /// <summary>
    /// Returns the shift with the lowest repeat error (preferring shorter shifts when errors are close), or the strip's
    /// full length when none comes close.
    /// </summary>
    static int Period(byte[] rgb, int row, int start, int len)
    {
        int best = len;
        double bestErr = double.MaxValue;
        for (int period = 2; period <= len / 2; period++)
        {
            double err = 0;
            int n = len - period;
            for (int j = 0; j < n; j++)
            {
                int p = (row + start + j) * 3,
                    q = p + period * 3;
                err +=
                    Math.Abs(rgb[p] - rgb[q])
                    + Math.Abs(rgb[p + 1] - rgb[q + 1])
                    + Math.Abs(rgb[p + 2] - rgb[q + 2]);
            }
            err /= n * 3;
            if (err < bestErr - Closer)
            {
                bestErr = err;
                best = period;
            }
        }
        return bestErr <= Repeating ? best : len;
    }

    static int Mod(int v, int m) => (v % m + m) % m;

    static double Offset(double[] rowOffsets, int py) =>
        py >= 0 && py < rowOffsets.Length ? rowOffsets[py] : 0;
}
