namespace ClaudeFm;

/// <summary>
/// Keeps the scene characters of filled cells from one frame to the next and moves them with the scrolling scenery.
/// A character is kept for at most half a second and then read fresh, so one read from compression smear next to
/// the crab does not stay for as long as the cell is filled. The limit is in seconds, not frames, because the
/// analysis rate changes with --fps and with how fast the machine is.
/// </summary>
sealed class FillHold
{
    const double MaxSeconds = 0.5;

    CellFrame? _prev;
    bool[] _held = [];
    double[] _read = [];

    /// <summary>Forgets the last frame, after a cut or when the view jumps.</summary>
    public void Reset() => _prev = null;

    /// <summary>
    /// Replaces every cell of <paramref name="cells"/> that holds a hidden sample with the previous frame's cell it
    /// scrolled from, when that cell held a hidden sample too and its character was read less than half a second
    /// before <paramref name="time"/>, the frame's time in seconds. <paramref name="shifts"/> gives how many cells
    /// the scenery moved right in each cell row this frame.
    /// </summary>
    public void Apply(CellFrame cells, bool[]? hidden, int fw, int[] shifts, double time)
    {
        int cols = cells.Cols,
            rows = cells.Rows,
            n = cols * rows;
        var inFill = new bool[n];
        var read = new double[n];
        Array.Fill(read, time);
        if (hidden != null)
            for (int r = 0; r < rows; r++)
            for (int c = 0; c < cols; c++)
            {
                bool any = false;
                for (int sy = 0; sy < AsciiAnalyzer.SamplesY && !any; sy++)
                for (int sx = 0; sx < AsciiAnalyzer.SamplesX && !any; sx++)
                    any = hidden[
                        (r * AsciiAnalyzer.SamplesY + sy) * fw + c * AsciiAnalyzer.SamplesX + sx
                    ];
                inFill[r * cols + c] = any;
            }
        if (_prev != null && _prev.Cols == cols && _prev.Rows == rows)
            for (int r = 0; r < rows; r++)
            {
                int s = r < shifts.Length ? shifts[r] : 0;
                for (int c = 0; c < cols; c++)
                {
                    int k = r * cols + c,
                        from = c - s;
                    if (!inFill[k] || from < 0 || from >= cols || !_held[r * cols + from])
                        continue;
                    int j = r * cols + from;
                    if (!(time - _read[j] < MaxSeconds))
                        continue;
                    cells.Chars[k] = _prev.Chars[j];
                    cells.Fg[k] = _prev.Fg[j];
                    cells.Bg[k] = _prev.Bg[j];
                    read[k] = _read[j];
                }
            }
        _prev ??= new CellFrame(cols, rows);
        if (_prev.Cols != cols || _prev.Rows != rows)
            _prev = new CellFrame(cols, rows);
        cells.Chars.CopyTo(_prev.Chars, 0);
        cells.Fg.CopyTo(_prev.Fg, 0);
        cells.Bg.CopyTo(_prev.Bg, 0);
        _held = inFill;
        _read = read;
    }
}
