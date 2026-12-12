namespace ClaudeFm;

/// <summary>
/// Keeps the scene characters of filled cells from one frame to the next and moves them with the scrolling scenery.
/// Each character stays until it leaves the filled area.
/// </summary>
sealed class FillHold
{
    CellFrame? _prev;
    bool[] _held = [];

    /// <summary>Forgets the last frame, after a cut or when the view jumps.</summary>
    public void Reset() => _prev = null;

    /// <summary>
    /// Replaces every cell of <paramref name="cells"/> that holds a hidden sample with the previous frame's cell it
    /// scrolled from, when that cell held a hidden sample too. <paramref name="shifts"/> gives how many cells the scenery
    /// moved right in each cell row this frame.
    /// </summary>
    public void Apply(CellFrame cells, bool[]? hidden, int fw, int[] shifts)
    {
        int cols = cells.Cols, rows = cells.Rows, n = cols * rows;
        var inFill = new bool[n];
        if (hidden != null)
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < cols; c++)
                {
                    bool any = false;
                    for (int sy = 0; sy < AsciiAnalyzer.SamplesY && !any; sy++)
                        for (int sx = 0; sx < AsciiAnalyzer.SamplesX && !any; sx++)
                            any = hidden[(r * AsciiAnalyzer.SamplesY + sy) * fw + c * AsciiAnalyzer.SamplesX + sx];
                    inFill[r * cols + c] = any;
                }
        if (_prev != null && _prev.Cols == cols && _prev.Rows == rows)
            for (int r = 0; r < rows; r++)
            {
                int s = r < shifts.Length ? shifts[r] : 0;
                for (int c = 0; c < cols; c++)
                {
                    int k = r * cols + c, from = c - s;
                    if (!inFill[k] || from < 0 || from >= cols || !_held[r * cols + from]) continue;
                    int j = r * cols + from;
                    cells.Chars[k] = _prev.Chars[j]; cells.Fg[k] = _prev.Fg[j]; cells.Bg[k] = _prev.Bg[j];
                }
            }
        _prev ??= new CellFrame(cols, rows);
        if (_prev.Cols != cols || _prev.Rows != rows) _prev = new CellFrame(cols, rows);
        cells.Chars.CopyTo(_prev.Chars, 0); cells.Fg.CopyTo(_prev.Fg, 0); cells.Bg.CopyTo(_prev.Bg, 0);
        _held = inFill;
    }
}
