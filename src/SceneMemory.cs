namespace ClaudeFm;

sealed class SceneMemory
{
    const double MaxAge = 2;
    const int Beyond = AsciiAnalyzer.SamplesX;

    byte[] _rgb = [];
    double[] _seen = [];
    bool[] _edge = [];
    double[] _rowOffset = [];
    int _w, _h;

    /// <summary>
    /// Writes the scene behind the crab into <paramref name="fill"/> for every hidden sample of
    /// <paramref name="rgb"/> (<paramref name="w"/> x <paramref name="h"/> samples), and stores the visible ones with
    /// <paramref name="time"/>. A stored value is fresh while it was seen at most two seconds of stream time earlier,
    /// however many frames were analysed in between. A hidden sample takes its fresh stored value, unless that sample
    /// lay next to a hidden one when it was stored; then, or without a fresh value, it takes the visible sample four
    /// samples further out than the nearest visible one within four cells in its row or two in its column, or that
    /// nearest one where the sample further out is hidden; without one, a fresh value stored next to a hidden sample,
    /// and only without that the background colour.
    /// </summary>
    /// <param name="rgb">The scaled picture.</param>
    /// <param name="hidden">Samples to fill.</param>
    /// <param name="fill">Receives the scene behind the hidden samples.</param>
    /// <param name="w">Width of the picture in samples.</param>
    /// <param name="h">Height of the picture in samples.</param>
    /// <param name="rowOffsets">Scroll offset of each picture row in frame pixels; picture row 0 is sample row <paramref name="oy"/>.</param>
    /// <param name="oy">Sample row where the picture starts.</param>
    /// <param name="cellPx">Width of a cell in frame pixels: the offsets wrap at this.</param>
    /// <param name="background">Colour for hidden samples that have neither a stored value nor a visible sample near them.</param>
    /// <param name="time">Stream time of the picture in seconds; each stored sample keeps the time it was seen.</param>
    /// <param name="stale">When given, set for every sample filled with <paramref name="background"/> and cleared for all others.</param>
    public void Fill(byte[] rgb, bool[] hidden, byte[] fill, int w, int h, double[] rowOffsets, int oy, double cellPx,
        int background, double time, bool[]? stale = null)
    {
        byte br = (byte)(background >> 16), bg = (byte)(background >> 8), bb = (byte)background;
        if (w != _w || h != _h)
        {
            (_w, _h) = (w, h);
            _rgb = new byte[w * h * 3];
            _seen = new double[w * h];
            _edge = new bool[w * h];
            _rowOffset = new double[h];
            Array.Fill(_seen, double.NegativeInfinity);
            for (int y = 0; y < h; y++) _rowOffset[y] = Offset(rowOffsets, y - oy);
        }

        if (stale != null) Array.Clear(stale);
        Par.For(h, y =>
        {
            int row = y * w;
            double offset = Offset(rowOffsets, y - oy), jump = offset - _rowOffset[y];
            _rowOffset[y] = offset;
            if (Math.Abs(jump) > cellPx / 2) Move(row, w, jump < 0 ? AsciiAnalyzer.SamplesX : -AsciiAnalyzer.SamplesX);

            int near = Math.Max(y - 1, 0) * w, nearEnd = (Math.Min(y + 1, h - 1) + 1) * w;
            if (!hidden.AsSpan(near, nearEnd - near).Contains(true))
            {
                Buffer.BlockCopy(rgb, row * 3, _rgb, row * 3, w * 3);
                Array.Fill(_seen, time, row, w);
                Array.Clear(_edge, row, w);
                return;
            }

            bool any = false;
            for (int x = 0; x < w; x++)
            {
                int i = row + x, p = i * 3;
                if (!hidden[i])
                {
                    _rgb[p] = rgb[p]; _rgb[p + 1] = rgb[p + 1]; _rgb[p + 2] = rgb[p + 2];
                    _seen[i] = time;
                    _edge[i] = NextToHidden(hidden, w, h, x, y);
                    continue;
                }
                any = true;
            }
            if (!any) return;

            for (int x = 0; x < w; x++)
            {
                int i = row + x;
                if (!hidden[i]) continue;
                int p = i * 3;
                bool fresh = time - _seen[i] is >= 0 and <= MaxAge;
                if (fresh && !_edge[i])
                {
                    fill[p] = _rgb[p]; fill[p + 1] = _rgb[p + 1]; fill[p + 2] = _rgb[p + 2];
                }
                else if (Nearest(hidden, w, h, x, y) is >= 0 and var q)
                {
                    fill[p] = rgb[q * 3]; fill[p + 1] = rgb[q * 3 + 1]; fill[p + 2] = rgb[q * 3 + 2];
                }
                else if (fresh)
                {
                    fill[p] = _rgb[p]; fill[p + 1] = _rgb[p + 1]; fill[p + 2] = _rgb[p + 2];
                }
                else
                {
                    fill[p] = br; fill[p + 1] = bg; fill[p + 2] = bb;
                    if (stale != null) stale[i] = true;
                }
            }
        });
    }

    /// <summary>Forgets every stored sample, so hidden samples take the nearest visible one or the background until seen again.</summary>
    public void Clear() => Array.Fill(_seen, double.NegativeInfinity);

    /// <summary>
    /// Moves the stored samples of the picture part of <paramref name="spec"/> by whole cells, for a picture that slid
    /// by <paramref name="dx"/> cells left and <paramref name="dy"/> cells up, so every stored sample stays with the
    /// part of the scene it showed. Samples that come into view have no stored value, and the edge strips keep theirs.
    /// </summary>
    public void Shift(FrameSpec spec, int dx, int dy)
    {
        if (spec.Cols * AsciiAnalyzer.SamplesX != _w || spec.Rows * AsciiAnalyzer.SamplesY != _h) return;
        int sx = dx * AsciiAnalyzer.SamplesX, sy = dy * AsciiAnalyzer.SamplesY;
        var rect = (X: spec.OffsetX * AsciiAnalyzer.SamplesX, Y: spec.OffsetY * AsciiAnalyzer.SamplesY,
            W: spec.ImageCols * AsciiAnalyzer.SamplesX, H: spec.ImageRows * AsciiAnalyzer.SamplesY);
        CellGrid.Shift(_rgb, _w, 3, rect, sx, sy, (byte)0);
        CellGrid.Shift(_seen, _w, 1, rect, sx, sy, double.NegativeInfinity);
        CellGrid.Shift(_edge, _w, 1, rect, sx, sy, false);
        CellGrid.Shift(_rowOffset, 1, 1, (0, rect.Y, 1, rect.H), 0, sy, double.NaN);
    }

    static int Nearest(bool[] hidden, int w, int h, int x, int y)
    {
        for (int d = 1; d <= 4 * AsciiAnalyzer.SamplesX; d++)
        {
            if (x - d >= 0 && !hidden[y * w + x - d]) return Further(hidden, y * w + x - d, y * w + Math.Max(x - d - Beyond, 0));
            if (x + d < w && !hidden[y * w + x + d]) return Further(hidden, y * w + x + d, y * w + Math.Min(x + d + Beyond, w - 1));
            if (y - d >= 0 && !hidden[(y - d) * w + x]) return Further(hidden, (y - d) * w + x, Math.Max(y - d - Beyond, 0) * w + x);
            if (y + d < h && !hidden[(y + d) * w + x]) return Further(hidden, (y + d) * w + x, Math.Min(y + d + Beyond, h - 1) * w + x);
        }
        return -1;
    }

    static int Further(bool[] hidden, int nearest, int further) => hidden[further] ? nearest : further;

    static bool NextToHidden(bool[] hidden, int w, int h, int x, int y) =>
        x > 0 && hidden[y * w + x - 1] || x + 1 < w && hidden[y * w + x + 1]
        || y > 0 && hidden[(y - 1) * w + x] || y + 1 < h && hidden[(y + 1) * w + x];

    static double Offset(double[] rowOffsets, int py) => py >= 0 && py < rowOffsets.Length ? rowOffsets[py] : 0;

    void Move(int row, int w, int by)
    {
        if (by > 0)
        {
            Array.Copy(_rgb, row * 3, _rgb, (row + by) * 3, (w - by) * 3);
            Array.Copy(_seen, row, _seen, row + by, w - by);
            Array.Copy(_edge, row, _edge, row + by, w - by);
            Array.Fill(_seen, double.NegativeInfinity, row, by);
        }
        else
        {
            Array.Copy(_rgb, (row - by) * 3, _rgb, row * 3, (w + by) * 3);
            Array.Copy(_seen, row - by, _seen, row, w + by);
            Array.Copy(_edge, row - by, _edge, row, w + by);
            Array.Fill(_seen, double.NegativeInfinity, row + w + by, -by);
        }
    }
}
