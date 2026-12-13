using System.Reflection;

namespace ClaudeFm;

sealed class ZenLoop
{
    const string Magic = "ZEN1";
    const int MaxSide = 512;
    const int MaxFrames = 4096;
    const int MaxRun = 255;
    const int Empty = TerminalRenderer.PlainBackground;
    const int Upper = 0x2580,
        Lower = 0x2584;

    public int Width { get; }
    public int Height { get; }
    public int Fps { get; }
    public int[] Palette { get; }
    public byte[][] Frames { get; }

    /// <summary>
    /// Creates a loop of <paramref name="frames"/>, each <paramref name="width"/> x <paramref name="height"/> squares in
    /// row order, holding 0 for an empty square or 1 + an index into <paramref name="palette"/> (0xRRGGBB colours).
    /// </summary>
    public ZenLoop(int width, int height, int fps, int[] palette, byte[][] frames)
    {
        if (width is < 1 or > MaxSide || height is < 1 or > MaxSide)
            throw new InvalidDataException("zen loop: bad frame size");
        if (fps is < 1 or > 60)
            throw new InvalidDataException("zen loop: bad frame rate");
        if (palette.Length is < 1 or > 255)
            throw new InvalidDataException("zen loop: bad palette size");
        if (frames.Length is < 1 or > MaxFrames)
            throw new InvalidDataException("zen loop: bad frame count");
        foreach (var f in frames)
        {
            if (f.Length != width * height)
                throw new InvalidDataException("zen loop: bad frame length");
            foreach (var v in f)
                if (v > palette.Length)
                    throw new InvalidDataException("zen loop: colour index outside the palette");
        }
        (Width, Height, Fps, Palette, Frames) = (width, height, fps, palette, frames);
    }

    /// <summary>Loads the loop from the embedded resource zen.bin.</summary>
    public static ZenLoop Load()
    {
        using var stream = Assembly
            .GetExecutingAssembly()
            .GetManifestResourceStream("ClaudeFm.zen.bin")
            ?? throw new InvalidOperationException("zen.bin missing");
        return Read(stream);
    }

    /// <summary>
    /// Reads a loop: "ZEN1", palette size P and P RGB triples, width, height and frame count as 16-bit little-endian
    /// values, the frame rate, then each frame's squares in row order as pairs of run length (1 to 255) and value
    /// (0 empty, 1 to P a palette colour). Throws <see cref="InvalidDataException"/> when the data does not follow
    /// this format or has bytes left over.
    /// </summary>
    public static ZenLoop Read(Stream stream)
    {
        using var r = new BinaryReader(stream);
        try
        {
            if (new string(r.ReadChars(4)) != Magic)
                throw new InvalidDataException("zen loop: not a zen loop");
            int count = r.ReadByte();
            var palette = new int[count];
            for (int i = 0; i < count; i++)
                palette[i] = r.ReadByte() << 16 | r.ReadByte() << 8 | r.ReadByte();
            int width = r.ReadUInt16(),
                height = r.ReadUInt16(),
                frameCount = r.ReadUInt16(),
                fps = r.ReadByte();
            if (
                width is < 1 or > MaxSide
                || height is < 1 or > MaxSide
                || frameCount is < 1 or > MaxFrames
            )
                throw new InvalidDataException("zen loop: bad header");
            var frames = new byte[frameCount][];
            for (int f = 0; f < frameCount; f++)
            {
                var squares = frames[f] = new byte[width * height];
                for (int at = 0; at < squares.Length; )
                {
                    int run = r.ReadByte();
                    byte value = r.ReadByte();
                    if (run == 0 || at + run > squares.Length)
                        throw new InvalidDataException("zen loop: bad run");
                    squares.AsSpan(at, run).Fill(value);
                    at += run;
                }
            }
            if (stream.CanSeek && stream.Position != stream.Length)
                throw new InvalidDataException("zen loop: data after the last frame");
            return new ZenLoop(width, height, fps, palette, frames);
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException("zen loop: data ends early");
        }
    }

    /// <summary>Writes the loop in the format <see cref="Read"/> reads.</summary>
    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.ASCII, leaveOpen: true);
        w.Write(Magic.ToCharArray());
        w.Write((byte)Palette.Length);
        foreach (int c in Palette)
        {
            w.Write((byte)(c >> 16));
            w.Write((byte)(c >> 8));
            w.Write((byte)c);
        }
        w.Write((ushort)Width);
        w.Write((ushort)Height);
        w.Write((ushort)Frames.Length);
        w.Write((byte)Fps);
        foreach (var f in Frames)
            for (int at = 0; at < f.Length; )
            {
                int run = 1;
                while (at + run < f.Length && run < MaxRun && f[at + run] == f[at])
                    run++;
                w.Write((byte)run);
                w.Write(f[at]);
                at += run;
            }
    }

    /// <summary>
    /// Returns frame <paramref name="index"/> as <paramref name="cols"/> x <paramref name="rows"/> cells, centred, at
    /// one square per column and two per row like the crab in the normal view, made smaller by the smallest whole
    /// factor that fits it into the columns and into the rows less <paramref name="margin"/> above and below. Cells
    /// without a square take <see cref="TerminalRenderer.PlainBackground"/>.
    /// </summary>
    public CellFrame Draw(int index, int cols, int rows, int margin)
    {
        var cells = new CellFrame(cols, rows);
        Array.Fill(cells.Chars, ' ');
        Array.Fill(cells.Fg, Empty);
        Array.Fill(cells.Bg, Empty);
        var frame = Frames[index % Frames.Length];
        int factor = 1;
        while (
            factor < Math.Max(Width, Height)
            && (
                (Width + factor - 1) / factor > cols
                || ((Height + factor - 1) / factor + 1) / 2 > rows - 2 * margin
            )
        )
            factor++;
        int w = (Width + factor - 1) / factor,
            h = (Height + factor - 1) / factor;
        int left = (cols - w) / 2,
            top = (rows * 2 - h) / 2;
        for (int cy = Math.Max(top / 2, 0); cy < rows; cy++)
        for (int cx = Math.Max(left, 0); cx < Math.Min(left + w, cols); cx++)
        {
            int upper = Square(frame, factor, cx - left, cy * 2 - top, w, h);
            int lower = Square(frame, factor, cx - left, cy * 2 + 1 - top, w, h);
            int o = cy * cols + cx;
            if (upper == lower)
            {
                cells.Bg[o] = upper;
                continue;
            }
            if (upper == Empty)
                (cells.Chars[o], cells.Fg[o], cells.Bg[o]) = (Lower, lower, Empty);
            else
                (cells.Chars[o], cells.Fg[o], cells.Bg[o]) = (Upper, upper, lower);
        }
        return cells;
    }

    int Square(byte[] frame, int factor, int x, int y, int w, int h)
    {
        if (x < 0 || y < 0 || x >= w || y >= h)
            return Empty;
        if (factor == 1)
            return Colour(frame[y * Width + x]);
        Span<int> counts = stackalloc int[256];
        int best = 0,
            bestCount = 0;
        for (int sy = y * factor; sy < Math.Min((y + 1) * factor, Height); sy++)
        for (int sx = x * factor; sx < Math.Min((x + 1) * factor, Width); sx++)
        {
            int v = frame[sy * Width + sx];
            int n = ++counts[v];
            if (n > bestCount || n == bestCount && best == 0)
                (best, bestCount) = (v, n);
        }
        return Colour((byte)best);
    }

    int Colour(byte value) => value == 0 ? Empty : Palette[value - 1];
}
