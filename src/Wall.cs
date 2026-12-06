using System.Diagnostics;

namespace ClaudeFm;

enum Layer { Wall, Video }

sealed class Wall(int[] chars, Random rng)
{
    const double ShimmerShare = 0.02;
    static readonly float[] Levels = [0.3f, 0.45f, 0.6f, 0.75f, 0.9f];
    static readonly HashSet<int> Hatching = ['/', '\\', '<', '>', 'X', '≡', '=', '-', '■', '#', '▒'];

    readonly int[] _chars = chars.Where(Hatching.Contains).ToArray();
    int[] _level = [];
    int _low, _high;

    public CellFrame Cells { get; private set; } = new(0, 0);

    /// <summary>
    /// Fills a new wall of <paramref name="cols"/> x <paramref name="rows"/> cells with random hatching characters
    /// on <paramref name="background"/>, each in a random level between the colours <paramref name="low"/> and
    /// <paramref name="high"/>.
    /// </summary>
    public void Reset(int cols, int rows, int background, int low, int high)
    {
        (_low, _high) = (low, high);
        Cells = new CellFrame(cols, rows);
        _level = new int[cols * rows];
        Array.Fill(Cells.Bg, background);
        for (int i = 0; i < _level.Length; i++)
        {
            Cells.Chars[i] = _chars[rng.Next(_chars.Length)];
            SetLevel(i, rng.Next(Levels.Length));
        }
    }

    /// <summary>Gives a few percent of the cells, picked at random, another character or another grey level.</summary>
    public void Step()
    {
        int cells = _level.Length;
        if (cells == 0) return;
        int count = Math.Max((int)Math.Round(cells * ShimmerShare), 1);
        for (int k = 0; k < count; k++)
        {
            int i = rng.Next(cells);
            if (rng.Next(2) == 0) Cells.Chars[i] = _chars[rng.Next(_chars.Length)];
            else SetLevel(i, (_level[i] + 1 + rng.Next(Levels.Length - 1)) % Levels.Length);
        }
    }

    void SetLevel(int i, int level)
    {
        _level[i] = level;
        Cells.Fg[i] = Mix(_low, _high, Levels[level]);
    }

    internal static int Mix(int a, int b, float t)
    {
        int Channel(int shift) => (int)Math.Round((a >> shift & 255) + ((b >> shift & 255) - (a >> shift & 255)) * t);
        return Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }
}

sealed class Dissolve
{
    readonly float[] _at;

    /// <summary>Gives each of <paramref name="cells"/> cells a random switch time within <paramref name="seconds"/>.</summary>
    public Dissolve(int cells, double seconds, Random rng)
    {
        _at = new float[cells];
        for (int i = 0; i < cells; i++) _at[i] = (float)(rng.NextDouble() * seconds);
        Seconds = seconds;
    }

    public double Seconds { get; }

    /// <summary>
    /// Writes into <paramref name="output"/> the cells of <paramref name="to"/> whose switch time has passed at
    /// <paramref name="elapsed"/> seconds and the cells of <paramref name="from"/> for the rest. All three must
    /// have the size given to the constructor. Returns true once every cell has switched.
    /// </summary>
    public bool Compose(CellFrame from, CellFrame to, double elapsed, CellFrame output)
    {
        for (int i = 0; i < _at.Length; i++)
        {
            var src = elapsed >= _at[i] ? to : from;
            output.Chars[i] = src.Chars[i];
            output.Fg[i] = src.Fg[i];
            output.Bg[i] = src.Bg[i];
        }
        return elapsed >= Seconds;
    }
}

sealed class Stage
{
    const double WallFps = 15, IntoWall = 0.4, OutOfWall = 0.75;
    const int DefaultPaper = 0xE4E2DC, DefaultInk = 0x3A3A3A;
    const int MinContrast = 60;

    readonly TerminalRenderer _screen;
    readonly Random _rng = new();
    readonly Wall _wall;
    readonly HashSet<int> _scene;
    readonly CellFrame?[] _content = new CellFrame?[2];
    readonly bool[] _fresh = new bool[2];
    readonly Stopwatch _clock = Stopwatch.StartNew();
    Layer _shown = Layer.Wall, _from;
    Dissolve? _dissolve;
    double _dissolveStart, _nextTick;
    bool _dirty;
    ViewRequest? _view;
    CellFrame _composed = new(0, 0);

    /// <summary>Creates a stage that draws on <paramref name="screen"/> and builds its walls from <paramref name="chars"/>.</summary>
    public Stage(TerminalRenderer screen, int[] chars)
    {
        _screen = screen;
        _scene = [.. chars];
        _wall = new Wall(chars, _rng);
    }

    public bool Paused { get; set; }

    /// <summary>Sets the newest picture of <paramref name="layer"/> and marks the layer ready to be shown.</summary>
    public void Offer(Layer layer, CellFrame cells)
    {
        _content[(int)layer] = cells;
        _fresh[(int)layer] = true;
        if (layer == _shown) _dirty = true;
    }

    /// <summary>True when a picture of <paramref name="layer"/> was offered while the layer was wanted and has the current size.</summary>
    public bool Has(Layer layer) => _fresh[(int)layer] && Content(layer) != null;

    /// <summary>
    /// Moves the picture area one step towards <paramref name="want"/> at the size of <paramref name="view"/> and draws
    /// what changed. The video shows once a frame was offered for it while it was wanted; until then the wall, in the
    /// scene's colours, stands in. Every change between the two is a dissolve. A change of size starts over with the
    /// wall at the new size, without a transition, and dissolves into the first picture of the new size. Returns the
    /// milliseconds until the next step is due, or infinity when nothing is pending.
    /// </summary>
    public double Show(Layer want, ViewRequest view)
    {
        double now = _clock.Elapsed.TotalSeconds;
        for (int l = 0; l < _fresh.Length; l++)
            if (l != (int)want) _fresh[l] = false;

        if (view != _view)
        {
            _view = view;
            _composed = new CellFrame(view.Cols, view.Rows);
            (_shown, _dissolve) = (Layer.Wall, null);
            ResetWall();
            _nextTick = now;
        }

        if (_dissolve == null)
        {
            if (_shown == Layer.Wall && want != Layer.Wall && Has(want)) Start(_shown, want, OutOfWall, now);
            else if (_shown != Layer.Wall && _shown != want) Start(_shown, Layer.Wall, IntoWall, now);
        }

        if (_dissolve != null || _shown == Layer.Wall)
        {
            if (now < _nextTick) return (_nextTick - now) * 1000;
            _nextTick += 1 / WallFps;
            if (_nextTick < now) _nextTick = now + 1 / WallFps;
            if (_dissolve == null)
            {
                if (!Paused) _wall.Step();
                Draw(_wall.Cells);
                return (_nextTick - now) * 1000;
            }
            _wall.Step();
            var from = Content(_from);
            var to = Content(_shown);
            if (from == null || to == null)
            {
                _dissolve = null;
                if (to != null) Draw(to);
                return double.PositiveInfinity;
            }
            if (_dissolve.Compose(from, to, now - _dissolveStart, _composed))
            {
                _dissolve = null;
                _dirty = false;
            }
            Draw(_composed);
            return _dissolve == null && _shown != Layer.Wall ? double.PositiveInfinity : (_nextTick - now) * 1000;
        }

        if (_dirty && Content(_shown) is { } cells)
        {
            _dirty = false;
            Draw(cells);
        }
        else _screen.DrawBarIfChanged();
        return double.PositiveInfinity;
    }

    CellFrame? Content(Layer layer) =>
        layer == Layer.Wall ? _wall.Cells
        : _content[(int)layer] is { } c && _view != null && c.Cols == _view.Cols && c.Rows == _view.Rows ? c : null;

    void Start(Layer from, Layer to, double seconds, double now)
    {
        if (to == Layer.Wall) ResetWall();
        (_from, _shown) = (from, to);
        _dissolve = new Dissolve(_composed.Chars.Length, seconds, _rng);
        _dissolveStart = now;
        _nextTick = now;
    }

    void Draw(CellFrame cells) => _screen.Draw(new VideoFrame(_view!, double.NaN, cells));

    void ResetWall()
    {
        var (paper, ink) = _content[(int)Layer.Video] is { } scene ? Palette(scene) : (DefaultPaper, DefaultInk);
        _wall.Reset(_view!.Cols, _view.Rows, paper, paper, ink);
    }

    (int Paper, int Ink) Palette(CellFrame scene)
    {
        var counts = new Dictionary<int, int>();
        for (int i = 0; i < scene.Chars.Length; i++)
            if (scene.Bg[i] >= 0 && _scene.Contains(scene.Chars[i]))
                counts[scene.Bg[i]] = counts.GetValueOrDefault(scene.Bg[i]) + 1;
        if (counts.Count == 0) return (DefaultPaper, DefaultInk);
        int paper = counts.MaxBy(kv => kv.Value).Key;
        float paperL = Luma(paper);
        var contrast = new List<(float D, int Fg)>();
        for (int i = 0; i < scene.Chars.Length; i++)
            if (scene.Chars[i] != ' ' && scene.Bg[i] == paper && scene.Fg[i] >= 0 && _scene.Contains(scene.Chars[i]))
                contrast.Add((Math.Abs(Luma(scene.Fg[i]) - paperL), scene.Fg[i]));
        int ink;
        if (contrast.Count == 0) ink = paperL > 128 ? DefaultInk : DefaultPaper;
        else
        {
            contrast.Sort((a, b) => a.D.CompareTo(b.D));
            ink = contrast[(int)(contrast.Count * 0.8)].Fg;
        }
        if (Math.Abs(Luma(ink) - paperL) < MinContrast) ink = paperL > 128 ? DefaultInk : DefaultPaper;
        return (paper, ink);
    }

    static float Luma(int c) => 0.299f * ((c >> 16) & 255) + 0.587f * ((c >> 8) & 255) + 0.114f * (c & 255);
}
