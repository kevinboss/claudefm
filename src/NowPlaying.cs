using System.Text;
using System.Text.Json;

namespace ClaudeFm;

public sealed class NowPlaying
{
    public const int RegionX = 1360,
        RegionY = 28,
        RegionW = 520,
        RegionH = 82;
    public const int BoxX = 1376,
        BoxY = 38,
        BoxW = 486,
        BoxH = 62;
    const double Pitch = 14.547;
    const int BandTop = 23,
        BandH = 32;
    const int WinLeft = 72,
        WinRight = 486;
    const int TemplateW = 10,
        TemplateH = 18,
        N = TemplateW * TemplateH;

    const int MinVotes = 2;
    const double BadFit = 3.0;
    const int MinOverlap = 10;
    const double SameShare = 0.85;
    const double PhaseStep = 0.25;

    readonly float[] _templates;
    readonly char[] _chars;

    readonly List<Dictionary<char, int>> _text = new();
    int _lastStart,
        _absent,
        _unchanged;
    (string Text, double Score) _previous = ("", double.MaxValue);
    volatile string? _title;

    bool _checking;
    int _mismatches;

    const int MaxSeen = 64;
    const int MaxProfileShift = 8;
    const float SameProfile = 1.0f;
    readonly List<float[]> _seen = new();
    int _nextSeen;

    public const double Interval = 1.0;

    public string? Title => _title;

    public NowPlaying()
    {
        using var s = typeof(NowPlaying).Assembly.GetManifestResourceStream("ClaudeFm.ticker.json")
            ?? throw new InvalidOperationException("ticker templates missing");
        var doc = JsonDocument.Parse(s).RootElement;
        if (
            doc.GetProperty("width").GetInt32() != TemplateW
            || doc.GetProperty("height").GetInt32() != TemplateH
        )
            throw new InvalidOperationException("ticker template size changed");
        var list = doc.GetProperty("templates").EnumerateArray().ToList();
        _chars = new char[list.Count + 1];
        _templates = new float[(list.Count + 1) * N];
        for (int t = 0; t < list.Count; t++)
        {
            _chars[t] = list[t].GetProperty("char").GetString()![0];
            int i = 0;
            foreach (var v in list[t].GetProperty("cov").EnumerateArray())
                _templates[t * N + i++] = v.GetSingle();
        }
        _chars[list.Count] = ' ';
    }

    /// <summary>True when the dark panel is in the region (grey levels, RegionW x RegionH).</summary>
    public static bool PanelVisible(byte[] gray)
    {
        long sum = 0;
        int n = 0;
        foreach (int y in (ReadOnlySpan<int>)[14, 18, 64, 68])
            for (int x = 30; x < 480; x += 5)
            {
                sum += gray[y * RegionW + x];
                n++;
            }
        return sum / Math.Max(n, 1) < 50;
    }

    /// <summary>
    /// Takes one reading of the region (grey levels, RegionW x RegionH, 1080p scale);
    /// <paramref name="visible"/> is <see cref="PanelVisible"/> for it. Once the title is known, a reading whose
    /// column profile matches one seen while the title was confirmed is skipped without reading the characters.
    /// </summary>
    public void Update(byte[] gray, bool visible)
    {
        if (!visible)
        {
            if (++_absent > 3)
                Reset(clearTitle: true);
            return;
        }
        _absent = 0;
        Normalise(gray);

        float[]? profile = null;
        if (_checking)
        {
            profile = Profile();
            if (Seen(profile))
                return;
        }
        var (reading, score) = Search();
        if (score <= BadFit)
        {
            if (_checking)
                Check(reading);
            else
            {
                Join(reading);
                FindTitle(reading, score);
            }
        }
        if (profile != null && _checking && _mismatches == 0)
            Remember(profile);
    }

    float[] Profile()
    {
        var profile = new float[WinRight - WinLeft];
        for (int y = BandTop; y < BandTop + BandH; y++)
        for (int x = 0; x < profile.Length; x++)
            profile[x] += _level[y * RegionW + WinLeft + x];
        return profile;
    }

    bool Seen(float[] profile)
    {
        int n = profile.Length - 2 * MaxProfileShift;
        foreach (var seen in _seen)
            for (int shift = -MaxProfileShift; shift <= MaxProfileShift; shift++)
            {
                var a = profile.AsSpan(MaxProfileShift, n);
                var b = seen.AsSpan(MaxProfileShift + shift, n);
                float sum = 0;
                for (int i = 0; i < n; i++)
                    sum += Math.Abs(a[i] - b[i]);
                if (sum < SameProfile * n)
                    return true;
            }
        return false;
    }

    void Remember(float[] profile)
    {
        if (_seen.Count < MaxSeen)
            _seen.Add(profile);
        else
            _seen[_nextSeen] = profile;
        _nextSeen = (_nextSeen + 1) % MaxSeen;
    }

    void Join(string reading)
    {
        int overlap = Math.Min(MinOverlap, reading.Count(c => c != ' '));
        if (overlap == 0)
            return;
        int bestStart = -1;
        double bestShare = 0;
        for (int d = _lastStart; d <= _text.Count - overlap; d++)
        {
            int compared = 0,
                same = 0;
            for (int i = 0; i < reading.Length && d + i < _text.Count; i++)
            {
                char a = Top(_text[d + i]).Char,
                    b = reading[i];
                if (a == ' ' && b == ' ')
                    continue;
                compared++;
                if (a == b)
                    same++;
            }
            if (compared < overlap)
                continue;
            double share = (double)same / compared;
            if (share > bestShare + 1e-9)
            {
                bestShare = share;
                bestStart = d;
            }
        }
        if (bestStart < 0 || bestShare < SameShare)
        {
            _text.Clear();
            bestStart = 0;
        }
        _unchanged = bestStart == _lastStart && _text.Count > 0 ? _unchanged + 1 : 0;
        _lastStart = bestStart;
        for (int i = 0; i < reading.Length; i++)
        {
            if (bestStart + i == _text.Count)
                _text.Add(new Dictionary<char, int>());
            var v = _text[bestStart + i];
            v[reading[i]] = v.GetValueOrDefault(reading[i]) + 1;
        }
        if (_text.Count > 400)
            Reset(clearTitle: false);
    }

    void Reset(bool clearTitle)
    {
        _text.Clear();
        _seen.Clear();
        _nextSeen = 0;
        _lastStart = _unchanged = 0;
        if (clearTitle)
        {
            _title = null;
            _checking = false;
        }
    }

    (string Text, double Score) Search()
    {
        double bestPhase = 0,
            bestScore = double.MaxValue;
        for (double phase = 0; phase < Pitch; phase += PhaseStep)
        {
            var (_, score) = Read(phase, every: 3);
            if (score < bestScore)
            {
                bestScore = score;
                bestPhase = phase;
            }
        }
        return Read(bestPhase, every: 1);
    }

    void Check(string reading)
    {
        if (_title == null)
            return;
        string seen = reading.Replace(" ", ""),
            title = _title.Replace(" ", "");
        if (seen.Length < 5)
            return;
        int best = 0;
        for (int o = 0; o < title.Length; o++)
        {
            int same = 0;
            for (int i = 0; i < seen.Length; i++)
                if (title[(o + i) % title.Length] == seen[i])
                    same++;
            best = Math.Max(best, same);
        }
        _mismatches = best >= seen.Length * 0.7 ? 0 : _mismatches + 1;
        if (_mismatches < 3)
            return;
        _checking = false;
        _mismatches = 0;
        Reset(clearTitle: false);
    }

    (string Text, double Score) Read(double phase, int every)
    {
        var sb = new StringBuilder();
        Span<float> cell = stackalloc float[N];
        double total = 0;
        int cells = 0;
        int index = 0;
        for (double x = WinLeft + phase; x + Pitch <= WinRight; x += Pitch)
        {
            if (index++ % every != 0)
                continue;
            Sample(x, cell);
            int best = 0;
            float bestD = float.MaxValue;
            for (int t = 0; t < _chars.Length; t++)
            {
                float d = Distance(cell, _templates.AsSpan(t * N, N));
                if (d < bestD)
                {
                    bestD = d;
                    best = t;
                }
            }
            sb.Append(_chars[best]);
            total += bestD;
            cells++;
        }
        return (sb.ToString(), cells == 0 ? double.MaxValue : total / cells);
    }

    static float Distance(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        var acc = System.Numerics.Vector<float>.Zero;
        int w = System.Numerics.Vector<float>.Count,
            i = 0;
        for (; i <= a.Length - w; i += w)
        {
            var e =
                new System.Numerics.Vector<float>(a[i..])
                - new System.Numerics.Vector<float>(b[i..]);
            acc += e * e;
        }
        float d = System.Numerics.Vector.Sum(acc);
        for (; i < a.Length; i++)
        {
            float e = a[i] - b[i];
            d += e * e;
        }
        return d;
    }

    void Sample(double x0, Span<float> cell)
    {
        double gw = Pitch / TemplateW,
            gh = (double)BandH / TemplateH;
        for (int ty = 0; ty < TemplateH; ty++)
        for (int tx = 0; tx < TemplateW; tx++)
        {
            float sum = 0;
            for (int sy = 0; sy < 2; sy++)
            for (int sx = 0; sx < 2; sx++)
            {
                double px = x0 + (tx + (sx + 0.5) / 2) * gw - 0.5;
                double py = BandTop + (ty + (sy + 0.5) / 2) * gh - 0.5;
                int ix = (int)Math.Floor(px),
                    iy = (int)Math.Floor(py);
                float fx = (float)(px - ix),
                    fy = (float)(py - iy);
                sum +=
                    Level(ix, iy) * (1 - fx) * (1 - fy)
                    + Level(ix + 1, iy) * fx * (1 - fy)
                    + Level(ix, iy + 1) * (1 - fx) * fy
                    + Level(ix + 1, iy + 1) * fx * fy;
            }
            cell[ty * TemplateW + tx] = sum / 4;
        }
    }

    float Level(int x, int y) =>
        _level[Math.Clamp(y, 0, RegionH - 1) * RegionW + Math.Clamp(x, 0, RegionW - 1)];

    readonly float[] _level = new float[RegionW * RegionH];

    void Normalise(byte[] gray)
    {
        for (int i = 0; i < _level.Length; i++)
            _level[i] = Math.Clamp((gray[i] - 50) / 150f, 0f, 1f);
    }

    static (char Char, int Votes) Top(Dictionary<char, int> v)
    {
        char c = ' ';
        int n = 0;
        foreach (var (k, count) in v)
            if (count > n)
            {
                n = count;
                c = k;
            }
        return (c, n);
    }

    void FindTitle(string reading, double score)
    {
        var (previous, previousScore) = _previous;
        _previous = (reading, score);
        if (_unchanged >= 1 && reading.EndsWith("  ") && reading.Trim().Length > 0)
        {
            _title = Collapse(score <= previousScore ? reading : previous);
            _checking = true;
            return;
        }
        int len = _text.Count;
        if (len < 24)
            return;
        var seq = new char[len];
        for (int i = 0; i < len; i++)
            seq[i] = Top(_text[i]) is { Votes: >= MinVotes } t ? t.Char : '\0';

        for (int period = 8; period <= len - MinOverlap; period++)
        {
            int compared = 0,
                same = 0;
            for (int i = 0; i + period < len; i++)
            {
                char a = seq[i],
                    b = seq[i + period];
                if (a == '\0' || b == '\0' || a == ' ' && b == ' ')
                    continue;
                compared++;
                if (a == b)
                    same++;
            }
            if (compared < MinOverlap || same < compared * 0.9)
                continue;

            var chars = new char[period];
            for (int r = 0; r < period; r++)
            {
                var merged = new Dictionary<char, int>();
                for (int k = r; k < len; k += period)
                    foreach (var (c, n) in _text[k])
                        merged[c] = merged.GetValueOrDefault(c) + n;
                chars[r] = merged.Count == 0 ? ' ' : Top(merged).Char;
            }

            int bestStart = 0,
                bestRun = -1;
            for (int s = 0; s < period; s++)
            {
                int run = 0;
                while (run < period && chars[(s + run) % period] == ' ')
                    run++;
                if (run > bestRun)
                {
                    bestRun = run;
                    bestStart = (s + run) % period;
                }
            }
            var title = new StringBuilder();
            for (int i = 0; i < period; i++)
                title.Append(chars[(bestStart + i) % period]);
            var result = Collapse(title.ToString());
            if (result.Length >= 3)
            {
                _title = result;
                _checking = true;
            }
            return;
        }
    }

    static string Collapse(string s) =>
        System.Text.RegularExpressions.Regex.Replace(
            string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries)),
            @"(?<=\p{L})0|0(?=\p{L})",
            "O",
            System.Text.RegularExpressions.RegexOptions.None,
            TimeSpan.FromSeconds(1)
        );
}
