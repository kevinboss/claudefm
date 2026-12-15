using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ClaudeFm;

public sealed record FrameSpec(
    int Cols,
    int Rows,
    int ImageCols,
    int ImageRows,
    int OffsetX,
    int OffsetY
)
{
    /// <summary>
    /// Layout for a picture of the given aspect ratio in <paramref name="cols"/> x <paramref name="rows"/>
    /// cells: as large as it fits undistorted, centred, the rest left to <see cref="EdgeFill"/>.
    /// </summary>
    public static FrameSpec Fit(int cols, int rows, double cellRatio, double aspect)
    {
        int w = cols,
            h = (int)Math.Round(cols / aspect / cellRatio);
        if (h > rows)
        {
            h = rows;
            w = (int)Math.Round(rows * aspect * cellRatio);
        }
        w = Math.Clamp(w, 1, cols);
        h = Math.Clamp(h, 1, rows);
        return new FrameSpec(cols, rows, w, h, (cols - w) / 2, (rows - h) / 2);
    }
}

public sealed record ViewRequest(int Cols, int Rows, double CellRatio);

public sealed class TerminalRenderer : IDisposable
{
    readonly Stream _out = Console.OpenStandardOutput();
    readonly MemoryStream _buf = new(1 << 20);
    readonly byte[] _utf8 = new byte[8];

    int _cols,
        _rows;
    readonly ScreenCache _screen = new();
    int _curFg = -1,
        _curBg = -1;
    bool _fullRedraw = true;
    VideoFrame? _last;

    public int Columns => _cols;

    const int BarRow = 1;
    const int BarBg = 0x202020,
        BarText = 0xD8D8D8,
        BarKey = 0xFF9A3C;
    (string Text, bool Key)[][] _bar = [];
    string _barKey = "";
    int _barCol,
        _barWidth,
        _barRows;
    bool _barDirty;

    public TerminalRenderer()
    {
        _buf.Write(BeginUpdate);
        if (OperatingSystem.IsWindows())
            WindowsConsole.EnableVirtualTerminal();
        Console.OutputEncoding = Encoding.UTF8;
        Emit("\x1b[?1049h\x1b[?25l\x1b[?1004h\x1b[2J");
        Flush();
        Background = ReadBackground();
        UpdateSize();
    }

    /// <summary>The terminal's own background colour as 0xRRGGBB, or black when the terminal does not answer.</summary>
    public int Background { get; }

    const int QueryMs = 300;

    /// <summary>
    /// Asks the terminal for its background colour (OSC 11) and reads the answer from the input for up to
    /// <see cref="QueryMs"/> milliseconds, before the key loop starts reading. Returns black without an answer.
    /// </summary>
    static int ReadBackground()
    {
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
            return 0;
        uint? mode = OperatingSystem.IsWindows()
            ? WindowsConsole.EnableVirtualTerminalInput()
            : null;
        try
        {
            _ = Console.KeyAvailable;
            Console.Out.Write("\x1b]11;?\x1b\\");
            Console.Out.Flush();
            var reply = new StringBuilder();
            long end = Stopwatch.GetTimestamp() + Stopwatch.Frequency * QueryMs / 1000;
            while (Stopwatch.GetTimestamp() < end)
            {
                if (!Console.KeyAvailable)
                {
                    Thread.Sleep(5);
                    continue;
                }
                var key = Console.ReadKey(intercept: true);
                if ((key.Modifiers & ConsoleModifiers.Alt) != 0)
                    reply.Append('\x1b');
                reply.Append(key.KeyChar);
                if (key.KeyChar == '\a' || reply.ToString().EndsWith("\x1b\\"))
                    break;
            }
            return ParseColour(reply.ToString()) ?? 0;
        }
        catch (InvalidOperationException)
        {
            return 0;
        }
        finally
        {
            if (mode is { } m)
                WindowsConsole.RestoreInput(m);
        }
    }

    /// <summary>
    /// Reads the colour in an OSC 11 answer such as <c>ESC ] 11 ; rgb:1c1c/1c1c/1c1c ESC \</c>, with 1 to 4 hex digits
    /// per channel. Returns 0xRRGGBB, or null when <paramref name="reply"/> holds no colour.
    /// </summary>
    internal static int? ParseColour(string reply)
    {
        var m = System.Text.RegularExpressions.Regex.Match(
            reply,
            @"rgb:([0-9a-fA-F]{1,4})/([0-9a-fA-F]{1,4})/([0-9a-fA-F]{1,4})"
        );
        if (!m.Success)
            return null;
        int Channel(int g)
        {
            string hex = m.Groups[g].Value;
            int max = (1 << (4 * hex.Length)) - 1;
            return (int)Math.Round(Convert.ToInt32(hex, 16) * 255.0 / max);
        }
        return Channel(1) << 16 | Channel(2) << 8 | Channel(3);
    }

    /// <summary>Reads the terminal's size; a change redraws everything with the next frame.</summary>
    public void UpdateSize()
    {
        int c,
            r;
        if (OperatingSystem.IsWindows())
        {
            if (!WindowsConsole.TryWindowSize(out c, out r))
                (c, r) = (80, 24);
        }
        else
        {
            try
            {
                (c, r) = (Console.WindowWidth, Console.WindowHeight);
            }
            catch
            {
                (c, r) = (80, 24);
            }
        }
        (c, r) = (Math.Max(c, 10), Math.Max(r, 3));
        if (c == _cols && r == _rows)
            return;
        (_cols, _rows) = (c, r);
        Stats.Event("size", c, r);
        View = new ViewRequest(_cols, _rows, CellShape.HeightToWidth());
        _screen.Resize(_cols, _rows);
        _fullRedraw = true;
    }

    public ViewRequest View { get; private set; } = new(80, 24, 2.0);

    /// <summary>Draws the cells of <paramref name="f"/>, and the bar if it changed or the screen was redrawn.</summary>
    public void Draw(VideoFrame f)
    {
        long start = Stopwatch.GetTimestamp();
        (_writeTicks, _bytes, _cellsSent) = (0, 0, 0);
        if (_fullRedraw)
        {
            Emit("\x1b[0m\x1b[2J");
            _curFg = _curBg = -1;
            _screen.Clear();
        }
        bool full = _fullRedraw;
        if (full || _barDirty)
            LayoutBar();
        _last = f;
        DrawCells(f);
        if (full || _barDirty)
            DrawBar();
        _fullRedraw = false;
        Flush();
        long total = Stopwatch.GetTimestamp() - start;
        LastDraw = (Stats.Ms(total - _writeTicks), Stats.Ms(_writeTicks), _bytes, _cellsSent);
        Draws++;
    }

    /// <summary>The number of <see cref="Draw"/> calls so far.</summary>
    public long Draws { get; private set; }

    /// <summary>Build time and write time in milliseconds, bytes written and cells sent by the last <see cref="Draw"/>.</summary>
    public (double BuildMs, double WriteMs, long Bytes, int Cells) LastDraw { get; private set; }

    long _writeTicks,
        _bytes;
    int _cellsSent;

    /// <summary>
    /// Sets the floating bar's content to one or more lines of text segments; segments with Key set
    /// are drawn in the key colour. Lines are stacked, right-aligned, in one box as wide as the longest. Cells
    /// it uncovers are redrawn from the last drawn picture when the bar is next drawn.
    /// </summary>
    public void SetBar(params (string Text, bool Key)[][] lines)
    {
        var key = string.Join(
            "\n",
            lines.Select(l =>
                string.Concat(l.Select(seg => (seg.Key ? "*" : "") + seg.Text + "\0"))
            )
        );
        if (key == _barKey)
            return;
        for (int r = BarRow; r < BarRow + _barRows && r < _rows; r++)
        for (int c = _barCol; c < _barCol + _barWidth && c < _cols; c++)
            _screen.Chars[r * _cols + c] = 0;
        _bar = lines;
        _barKey = key;
        _barDirty = true;
    }

    void LayoutBar()
    {
        _barWidth = Math.Min(
            _bar.Length == 0 ? 0 : _bar.Max(l => l.Sum(seg => seg.Text.Length)),
            _cols
        );
        _barRows = Math.Min(_bar.Length, Math.Max(_rows - BarRow, 0));
        int margin = Math.Max((int)Math.Round(BarRow * View.CellRatio), 1);
        _barCol = Math.Max(_cols - _barWidth - margin, 0);
    }

    void DrawBar()
    {
        LayoutBar();
        _barDirty = false;
        if (_barWidth == 0)
            return;

        for (int r = 0; r < _barRows; r++)
        {
            Emit($"\x1b[{BarRow + r + 1};{_barCol + 1}H");
            int length = Math.Min(_bar[r].Sum(seg => seg.Text.Length), _barWidth);
            if (length < _barWidth)
            {
                SetColors(BarText, BarBg);
                Emit(new string(' ', _barWidth - length));
            }
            int left = length;
            foreach (var (text, key) in _bar[r])
            {
                var t = text.Length > left ? Cut(text, left) : text;
                left -= t.Length;
                SetColors(key ? BarKey : BarText, BarBg);
                Emit(key ? "\x1b[1m" : "");
                Emit(t);
                if (key)
                    Emit("\x1b[22m");
            }
        }
    }

    bool UnderBar(int row, int col) =>
        row >= BarRow && row < BarRow + _barRows && col >= _barCol && col < _barCol + _barWidth;

    void DrawCells(VideoFrame frame)
    {
        var f = frame.Cells;
        int cursorRow = -1,
            cursorCol = -1;
        _screen.Begin(frame.CrabCells, frame.Exact);
        for (int row = 0; row < Math.Min(f.Rows, _rows); row++)
        {
            for (int col = 0; col < Math.Min(f.Cols, _cols); col++)
            {
                int i = row * f.Cols + col;
                int ch = f.Chars[i];
                int fg = f.Fg[i],
                    bg = f.Bg[i];
                if (UnderBar(row, col) || !_screen.Take(row, col, ch, fg, bg))
                    continue;

                WriteCell(row, col, ch, fg, bg, cursorRow, cursorCol);
                _cellsSent++;
                cursorRow = row;
                cursorCol = col + 1;
            }
        }
    }

    /// <summary>
    /// Draws the bar when its content changed, and the cells of the last drawn picture that a narrower bar
    /// uncovers. Used when no frames are drawn.
    /// </summary>
    public void DrawBarIfChanged()
    {
        if (!_barDirty)
            return;
        if (_last != null && !_fullRedraw)
        {
            LayoutBar();
            DrawCells(_last);
        }
        DrawBar();
        Flush();
    }

    /// <summary>Returns the first <paramref name="length"/> UTF-16 units of <paramref name="text"/>, one fewer where that would split a surrogate pair.</summary>
    public static string Cut(string text, int length)
    {
        if (length <= 0)
            return "";
        if (length >= text.Length)
            return text;
        return char.IsHighSurrogate(text[length - 1]) ? text[..(length - 1)] : text[..length];
    }

    void SetColors(int fg, int bg) => Emit(Sgr(ref _curFg, ref _curBg, 'x', fg, bg));

    const int MaxGap = 3;

    void WriteCell(int row, int col, int ch, int fg, int bg, int cursorRow, int cursorCol)
    {
        int curFg = _curFg,
            curBg = _curBg;
        var direct =
            Move(cursorRow, cursorCol, row, col)
            + Sgr(ref curFg, ref curBg, ch, fg, bg)
            + Glyph(ch);
        if (
            cursorRow == row
            && col - cursorCol is >= 1 and <= MaxGap
            && Rewritable(row, cursorCol, col)
        )
        {
            int rewriteFg = _curFg,
                rewriteBg = _curBg;
            var sb = new StringBuilder();
            for (int c = cursorCol; c < col; c++)
            {
                int i = row * _cols + c;
                sb.Append(
                        Sgr(
                            ref rewriteFg,
                            ref rewriteBg,
                            _screen.Chars[i],
                            _screen.Fg[i],
                            _screen.Bg[i]
                        )
                    )
                    .Append(Glyph(_screen.Chars[i]));
            }
            sb.Append(Sgr(ref rewriteFg, ref rewriteBg, ch, fg, bg)).Append(Glyph(ch));
            var rewrite = sb.ToString();
            if (Encoding.UTF8.GetByteCount(rewrite) < Encoding.UTF8.GetByteCount(direct))
            {
                Emit(rewrite);
                (_curFg, _curBg) = (rewriteFg, rewriteBg);
                return;
            }
        }
        Emit(direct);
        (_curFg, _curBg) = (curFg, curBg);
    }

    bool Rewritable(int row, int from, int to)
    {
        for (int c = from; c < to; c++)
        {
            int i = row * _cols + c;
            if (
                UnderBar(row, c)
                || _screen.Chars[i] == 0
                || _screen.Bg[i] < 0
                || _screen.Chars[i] != ' ' && _screen.Fg[i] < 0
            )
                return false;
        }
        return true;
    }

    public const int PlainBackground = -2;
    public const int PlainForeground = -2;

    static string Glyph(int codePoint) =>
        codePoint < 0x80 ? ((char)codePoint).ToString()
        : Rune.IsValid(codePoint) ? char.ConvertFromUtf32(codePoint)
        : "\uFFFD";

    static string Sgr(ref int curFg, ref int curBg, int ch, int fg, int bg)
    {
        bool setFg = ch != ' ' && fg != curFg,
            setBg = bg != curBg;
        if (!setFg && !setBg)
            return "";
        string? f =
            !setFg ? null
            : fg == PlainForeground ? "39"
            : $"38;2;{(fg >> 16) & 255};{(fg >> 8) & 255};{fg & 255}";
        string? b =
            !setBg ? null
            : bg == PlainBackground ? "49"
            : $"48;2;{(bg >> 16) & 255};{(bg >> 8) & 255};{bg & 255}";
        if (setFg)
            curFg = fg;
        if (setBg)
            curBg = bg;
        return f != null && b != null ? $"\x1b[{f};{b}m" : $"\x1b[{f ?? b}m";
    }

    string Move(int fromRow, int fromCol, int row, int col)
    {
        var best = Cup(row, col);
        if (fromRow < 0 || row < fromRow)
            return best;
        int down = row - fromRow;
        bool pending = fromCol >= _cols;
        void Consider(string candidate)
        {
            if (candidate.Length < best.Length)
                best = candidate;
        }
        string toCol = col == 0 ? "" : Cuf(col);
        if (down == 0)
        {
            if (col == fromCol)
                return "";
            if (!pending)
                Consider(col > fromCol ? Cuf(col - fromCol) : Cub(fromCol - col));
            Consider("\r" + toCol);
            return best;
        }
        Consider(string.Concat(Enumerable.Repeat("\r\n", down)) + toCol);
        string vertical = Cud(down);
        if (!pending && col == fromCol)
            Consider(vertical);
        else if (!pending && col > fromCol)
            Consider(vertical + Cuf(col - fromCol));
        else if (!pending)
            Consider(vertical + Cub(fromCol - col));
        Consider(vertical + "\r" + toCol);
        return best;
    }

    static string Cup(int row, int col) =>
        row == 0 ? (col == 0 ? "\x1b[H" : $"\x1b[;{col + 1}H")
        : col == 0 ? $"\x1b[{row + 1}H"
        : $"\x1b[{row + 1};{col + 1}H";

    static string Cuf(int n) => n == 1 ? "\x1b[C" : $"\x1b[{n}C";

    static string Cub(int n) => n == 1 ? "\x1b[D" : $"\x1b[{n}D";

    static string Cud(int n) => n == 1 ? "\x1b[B" : $"\x1b[{n}B";

    void Emit(string s)
    {
        foreach (var rune in s.EnumerateRunes())
            EmitChar(rune.Value);
    }

    void EmitChar(int codePoint)
    {
        if (codePoint < 0x80)
            _buf.WriteByte((byte)codePoint);
        else
        {
            int n = new Rune(codePoint).EncodeToUtf8(_utf8);
            _buf.Write(_utf8, 0, n);
        }
    }

    static ReadOnlySpan<byte> BeginUpdate => "\x1b[?2026h"u8;
    static ReadOnlySpan<byte> EndUpdate => "\x1b[?2026l"u8;

    void Flush()
    {
        if (_buf.Length == BeginUpdate.Length)
            return;
        _buf.Write(EndUpdate);
        long start = Stopwatch.GetTimestamp();
        _out.Write(_buf.GetBuffer(), 0, (int)_buf.Length);
        _out.Flush();
        _writeTicks += Stopwatch.GetTimestamp() - start;
        _bytes += _buf.Length;
        _buf.SetLength(0);
        _buf.Write(BeginUpdate);
    }

    const string RestoreSequence = "\x1b[0m\x1b[2J\x1b[?1004l\x1b[?25h\x1b[?1049l";

    /// <summary>Restores the terminal, as <see cref="Restore"/> does.</summary>
    public void Dispose() => Restore();

    /// <summary>
    /// Leaves the alternate screen, shows the cursor and turns off focus reports. Writes straight to the terminal, only
    /// the first time it is called, so it can be called from a signal or crash handler while another thread draws.
    /// </summary>
    public static void Restore()
    {
        if (Interlocked.Exchange(ref _restored, 1) != 0)
            return;
        try
        {
            using var o = Console.OpenStandardOutput();
            var bytes = Encoding.ASCII.GetBytes(RestoreSequence);
            o.Write(bytes, 0, bytes.Length);
            o.Flush();
        }
        catch (IOException e)
        {
            Debug.WriteLine(e);
        }
    }

    static int _restored;
}

static class CellShape
{
    const double Default = 2.0;

    [StructLayout(LayoutKind.Sequential)]
    struct WinSize
    {
        public ushort Rows,
            Cols,
            XPixel,
            YPixel;
    }

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)]
    static extern int Ioctl(int fd, nuint request, out WinSize ws);

    const uint Tiocgwinsz = 0x5413;

    /// <summary>Cell height divided by cell width. Returns 2 when the terminal does not report pixel sizes or reports implausible ones.</summary>
    public static double HeightToWidth()
    {
        double ratio = 0;
        try
        {
            if (OperatingSystem.IsWindows())
                ratio = WindowsConsole.FontRatio();
            else if (
                Ioctl(1, Tiocgwinsz, out var ws) == 0
                && ws is { XPixel: > 0, YPixel: > 0, Cols: > 0, Rows: > 0 }
            )
                ratio = ((double)ws.YPixel / ws.Rows) / ((double)ws.XPixel / ws.Cols);
        }
        catch (Exception)
        {
            ratio = 0;
        }
        return ratio is >= 1.2 and <= 3.0 ? ratio : Default;
    }
}

static class WindowsConsole
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct ConsoleFontInfoEx
    {
        public uint Size,
            Font;
        public short FontWidth,
            FontHeight;
        public uint Family,
            Weight;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string FaceName;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GetCurrentConsoleFontEx(
        IntPtr h,
        bool maximumWindow,
        ref ConsoleFontInfoEx info
    );

    /// <summary>Console font height divided by width, or 0 when unknown.</summary>
    public static double FontRatio()
    {
        var info = new ConsoleFontInfoEx
        {
            Size = (uint)Marshal.SizeOf<ConsoleFontInfoEx>(),
            FaceName = "",
        };
        if (!GetCurrentConsoleFontEx(GetStdHandle(-11), false, ref info) || info.FontWidth <= 0)
            return 0;
        return (double)info.FontHeight / info.FontWidth;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ScreenBufferInfo
    {
        public short SizeX,
            SizeY,
            CursorX,
            CursorY;
        public ushort Attributes;
        public short Left,
            Top,
            Right,
            Bottom;
        public short MaxX,
            MaxY;
    }

    [DllImport("kernel32.dll")]
    static extern bool GetConsoleScreenBufferInfo(IntPtr h, out ScreenBufferInfo info);

    /// <summary>Reads the console window's width and height in cells with one call. Returns false when the output is not a console.</summary>
    public static bool TryWindowSize(out int columns, out int rows)
    {
        if (!GetConsoleScreenBufferInfo(GetStdHandle(-11), out var info))
        {
            (columns, rows) = (0, 0);
            return false;
        }
        columns = info.Right - info.Left + 1;
        rows = info.Bottom - info.Top + 1;
        return true;
    }

    [DllImport("kernel32.dll")]
    static extern IntPtr GetStdHandle(int n);

    [DllImport("kernel32.dll")]
    static extern bool GetConsoleMode(IntPtr h, out uint mode);

    [DllImport("kernel32.dll")]
    static extern bool SetConsoleMode(IntPtr h, uint mode);

    /// <summary>Turns on virtual terminal processing for the Windows console output.</summary>
    public static void EnableVirtualTerminal()
    {
        var h = GetStdHandle(-11);
        if (GetConsoleMode(h, out var mode))
            SetConsoleMode(h, mode | 0x0004);
    }

    /// <summary>
    /// Turns on virtual terminal input for the Windows console so answers to queries arrive as input. Returns the
    /// previous mode, or null when the mode cannot be read.
    /// </summary>
    public static uint? EnableVirtualTerminalInput()
    {
        var h = GetStdHandle(-10);
        if (!GetConsoleMode(h, out var mode))
            return null;
        SetConsoleMode(h, mode | 0x0200);
        return mode;
    }

    /// <summary>Sets the Windows console input back to <paramref name="mode"/>.</summary>
    public static void RestoreInput(uint mode) => SetConsoleMode(GetStdHandle(-10), mode);
}
