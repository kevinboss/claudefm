namespace ClaudeFm;

/// <summary>
/// The cells the terminal shows, and which cells of a new frame to send. A cell whose character is unchanged and
/// whose colours moved by at most 24 (summed over red, green and blue) is skipped, so the noise of the video does not
/// resend most of the screen every frame. Each frame a twentieth of the screen is compared within 8 instead, so a
/// skipped change is sent within 20 frames. Cells in the crab's box of this frame or the last are sent on any change,
/// because the crab's shades, such as an outline over its body, lie closer together than 24. So is every cell of a
/// frame drawn as exact, such as the walls, whose fades move each cell by less than 24 a frame.
/// </summary>
sealed class ScreenCache
{
    const int ColourTolerance = 24,
        SettleTolerance = 8,
        SettleFrames = 20;

    bool _exact;
    int _cols,
        _rows,
        _settleFrom,
        _slice;
    int[] _char = [],
        _fg = [],
        _bg = [];
    (int X0, int Y0, int X1, int Y1)? _crab,
        _lastCrab;

    public int Cols => _cols;
    public int Rows => _rows;
    public int[] Chars => _char;
    public int[] Fg => _fg;
    public int[] Bg => _bg;

    /// <summary>Sets the screen size and forgets what it shows.</summary>
    public void Resize(int cols, int rows)
    {
        (_cols, _rows) = (cols, rows);
        _char = new int[cols * rows];
        _fg = new int[cols * rows];
        _bg = new int[cols * rows];
        Clear();
    }

    /// <summary>Forgets what the screen shows, so every cell of the next frame is sent.</summary>
    public void Clear()
    {
        Array.Fill(_fg, -1);
        Array.Fill(_bg, -1);
        Array.Fill(_char, 0);
        _crab = _lastCrab = null;
    }

    /// <summary>
    /// Starts a frame whose crab covers the cells in <paramref name="crab"/>, or none, and whose every cell is sent on
    /// any change when <paramref name="exact"/> is true.
    /// </summary>
    public void Begin((int X0, int Y0, int X1, int Y1)? crab, bool exact = false)
    {
        _exact = exact;
        int cells = _cols * _rows;
        _slice = Math.Max(cells / SettleFrames, 1);
        _settleFrom = (_settleFrom + _slice) % Math.Max(cells, 1);
        (_lastCrab, _crab) = (_crab, crab);
    }

    /// <summary>
    /// Returns whether the cell at <paramref name="row"/>, <paramref name="col"/> has to be sent to show
    /// <paramref name="ch"/> in <paramref name="fg"/> on <paramref name="bg"/>, and if so records it as shown.
    /// </summary>
    public bool Take(int row, int col, int ch, int fg, int bg)
    {
        int idx = row * _cols + col,
            cells = _cols * _rows;
        bool same;
        if (_exact || In(_crab, row, col) || In(_lastCrab, row, col))
            same = _char[idx] == ch && _bg[idx] == bg && (ch == ' ' || _fg[idx] == fg);
        else
        {
            int tolerance =
                (idx - _settleFrom + cells) % cells < _slice ? SettleTolerance : ColourTolerance;
            same =
                _char[idx] == ch
                && Near(_bg[idx], bg, tolerance)
                && (ch == ' ' || Near(_fg[idx], fg, tolerance));
        }
        if (same)
            return false;
        (_char[idx], _fg[idx], _bg[idx]) = (ch, fg, bg);
        return true;
    }

    static bool In((int X0, int Y0, int X1, int Y1)? box, int row, int col) =>
        box is var (x0, y0, x1, y1) && col >= x0 && col <= x1 && row >= y0 && row <= y1;

    static bool Near(int a, int b, int tolerance) =>
        a == b
        || a >= 0
            && b >= 0
            && Math.Abs((a >> 16 & 255) - (b >> 16 & 255))
                + Math.Abs((a >> 8 & 255) - (b >> 8 & 255))
                + Math.Abs((a & 255) - (b & 255))
                <= tolerance;
}
