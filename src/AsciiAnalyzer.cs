using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;
using System.Text.Json;

namespace ClaudeFm;

public sealed class AsciiAnalyzer
{
    public const int SamplesX = 4,
        SamplesY = 8;
    const int N = SamplesX * SamplesY;
    const float Smoothing = 0.15f;

    readonly float[] _templates;
    readonly char[] _chars;
    readonly GlyphNet _net = GlyphNet.Load();
    readonly int[] _glyphChar,
        _glyphTemplate;
    int[] _glyphs = [];
    bool[] _coloured = [];
    int[] _prevLevel = [];
    bool[] _prevBlock = [];
    byte[] _luma = [];
    bool[] _strong = [];
    const float CutJump = 40;

    const float DarkBelow = 118,
        LightAbove = 138;
    const int MinContrast = 40;

    byte[] _cache = [];
    bool[] _cacheValid = [],
        _cacheNear = [];
    int[] _cacheChar = [],
        _cacheFg = [],
        _cacheBg = [];
    int _cachePaper = -1,
        _cacheInk = -1;
    bool _cacheDark;

    static int ColourDistance(int a, int b) =>
        a < 0 || b < 0
            ? int.MaxValue
            : Math.Abs((a >> 16 & 255) - (b >> 16 & 255))
                + Math.Abs((a >> 8 & 255) - (b >> 8 & 255))
                + Math.Abs((a & 255) - (b & 255));

    const int ReuseTolerance = 6;
    int _prevCols,
        _prevRows;
    float _paperL = float.NaN,
        _inkL;
    readonly float[] _paper = new float[3],
        _ink = new float[3];
    bool _darkScene;

    public bool Cut { get; private set; }

    public int Background =>
        _darkScene
            ? PixelArt.Pack(_ink[0], _ink[1], _ink[2])
            : PixelArt.Pack(_paper[0], _paper[1], _paper[2]);
    float _medianL = float.NaN;

    const float MinStroke = 0.12f;

    /// <summary>Loads the character network and the character shapes from the embedded resources.</summary>
    public AsciiAnalyzer()
    {
        using var s = typeof(AsciiAnalyzer).Assembly.GetManifestResourceStream(
            "ClaudeFm.ascii.json"
        ) ?? throw new InvalidOperationException("ascii templates missing");
        var doc = JsonDocument.Parse(s).RootElement;
        if (
            doc.GetProperty("width").GetInt32() != SamplesX
            || doc.GetProperty("height").GetInt32() != SamplesY
        )
            throw new InvalidOperationException("ascii template size changed");
        var list = doc.GetProperty("templates").EnumerateArray().ToList();
        _chars = new char[list.Count];
        _templates = new float[list.Count * N];
        for (int t = 0; t < list.Count; t++)
        {
            _chars[t] = list[t].GetProperty("char").GetString()![0];
            int i = 0;
            foreach (var v in list[t].GetProperty("cov").EnumerateArray())
                _templates[t * N + i++] = v.GetSingle();
        }
        _glyphChar = _net.Glyphs.ToArray();
        _glyphTemplate = _glyphChar
            .Select(c => Math.Max(Array.IndexOf(_chars, (char)c), 0))
            .ToArray();
    }

    /// <summary>
    /// Measures the paper, the ink and whether the scene is dark from an RGB24 picture before
    /// <see cref="Analyze"/> draws it, and sets <see cref="Cut"/> when they jump. At a cut the cells forget what they
    /// drew before: their brightness steps, which of them were blocks and the characters the network chose.
    /// </summary>
    /// <param name="rgb">The frame scaled with area averaging.</param>
    /// <param name="hidden">Samples to leave out of the measurement (the crab, drawn separately).</param>
    public void Measure(byte[] rgb, bool[]? hidden = null)
    {
        UpdatePalette(rgb, hidden);
        if (Cut)
            Forget();
    }

    /// <summary>
    /// Makes every cell forget what it drew before: its brightness step, whether it was a block, its cached samples
    /// and the character the network chose.
    /// </summary>
    public void Forget()
    {
        Array.Clear(_prevLevel);
        Array.Clear(_prevBlock);
        Array.Clear(_cacheValid);
        _net.Forget();
    }

    /// <summary>
    /// Moves what every cell of the picture part of <paramref name="spec"/> drew before by whole cells, for a picture
    /// that slid by <paramref name="dx"/> cells left and <paramref name="dy"/> cells up: each cell takes the brightness
    /// step, block state, cached samples and network character of the cell that showed the same part of the scene.
    /// Cells that come into view start fresh, and the edge strips keep theirs.
    /// </summary>
    public void Shift(FrameSpec spec, int dx, int dy)
    {
        if (spec.Cols != _prevCols || spec.Rows != _prevRows)
            return;
        var rect = (spec.OffsetX, spec.OffsetY, spec.ImageCols, spec.ImageRows);
        CellGrid.Shift(_prevLevel, spec.Cols, 1, rect, dx, dy, 0);
        CellGrid.Shift(_prevBlock, spec.Cols, 1, rect, dx, dy, false);
        CellGrid.Shift(_cache, spec.Cols, N * 3, rect, dx, dy, (byte)0);
        CellGrid.Shift(_cacheValid, spec.Cols, 1, rect, dx, dy, false);
        CellGrid.Shift(_cacheNear, spec.Cols, 1, rect, dx, dy, false);
        CellGrid.Shift(_cacheChar, spec.Cols, 1, rect, dx, dy, 0);
        CellGrid.Shift(_cacheFg, spec.Cols, 1, rect, dx, dy, 0);
        CellGrid.Shift(_cacheBg, spec.Cols, 1, rect, dx, dy, 0);
        _net.Shift(spec.Cols, spec.Rows, rect, dx, dy);
    }

    /// <summary>
    /// Analyses an RGB24 picture of <paramref name="cols"/> x <paramref name="rows"/> cells of
    /// <see cref="SamplesX"/> x <see cref="SamplesY"/> samples each, with the paper and ink of the last
    /// <see cref="Measure"/>. Scene characters come from <see cref="GlyphNet"/>;
    /// cells with coloured pixels, and cells mostly covered by strokes (dark in a light scene, bright in a dark one)
    /// that split cleanly into two colours, become quarter blocks.
    /// </summary>
    /// <param name="rgb">The frame scaled with area averaging.</param>
    /// <param name="cols">Width of the frame in cells.</param>
    /// <param name="rows">Height of the frame in cells.</param>
    /// <param name="hidden">Samples to leave out (the crab, drawn separately). They take the scene behind the crab
    /// from <paramref name="fill"/>, or the background colour without it.</param>
    /// <param name="fill">The scene behind the hidden samples (<see cref="SceneFill"/>).</param>
    public CellFrame Analyze(
        byte[] rgb,
        int cols,
        int rows,
        bool[]? hidden = null,
        byte[]? fill = null
    )
    {
        if (hidden != null)
        {
            int bg = Background;
            byte br = (byte)(bg >> 16),
                bgg = (byte)(bg >> 8),
                bb = (byte)bg;
            Par.Ranges(hidden.Length, 1, (first, end, _) =>
            {
                for (int i = first; i < end; i++)
                {
                    if (!hidden[i])
                        continue;
                    int p = i * 3;
                    if (fill != null)
                    {
                        rgb[p] = fill[p];
                        rgb[p + 1] = fill[p + 1];
                        rgb[p + 2] = fill[p + 2];
                    }
                    else
                    {
                        rgb[p] = br;
                        rgb[p + 1] = bgg;
                        rgb[p + 2] = bb;
                    }
                }
            });
        }
        _glyphs = _net.Run(rgb, cols, rows);
        var frame = new CellFrame(cols, rows);
        if (cols != _prevCols || rows != _prevRows)
        {
            (_prevCols, _prevRows) = (cols, rows);
            _prevLevel = new int[cols * rows];
            int cells = cols * rows;
            _cache = new byte[cells * N * 3];
            _cacheValid = new bool[cells];
            _cacheNear = new bool[cells];
            _cacheChar = new int[cells];
            _cacheFg = new int[cells];
            _cacheBg = new int[cells];
            _prevBlock = new bool[cells];
            _coloured = new bool[cols * rows];
        }
        Par.For(rows, y => MeasureRow(rgb, cols, y));
        int paperNow = PixelArt.Pack(_paper[0], _paper[1], _paper[2]),
            inkNow = PixelArt.Pack(_ink[0], _ink[1], _ink[2]);
        if (
            _darkScene != _cacheDark
            || ColourDistance(paperNow, _cachePaper) > 12
            || ColourDistance(inkNow, _cacheInk) > 12
        )
        {
            Array.Clear(_cacheValid);
            (_cacheDark, _cachePaper, _cacheInk) = (_darkScene, paperNow, inkNow);
        }
        Par.For(rows, y => AnalyzeRow(rgb, frame, y));
        return frame;
    }

    unsafe void MeasureRow(byte[] rgb, int cols, int y)
    {
        int stride = cols * SamplesX;
        if (Pixels.Accelerated)
        {
            Span<byte> any = stackalloc byte[(stride + 15) / 16 * 16];
            any.Clear();
            fixed (
                byte* src = rgb,
                    flags = any
            )
            {
                for (int sy = 0; sy < SamplesY; sy++)
                {
                    byte* row = src + (y * SamplesY + sy) * stride * 3;
                    for (int i = 0; i + 16 <= stride; i += 16)
                    {
                        Pixels.Split(row + i * 3, out var r, out var g, out var b);
                        (Vector128.Load(flags + i) | Pixels.Strong(r, g, b)).Store(flags + i);
                    }
                    for (int i = stride / 16 * 16; i < stride; i++)
                    {
                        int r = row[i * 3],
                            g = row[i * 3 + 1],
                            b = row[i * 3 + 2];
                        if (PixelArt.Saturation(r, g, b) > PixelArt.MinSaturation)
                            flags[i] = 0xFF;
                    }
                }
                for (int x = 0; x < cols; x++)
                    _coloured[y * cols + x] = Unsafe.ReadUnaligned<uint>(flags + x * SamplesX) != 0;
            }
            return;
        }
        for (int x = 0; x < cols; x++)
        {
            bool coloured = false;
            for (int sy = 0; sy < SamplesY && !coloured; sy++)
            for (int sx = 0; sx < SamplesX && !coloured; sx++)
            {
                int p = ((y * SamplesY + sy) * stride + x * SamplesX + sx) * 3;
                int r = rgb[p],
                    g = rgb[p + 1],
                    b = rgb[p + 2];
                coloured = PixelArt.Saturation(r, g, b) > PixelArt.MinSaturation;
            }
            _coloured[y * cols + x] = coloured;
        }
    }

    static void SetBlocks(
        CellFrame frame,
        int o,
        int ch,
        int fg,
        int bg,
        int background,
        float detailBelow
    )
    {
        frame.Chars[o] = ch;
        frame.Fg[o] = Luma(fg) <= detailBelow ? fg : Snap(fg, background);
        frame.Bg[o] = Luma(bg) <= detailBelow ? bg : Snap(bg, background);
    }

    static float Luma(int c) =>
        0.299f * ((c >> 16) & 255) + 0.587f * ((c >> 8) & 255) + 0.114f * (c & 255);

    static int Snap(int c, int background) =>
        ColourDistance(c, background) <= SnapDistance ? background : c;

    const int SnapDistance = 45;

    const float BlockBias = 1.2f;

    bool NextToColour(int x, int y, int cols, int rows)
    {
        for (int yy = Math.Max(y - 1, 0); yy <= Math.Min(y + 1, rows - 1); yy++)
        for (int xx = Math.Max(x - 1, 0); xx <= Math.Min(x + 1, cols - 1); xx++)
            if (_coloured[yy * cols + xx])
                return true;
        return false;
    }

    void UpdatePalette(byte[] rgb, bool[]? hidden)
    {
        int n = rgb.Length / 3;
        if (_luma.Length != n)
            (_luma, _strong) = (new byte[n], new bool[n]);
        int neutral = n - Pixels.LumaAndSaturation(rgb, _luma, _strong, n);
        if (hidden != null)
            for (int i = 0; i < n; i++)
                if (hidden[i] && !_strong[i])
                {
                    _strong[i] = true;
                    neutral--;
                }
        Span<int> hist = stackalloc int[256];
        Histogram(hist, n, neutralOnly: true);
        bool all = neutral < n / 10;
        if (all)
        {
            Histogram(hist, n, neutralOnly: false);
            neutral = n;
        }
        int paperL = Percentile(hist, neutral, 0.98),
            inkL = Percentile(hist, neutral, 0.02);
        int median = Percentile(hist, neutral, 0.5);

        Span<float> paper = stackalloc float[3],
            ink = stackalloc float[3];
        Sums(
            rgb,
            n,
            all,
            paperL,
            inkL,
            out long pr,
            out long pg,
            out long pb,
            out int pn,
            out long ir,
            out long ig,
            out long ib,
            out int inn
        );
        if (pn > 0)
        {
            paper[0] = (float)pr / pn;
            paper[1] = (float)pg / pn;
            paper[2] = (float)pb / pn;
        }
        if (inn > 0)
        {
            ink[0] = (float)ir / inn;
            ink[1] = (float)ig / inn;
            ink[2] = (float)ib / inn;
        }
        if (paperL - inkL < MinContrast)
        {
            int widen = MinContrast - (paperL - inkL);
            if (median < (DarkBelow + LightAbove) / 2)
            {
                paperL += widen;
                for (int c = 0; c < 3; c++)
                    paper[c] = Math.Min(paper[c] + widen, 255);
            }
            else
            {
                inkL -= widen;
                for (int c = 0; c < 3; c++)
                    ink[c] = Math.Max(ink[c] - widen, 0);
            }
        }

        bool cut =
            float.IsNaN(_paperL)
            || Math.Abs(paperL - _paperL) > CutJump
            || Math.Abs(inkL - _inkL) > CutJump
            || Math.Abs(median - _medianL) > CutJump
                && Math.Max(Math.Abs(paperL - _paperL), Math.Abs(inkL - _inkL)) > CutJump / 2;
        Cut = cut;
        float a = cut ? 1f : Smoothing;
        _paperL = float.IsNaN(_paperL) ? paperL : _paperL + (paperL - _paperL) * a;
        _inkL += (inkL - _inkL) * a;
        for (int c = 0; c < 3; c++)
        {
            _paper[c] += (paper[c] - _paper[c]) * a;
            _ink[c] += (ink[c] - _ink[c]) * a;
        }

        _medianL = float.IsNaN(_medianL) ? median : _medianL + (median - _medianL) * a;
        if (_medianL < DarkBelow)
            _darkScene = true;
        else if (_medianL > LightAbove)
            _darkScene = false;
    }

    unsafe void Histogram(Span<int> hist, int n, bool neutralOnly)
    {
        Span<int> parts = stackalloc int[1024];
        parts.Clear();
        fixed (byte* luma = _luma)
        fixed (bool* strong = _strong)
        fixed (int* h = parts)
        {
            byte* flag = (byte*)strong;
            int i = 0;
            if (neutralOnly)
            {
                for (; i + 4 <= n; i += 4)
                {
                    h[luma[i]] += flag[i] ^ 1;
                    h[256 + luma[i + 1]] += flag[i + 1] ^ 1;
                    h[512 + luma[i + 2]] += flag[i + 2] ^ 1;
                    h[768 + luma[i + 3]] += flag[i + 3] ^ 1;
                }
                for (; i < n; i++)
                    h[luma[i]] += flag[i] ^ 1;
            }
            else
            {
                for (; i + 4 <= n; i += 4)
                {
                    h[luma[i]]++;
                    h[256 + luma[i + 1]]++;
                    h[512 + luma[i + 2]]++;
                    h[768 + luma[i + 3]]++;
                }
                for (; i < n; i++)
                    h[luma[i]]++;
            }
        }
        for (int k = 0; k < 256; k++)
            hist[k] = parts[k] + parts[256 + k] + parts[512 + k] + parts[768 + k];
    }

    unsafe void Sums(
        byte[] rgb,
        int n,
        bool all,
        int paperL,
        int inkL,
        out long pr,
        out long pg,
        out long pb,
        out int pn,
        out long ir,
        out long ig,
        out long ib,
        out int inn
    )
    {
        (pr, pg, pb, pn, ir, ig, ib, inn) = (0, 0, 0, 0, 0, 0, 0, 0);
        int i = 0;
        if (Pixels.Accelerated)
        {
            var paperV = Vector128.Create((byte)paperL);
            var inkV = Vector128.Create((byte)inkL);
            Vector128<ulong> pR = default,
                pG = default,
                pB = default,
                iR = default,
                iG = default,
                iB = default;
            var zero = Vector128<byte>.Zero;
            fixed (
                byte* src = rgb,
                    luma = _luma
            )
            fixed (bool* strong = _strong)
                for (; i + 16 <= n; i += 16)
                {
                    Pixels.Split(src + i * 3, out var r, out var g, out var b);
                    var l = Vector128.Load(luma + i);
                    var use = all
                        ? Vector128<byte>.AllBitsSet
                        : Vector128.Equals(Vector128.Load((byte*)strong + i), zero);
                    var isPaper = use & Vector128.Equals(Vector128.Max(l, paperV), l);
                    var isInk = use & Vector128.Equals(Vector128.Min(l, inkV), l);
                    pn += BitOperations.PopCount(isPaper.ExtractMostSignificantBits());
                    inn += BitOperations.PopCount(isInk.ExtractMostSignificantBits());
                    pR += Sse2.SumAbsoluteDifferences(r & isPaper, zero).AsUInt64();
                    pG += Sse2.SumAbsoluteDifferences(g & isPaper, zero).AsUInt64();
                    pB += Sse2.SumAbsoluteDifferences(b & isPaper, zero).AsUInt64();
                    iR += Sse2.SumAbsoluteDifferences(r & isInk, zero).AsUInt64();
                    iG += Sse2.SumAbsoluteDifferences(g & isInk, zero).AsUInt64();
                    iB += Sse2.SumAbsoluteDifferences(b & isInk, zero).AsUInt64();
                }
            (pr, pg, pb) = (
                (long)Vector128.Sum(pR),
                (long)Vector128.Sum(pG),
                (long)Vector128.Sum(pB)
            );
            (ir, ig, ib) = (
                (long)Vector128.Sum(iR),
                (long)Vector128.Sum(iG),
                (long)Vector128.Sum(iB)
            );
        }
        for (; i < n; i++)
        {
            if (!all && _strong[i])
                continue;
            int l = _luma[i];
            if (l >= paperL)
            {
                pr += rgb[i * 3];
                pg += rgb[i * 3 + 1];
                pb += rgb[i * 3 + 2];
                pn++;
            }
            if (l <= inkL)
            {
                ir += rgb[i * 3];
                ig += rgb[i * 3 + 1];
                ib += rgb[i * 3 + 2];
                inn++;
            }
        }
    }

    readonly record struct RowStyle(
        int Background,
        float DetailBelow,
        float BgL,
        float Sign,
        float Range
    );

    void DrawCell(
        CellFrame frame,
        int o,
        ReadOnlySpan<float> r,
        ReadOnlySpan<float> g,
        ReadOnlySpan<float> b,
        bool nextToColour,
        in RowStyle style
    )
    {
        Span<float> pointDev = stackalloc float[N];
        bool wasBlock = _prevBlock[o];
        _prevBlock[o] = false;
        bool blocks = PixelArt.TryDraw(
            r,
            g,
            b,
            nextToColour,
            style.DetailBelow,
            style.Background,
            out int blockCh,
            out int blockFg,
            out int blockBg,
            out float blockError,
            out bool coloured
        );
        if (blocks && coloured)
        {
            SetBlocks(frame, o, blockCh, blockFg, blockBg, style.Background, style.DetailBelow);
            return;
        }

        float strongest = 0;
        for (int i = 0; i < N; i++)
        {
            pointDev[i] = Math.Clamp(
                style.Sign
                    * (0.299f * r[i] + 0.587f * g[i] + 0.114f * b[i] - style.BgL)
                    / style.Range,
                0f,
                1f
            );
            strongest = Math.Max(strongest, pointDev[i]);
        }
        if (strongest < MinStroke)
        {
            frame.Chars[o] = ' ';
            frame.Fg[o] = frame.Bg[o] = style.Background;
            return;
        }

        float cover = 0;
        for (int i = 0; i < N; i++)
            cover += pointDev[i];
        if (cover / N >= BlockInk)
        {
            var (mask, maskFg, maskBg, fit) = FitBlocks(r, g, b);
            if (fit / style.Range <= (wasBlock ? BlockFit * BlockHold : BlockFit))
            {
                SetMask(frame, o, mask, maskFg, maskBg);
                _prevBlock[o] = true;
                return;
            }
        }

        float fr = 0,
            fgc = 0,
            fb = 0;
        int nStroke = 0;
        for (int i = 0; i < N; i++)
            if (pointDev[i] >= strongest * 0.6f)
            {
                fr += r[i];
                fgc += g[i];
                fb += b[i];
                nStroke++;
            }
        int stroke = StrokeLevel(
            fr / nStroke,
            fgc / nStroke,
            fb / nStroke,
            style.BgL,
            style.Sign,
            style.Range,
            o
        );

        int glyph = _glyphs[o];
        char ch = (char)_glyphChar[glyph];
        if (blocks)
        {
            float charError = 0;
            var tmpl = _templates.AsSpan(_glyphTemplate[glyph] * N, N);
            for (int i = 0; i < N; i++)
            {
                float l = 0.299f * r[i] + 0.587f * g[i] + 0.114f * b[i];
                charError += Math.Abs(
                    l - (style.BgL + style.Sign * tmpl[i] * strongest * style.Range)
                );
            }
            if (blockError < charError / N * BlockBias)
            {
                SetBlocks(frame, o, blockCh, blockFg, blockBg, style.Background, style.DetailBelow);
                return;
            }
        }
        if (ch == ' ')
        {
            frame.Chars[o] = ' ';
            frame.Fg[o] = frame.Bg[o] = style.Background;
        }
        else
        {
            frame.Chars[o] = ch;
            frame.Fg[o] = stroke;
            frame.Bg[o] = style.Background;
        }
    }

    void AnalyzeRow(byte[] rgb, CellFrame frame, int y)
    {
        int cols = frame.Cols,
            stride = cols * SamplesX;
        Span<float> r = stackalloc float[N],
            g = stackalloc float[N],
            b = stackalloc float[N];
        float range = Math.Max(_paperL - _inkL, 1f);
        int paper = PixelArt.Pack(_paper[0], _paper[1], _paper[2]),
            ink = PixelArt.Pack(_ink[0], _ink[1], _ink[2]);
        bool dark = _darkScene;
        int background = dark ? ink : paper;
        float bgL = dark ? _inkL : _paperL,
            sign = dark ? 1f : -1f;
        float detailBelow = dark ? _medianL * 0.6f : 255f;
        var style = new RowStyle(background, detailBelow, bgL, sign, range);

        for (int x = 0; x < cols; x++)
        {
            int o = y * cols + x;
            bool nextToColour = NextToColour(x, y, cols, frame.Rows);
            int cacheAt = o * N * 3;
            bool same = _cacheValid[o] && _cacheNear[o] == nextToColour;
            for (int sy = 0; sy < SamplesY && same; sy++)
                same = Close(
                    rgb.AsSpan(((y * SamplesY + sy) * stride + x * SamplesX) * 3),
                    _cache.AsSpan(cacheAt + sy * SamplesX * 3)
                );
            if (same)
            {
                frame.Chars[o] = _cacheChar[o];
                frame.Fg[o] = _cacheFg[o];
                frame.Bg[o] = _cacheBg[o];
                continue;
            }

            for (int sy = 0; sy < SamplesY; sy++)
            for (int sx = 0; sx < SamplesX; sx++)
            {
                int p = ((y * SamplesY + sy) * stride + x * SamplesX + sx) * 3,
                    i = sy * SamplesX + sx;
                r[i] = rgb[p];
                g[i] = rgb[p + 1];
                b[i] = rgb[p + 2];
            }

            DrawCell(frame, o, r, g, b, nextToColour, style);

            for (int i = 0; i < N; i++)
            {
                _cache[cacheAt + i * 3] = (byte)r[i];
                _cache[cacheAt + i * 3 + 1] = (byte)g[i];
                _cache[cacheAt + i * 3 + 2] = (byte)b[i];
            }
            _cacheChar[o] = frame.Chars[o];
            _cacheFg[o] = frame.Fg[o];
            _cacheBg[o] = frame.Bg[o];
            _cacheNear[o] = nextToColour;
            _cacheValid[o] = true;
        }
    }

    static bool Close(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        const int count = SamplesX * 3;
        if (a.Length < Vector128<byte>.Count || b.Length < Vector128<byte>.Count)
        {
            for (int i = 0; i < count; i++)
                if (Math.Abs(a[i] - b[i]) > ReuseTolerance)
                    return false;
            return true;
        }
        var diff =
            Vector128.Max(Vector128.Create(a), Vector128.Create(b))
            - Vector128.Min(Vector128.Create(a), Vector128.Create(b));
        var outside = Vector128.GreaterThan(diff, Vector128.Create((byte)ReuseTolerance));
        return (outside.ExtractMostSignificantBits() & (1u << count) - 1) == 0;
    }

    const int PixelLevels = 12;
    const int Blocks = 4;
    const float BlockInk = 0.4f,
        BlockFit = 0.12f,
        BlockHold = 1.5f;

    void BlockColours(
        ReadOnlySpan<float> r,
        ReadOnlySpan<float> g,
        ReadOnlySpan<float> b,
        Span<float> c
    )
    {
        for (int k = 0; k < Blocks; k++)
        {
            int row = k / 2,
                col = k % 2;
            float sr = 0,
                sg = 0,
                sb = 0;
            int n = 0;
            for (int sy = row * 4; sy < row * 4 + 4; sy++)
            for (int sx = col * 2; sx < col * 2 + 2; sx++)
            {
                int i = sy * SamplesX + sx;
                sr += r[i];
                sg += g[i];
                sb += b[i];
                n++;
            }
            int snapped = Snap(sr / n, sg / n, sb / n);
            c[k * 3] = snapped >> 16 & 255;
            c[k * 3 + 1] = snapped >> 8 & 255;
            c[k * 3 + 2] = snapped & 255;
        }
    }

    (int Mask, int Fg, int Bg) BestSplit(ReadOnlySpan<float> c)
    {
        Span<float> l = stackalloc float[Blocks];
        Span<int> order = stackalloc int[Blocks];
        for (int k = 0; k < Blocks; k++)
        {
            l[k] = 0.299f * c[k * 3] + 0.587f * c[k * 3 + 1] + 0.114f * c[k * 3 + 2];
            order[k] = k;
        }
        for (int i = 1; i < Blocks; i++)
        for (int j = i; j > 0 && l[order[j]] < l[order[j - 1]]; j--)
            (order[j], order[j - 1]) = (order[j - 1], order[j]);
        float bestErr = float.MaxValue;
        int bestMask = 0,
            bestFg = 0,
            bestBg = 0;
        for (int cut = 0; cut < Blocks; cut++)
        {
            int mask = 0;
            for (int i = 0; i < cut; i++)
                mask |= 1 << order[i];
            var (err, fg, bg) = Fit(c, mask);
            if (err < bestErr)
                (bestErr, bestMask, bestFg, bestBg) = (err, mask, fg, bg);
        }
        return (bestMask, bestFg, bestBg);
    }

    (int Mask, int Fg, int Bg, float Fit) FitBlocks(
        ReadOnlySpan<float> r,
        ReadOnlySpan<float> g,
        ReadOnlySpan<float> b
    )
    {
        Span<float> c = stackalloc float[Blocks * 3];
        BlockColours(r, g, b, c);
        var (mask, fg, bg) = BestSplit(c);
        float e = 0;
        for (int row = 0; row < 2; row++)
        for (int sy = row * 4; sy < row * 4 + 4; sy++)
        for (int sx = 0; sx < SamplesX; sx++)
        {
            int k = row * 2 + sx / 2,
                i = sy * SamplesX + sx;
            int col = (mask >> k & 1) == 1 ? fg : bg;
            float dr = r[i] - (col >> 16 & 255),
                dg = g[i] - (col >> 8 & 255),
                db = b[i] - (col & 255);
            e += dr * dr + dg * dg + db * db;
        }
        return (mask, fg, bg, MathF.Sqrt(e / (3 * N)));
    }

    static void SetMask(CellFrame frame, int o, int mask, int fg, int bg)
    {
        if (mask == 0 || mask == 15)
        {
            frame.Chars[o] = ' ';
            frame.Fg[o] = frame.Bg[o] = mask == 0 ? bg : fg;
        }
        else
        {
            frame.Chars[o] = PixelArt.BlockChar(mask);
            frame.Fg[o] = fg;
            frame.Bg[o] = bg;
        }
    }

    (float Error, int Fg, int Bg) Fit(ReadOnlySpan<float> c, int mask)
    {
        Span<float> sum = stackalloc float[6];
        int nf = 0,
            nb = 0;
        for (int k = 0; k < Blocks; k++)
        {
            int at = (mask >> k & 1) == 1 ? 0 : 3;
            sum[at] += c[k * 3];
            sum[at + 1] += c[k * 3 + 1];
            sum[at + 2] += c[k * 3 + 2];
            if (at == 0)
                nf++;
            else
                nb++;
        }
        int fg = nf == 0 ? 0 : Snap(sum[0] / nf, sum[1] / nf, sum[2] / nf);
        int bg = nb == 0 ? fg : Snap(sum[3] / nb, sum[4] / nb, sum[5] / nb);
        if (nf == 0)
            fg = bg;
        return (Error(c, mask, fg, bg), fg, bg);
    }

    static float Error(ReadOnlySpan<float> c, int mask, int fg, int bg)
    {
        float e = 0;
        for (int k = 0; k < Blocks; k++)
        {
            int col = (mask >> k & 1) == 1 ? fg : bg;
            float dr = c[k * 3] - (col >> 16 & 255),
                dg = c[k * 3 + 1] - (col >> 8 & 255),
                db = c[k * 3 + 2] - (col & 255);
            e += dr * dr + dg * dg + db * db;
        }
        return e;
    }

    int Snap(float r, float g, float b)
    {
        if (PixelArt.Saturation(r, g, b) > PixelArt.MinSaturation)
            return PixelArt.Pack(r, g, b);
        float range = Math.Max(_paperL - _inkL, 1f);
        float t =
            MathF.Round(
                Math.Clamp((0.299f * r + 0.587f * g + 0.114f * b - _inkL) / range, 0f, 1f)
                    * (PixelLevels - 1)
            ) / (PixelLevels - 1);
        return PixelArt.Pack(
            _ink[0] + (_paper[0] - _ink[0]) * t,
            _ink[1] + (_paper[1] - _ink[1]) * t,
            _ink[2] + (_paper[2] - _ink[2]) * t
        );
    }

    const int StrokeLevels = 8;
    const float LevelHold = 1.2f;

    int StrokeLevel(float r, float g, float b, float bgL, float sign, float range, int cell)
    {
        if (PixelArt.Saturation(r, g, b) > 24)
            return PixelArt.Pack(r, g, b);
        float t =
            Math.Clamp(sign * (0.299f * r + 0.587f * g + 0.114f * b - bgL) / range, 0f, 1f)
            * StrokeLevels;
        int level =
            _prevLevel[cell] > 0 && MathF.Abs(t - _prevLevel[cell]) < LevelHold
                ? _prevLevel[cell]
                : Math.Max((int)MathF.Round(t), 1);
        _prevLevel[cell] = level;
        float q = (float)level / StrokeLevels;
        var from = _darkScene ? _ink : _paper;
        var to = _darkScene ? _paper : _ink;
        return PixelArt.Pack(
            from[0] + (to[0] - from[0]) * q,
            from[1] + (to[1] - from[1]) * q,
            from[2] + (to[2] - from[2]) * q
        );
    }

    static int Percentile(ReadOnlySpan<int> hist, int n, double p)
    {
        int target = (int)(n * p),
            acc = 0;
        for (int i = 0; i < 256; i++)
        {
            acc += hist[i];
            if (acc > target)
                return i;
        }
        return 255;
    }
}
