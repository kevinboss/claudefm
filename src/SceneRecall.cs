namespace ClaudeFm;

/// <summary>
/// Remembers the scenery last seen around the crab and puts it back behind the crab. Every frame, each cell row lines
/// up with the previous frame by comparing the samples visible in both. The remembered scenery moves along by that
/// shift, and the visible samples replace the corresponding remembered ones.
/// </summary>
sealed class SceneRecall
{
    const int Near = 2 * AsciiAnalyzer.SamplesX;
    const int Context = 24 * AsciiAnalyzer.SamplesX;
    const int MinOverlap = 24;
    const double MaxErr = 13;
    const int EdgeX = AsciiAnalyzer.SamplesX;
    const int EdgeY = 2;

    byte[] _prev = [],
        _mem = [];
    bool[] _prevHidden = [],
        _valid = [],
        _edge = [],
        _near = [];
    int _w,
        _h;
    bool _has;

    /// <summary>Forgets the remembered scenery, after a cut or when the view jumps.</summary>
    public void Reset()
    {
        _has = false;
        Array.Clear(_valid);
    }

    /// <summary>
    /// Moves the previous frame and remembered scenery of the picture part of <paramref name="spec"/> by
    /// <paramref name="dx"/> cells left and <paramref name="dy"/> cells up. Samples that come into view or lie in
    /// the edge strips start unremembered and are skipped when lining up the next frame.
    /// </summary>
    public void Shift(FrameSpec spec, int dx, int dy)
    {
        if (dx == 0 && dy == 0)
            return;
        int w = spec.Cols * AsciiAnalyzer.SamplesX,
            h = spec.Rows * AsciiAnalyzer.SamplesY;
        if (!_has || _w != w || _h != h)
            return;
        (int X, int Y, int W, int H) rect = (
            spec.OffsetX * AsciiAnalyzer.SamplesX,
            spec.OffsetY * AsciiAnalyzer.SamplesY,
            spec.ImageCols * AsciiAnalyzer.SamplesX,
            spec.ImageRows * AsciiAnalyzer.SamplesY
        );
        int sdx = dx * AsciiAnalyzer.SamplesX,
            sdy = dy * AsciiAnalyzer.SamplesY;
        CellGrid.Shift(_prev, _w, 3, rect, sdx, sdy, (byte)0);
        CellGrid.Shift(_mem, _w, 3, rect, sdx, sdy, (byte)0);
        CellGrid.Shift(_prevHidden, _w, 1, rect, sdx, sdy, true);
        CellGrid.Shift(_valid, _w, 1, rect, sdx, sdy, false);
        if (rect.X > 0 || rect.Y > 0 || rect.W < _w || rect.H < _h)
            for (int y = 0; y < _h; y++)
            {
                int row = y * _w;
                if (y < rect.Y || y >= rect.Y + rect.H)
                {
                    Array.Fill(_prevHidden, true, row, _w);
                    Array.Fill(_valid, false, row, _w);
                }
                else
                {
                    Array.Fill(_prevHidden, true, row, rect.X);
                    Array.Fill(_valid, false, row, rect.X);
                    int right = rect.X + rect.W;
                    Array.Fill(_prevHidden, true, row + right, _w - right);
                    Array.Fill(_valid, false, row + right, _w - right);
                }
            }
    }

    /// <summary>
    /// Updates the memory with <paramref name="rgb"/> (<paramref name="w"/> x <paramref name="h"/> samples) and writes
    /// the remembered scenery into <paramref name="fill"/> for every hidden sample that has a remembered value. Hidden
    /// samples without a remembered value keep what <paramref name="fill"/> already holds. If <paramref name="stale"/>
    /// is given, Apply clears it for every sample it fills. Visible samples right next to hidden ones are not
    /// remembered.
    /// </summary>
    public void Apply(byte[] rgb, bool[]? hidden, byte[]? fill, int w, int h, bool[]? stale)
    {
        if (w != _w || h != _h)
        {
            (_w, _h) = (w, h);
            _prev = new byte[w * h * 3];
            _mem = new byte[w * h * 3];
            _prevHidden = new bool[w * h];
            _valid = new bool[w * h];
            _edge = new bool[w * h];
            _near = new bool[w * h];
            _has = false;
        }
        int x0 = 0,
            x1 = w;
        Array.Clear(_edge);
        if (hidden != null)
            (x0, x1) = MarkEdge(hidden, w, h);
        Par.For(h / AsciiAnalyzer.SamplesY, r =>
        {
            int y0 = r * AsciiAnalyzer.SamplesY;
            int band = y0 * w,
                size = AsciiAnalyzer.SamplesY * w;
            if (hidden == null || Array.IndexOf(_edge, true, band, size) < 0)
            {
                Buffer.BlockCopy(rgb, band * 3, _mem, band * 3, size * 3);
                Array.Fill(_valid, true, band, size);
                return;
            }
            int shift = 0;
            bool aligned = _has && Align(rgb, hidden, y0, x0, x1, out shift);
            for (int y = y0; y < y0 + AsciiAnalyzer.SamplesY; y++)
            {
                int row = y * w;
                if (!aligned)
                    Array.Clear(_valid, row, w);
                else if (shift != 0)
                    Move(row, shift);
                for (int x = 0; x < w; x++)
                {
                    int i = row + x,
                        p = i * 3;
                    if (!hidden[i])
                    {
                        // Compression smears the crab's colours into the samples right next to it.
                        if (_edge[i])
                            continue;
                        _mem[p] = rgb[p];
                        _mem[p + 1] = rgb[p + 1];
                        _mem[p + 2] = rgb[p + 2];
                        _valid[i] = true;
                    }
                    else if (_valid[i] && fill != null)
                    {
                        fill[p] = _mem[p];
                        fill[p + 1] = _mem[p + 1];
                        fill[p + 2] = _mem[p + 2];
                        if (stale != null)
                            stale[i] = false;
                    }
                }
            }
        });
        Buffer.BlockCopy(rgb, 0, _prev, 0, w * h * 3);
        if (hidden != null)
            Array.Copy(hidden, _prevHidden, w * h);
        else
            Array.Clear(_prevHidden);
        _has = true;
    }

    (int X0, int X1) MarkEdge(bool[] hidden, int w, int h)
    {
        int lo = w,
            hi = -1,
            top = h,
            bottom = -1;
        for (int y = 0; y < h; y++)
        {
            int row = y * w;
            if (Array.IndexOf(hidden, true, row, w) < 0)
                continue;
            top = Math.Min(top, y);
            bottom = y;
            int count = 0;
            for (int x = 0; x < Math.Min(EdgeX, w); x++)
                if (hidden[row + x])
                    count++;
            for (int x = 0; x < w; x++)
            {
                if (x + EdgeX < w && hidden[row + x + EdgeX])
                    count++;
                if (x - EdgeX - 1 >= 0 && hidden[row + x - EdgeX - 1])
                    count--;
                _near[row + x] = count > 0;
                if (hidden[row + x])
                {
                    if (x < lo)
                        lo = x;
                    if (x > hi)
                        hi = x;
                }
            }
        }
        if (bottom < 0)
            return (0, w);
        for (int y = Math.Max(top - EdgeY, 0); y <= Math.Min(bottom + EdgeY, h - 1); y++)
        for (int from = Math.Max(y - EdgeY, top); from <= Math.Min(y + EdgeY, bottom); from++)
            if (Array.IndexOf(hidden, true, from * w, w) >= 0)
                for (int x = 0; x < w; x++)
                    _edge[y * w + x] |= _near[from * w + x];
        return (Math.Max(lo - Context, 0), Math.Min(hi + 1 + Context, w));
    }

    bool Align(byte[] rgb, bool[] hidden, int y0, int x0, int x1, out int shift)
    {
        shift = 0;
        double best = double.MaxValue;
        for (int s = -Near; s <= Near; s++)
        {
            int a = Math.Max(x0, -s),
                b = Math.Min(x1, _w - s);
            long sum = 0;
            int count = 0;
            for (int y = y0; y < y0 + AsciiAnalyzer.SamplesY; y += 2)
            {
                int row = y * _w;
                for (int x = a; x < b; x += 2)
                {
                    int i = row + x,
                        j = i + s;
                    if (hidden[i] || _prevHidden[j])
                        continue;
                    int p = i * 3,
                        q = j * 3;
                    sum +=
                        Math.Abs(rgb[p] - _prev[q])
                        + Math.Abs(rgb[p + 1] - _prev[q + 1])
                        + Math.Abs(rgb[p + 2] - _prev[q + 2]);
                    count++;
                }
            }
            if (count < MinOverlap)
                continue;
            double err = sum / (count * 3.0);
            if (err < best)
                (best, shift) = (err, s);
        }
        return best <= MaxErr;
    }

    void Move(int row, int shift)
    {
        if (shift > 0)
            for (int x = 0; x < _w; x++)
                Take(row, x, x + shift);
        else
            for (int x = _w - 1; x >= 0; x--)
                Take(row, x, x + shift);
    }

    void Take(int row, int x, int from)
    {
        int i = row + x;
        if (from < 0 || from >= _w)
        {
            _valid[i] = false;
            return;
        }
        int j = row + from,
            p = i * 3,
            q = j * 3;
        _mem[p] = _mem[q];
        _mem[p + 1] = _mem[q + 1];
        _mem[p + 2] = _mem[q + 2];
        _valid[i] = _valid[j];
    }
}
