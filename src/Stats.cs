using System.Diagnostics;
using System.Globalization;

namespace ClaudeFm;

static class Stats
{
    const double OverlaySeconds = 5;
    const string Header =
        "# A,wall,pts,decode_ms,total_ms,crab_ms,scene_ms,scroll_ms,rest_ms,add_ms,parallel,smoothed_ms,queue,skipped,read_ahead_s\n"
        + "# D,wall,pts,clock,audio_clock,due,late_ms,build_ms,write_ms,bytes,cells,wait_ms\n"
        + "# E,wall,kind,a,b   kind par: a=parallel(0/1) b=smoothed_ms; kind size: a=cols b=rows; kind rate: a=analysed fps b=smoothed wall ms; kind software: a=failed transfers b=failed sends\n"
        + "# S,wall,gen0,gen1,gen2,pause_ms,title_ms,cpu_ms,drawn,analysed,underruns,audio_queued_s\n"
        + "# wall is seconds since start; times are wall ms unless noted; due and late_ms: stream time and due-pts in ms\n";

    static readonly Stopwatch Clock = Stopwatch.StartNew();
    static readonly object Lock = new();
    static readonly Queue<(double At, double Ms, int Skipped)> Analysed = new();
    static readonly Queue<(double At, double Ms)> Drawn = new();
    static readonly Process Self = Process.GetCurrentProcess();

    static StreamWriter? _file;
    static int _skipped,
        _underruns,
        _analysedCount,
        _drawnCount;
    static long _titleTicks;
    static double _lastTick;
    static int _gen0,
        _gen1,
        _gen2;
    static TimeSpan _pause,
        _cpu;
    static volatile string _overlay = "";
    static volatile bool _parallel;

    /// <summary>Seconds since the program started.</summary>
    public static double Now => Clock.Elapsed.TotalSeconds;

    /// <summary>Converts Stopwatch ticks to milliseconds.</summary>
    public static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>The overlay text for the bar, refreshed once a second.</summary>
    public static string Overlay => _overlay;

    /// <summary>Opens the CSV file and writes its header.</summary>
    public static void Open(string path)
    {
        _file = new StreamWriter(path, false, new System.Text.UTF8Encoding(false), 1 << 20);
        _file.Write(Header);
        (_gen0, _gen1, _gen2) = (
            GC.CollectionCount(0),
            GC.CollectionCount(1),
            GC.CollectionCount(2)
        );
        (_pause, _cpu) = (GC.GetTotalPauseDuration(), Self.TotalProcessorTime);
    }

    static void Line(FormattableString text)
    {
        if (Volatile.Read(ref _file) == null)
            return;
        var line = text.ToString(CultureInfo.InvariantCulture);
        lock (Lock)
            _file?.WriteLine(line);
    }

    /// <summary>Counts a frame the decoder dropped for being late.</summary>
    public static void Skip() => Interlocked.Increment(ref _skipped);

    /// <summary>Counts one time the audio feeder found its queue empty.</summary>
    public static void Underrun() => Interlocked.Increment(ref _underruns);

    /// <summary>Adds time spent reading the now-playing title.</summary>
    public static void Title(long ticks) => Interlocked.Add(ref _titleTicks, ticks);

    /// <summary>Records one analysed frame and the seconds of packets read ahead of the decoder.</summary>
    public static void Analysis(
        double pts,
        double decode,
        double total,
        double crab,
        double scene,
        double scroll,
        double add,
        int queue,
        double readAhead
    )
    {
        int skipped = Interlocked.Exchange(ref _skipped, 0);
        double wall = Now;
        double smoothed = Par.Smoothed;
        _parallel = Par.IsParallel;
        lock (Lock)
        {
            Analysed.Enqueue((wall, total, skipped));
            _analysedCount++;
        }
        Line(
            $"A,{wall:F4},{pts:F3},{decode:F2},{total:F2},{crab:F2},{scene:F2},{scroll:F2},{total - crab - scene - scroll:F2},{add:F2},{(_parallel ? 1 : 0)},{smoothed:F2},{queue},{skipped},{readAhead:F2}"
        );
    }

    /// <summary>Records one drawn frame.</summary>
    public static void Draw(
        double pts,
        double clock,
        double audioClock,
        double due,
        double build,
        double write,
        long bytes,
        int cells,
        double wait
    )
    {
        double wall = Now;
        lock (Lock)
        {
            Drawn.Enqueue((wall, write));
            _drawnCount++;
        }
        Line(
            $"D,{wall:F4},{pts:F3},{clock:F3},{audioClock:F3},{due:F3},{(due - pts) * 1000:F1},{build:F2},{write:F2},{bytes},{cells},{wait:F2}"
        );
    }

    /// <summary>Records an event of the given kind with two values.</summary>
    public static void Event(string kind, double a, double b) =>
        Line($"E,{Now:F4},{kind},{a:F2},{b:F2}");

    /// <summary>Records a change of the Par mode.</summary>
    public static void ParSwitch(bool parallel, double smoothed)
    {
        _parallel = parallel;
        Event("par", parallel ? 1 : 0, smoothed);
    }

    /// <summary>
    /// Once a second: with a file open, writes the summary line with the seconds of audio queued ahead of the device,
    /// <paramref name="audioQueued"/>, and flushes the file; with <paramref name="overlay"/>, refreshes the overlay
    /// text. Reads the process CPU time and the GC counters only with a file open.
    /// </summary>
    public static void Tick(double audioQueued, bool overlay)
    {
        double wall = Now;
        if (wall - _lastTick < 1)
            return;
        _lastTick = wall;
        double title = Ms(Interlocked.Exchange(ref _titleTicks, 0));
        int under = Interlocked.Exchange(ref _underruns, 0);
        int drawn,
            analysed;
        string? text = null;
        bool logging;
        lock (Lock)
        {
            logging = _file != null;
            (drawn, analysed) = (_drawnCount, _analysedCount);
            (_drawnCount, _analysedCount) = (0, 0);
            while (Analysed.Count > 0 && wall - Analysed.Peek().At > OverlaySeconds)
                Analysed.Dequeue();
            while (Drawn.Count > 0 && wall - Drawn.Peek().At > OverlaySeconds)
                Drawn.Dequeue();
            if (overlay)
                text = OverlayText(wall);
        }
        if (text != null)
            _overlay = text;
        if (!logging)
            return;
        int g0 = GC.CollectionCount(0),
            g1 = GC.CollectionCount(1),
            g2 = GC.CollectionCount(2);
        var pause = GC.GetTotalPauseDuration();
        Self.Refresh();
        var cpu = Self.TotalProcessorTime;
        Line(
            $"S,{wall:F3},{g0 - _gen0},{g1 - _gen1},{g2 - _gen2},{(pause - _pause).TotalMilliseconds:F2},{title:F2},{(cpu - _cpu).TotalMilliseconds:F1},{drawn},{analysed},{under},{audioQueued:F2}"
        );
        (_gen0, _gen1, _gen2, _pause, _cpu) = (g0, g1, g2, pause, cpu);
        lock (Lock)
            _file?.Flush();
    }

    static string OverlayText(double wall)
    {
        double window = Math.Min(wall, OverlaySeconds);
        int skipped = 0;
        double aSum = 0,
            aMax = 0,
            wSum = 0,
            wMax = 0;
        foreach (var a in Analysed)
        {
            skipped += a.Skipped;
            aSum += a.Ms;
            aMax = Math.Max(aMax, a.Ms);
        }
        foreach (var w in Drawn)
        {
            wSum += w.Ms;
            wMax = Math.Max(wMax, w.Ms);
        }
        return string.Create(
            CultureInfo.InvariantCulture,
            $" {Drawn.Count / window:F1}fps skip {skipped} | an {Analysed.Count / window:F1}fps {aSum / Math.Max(Analysed.Count, 1):F0}/{aMax:F0}ms | wr {wSum / Math.Max(Drawn.Count, 1):F1}/{wMax:F1}ms | par {(_parallel ? "on" : "off")} "
        );
    }

    /// <summary>Flushes and closes the file.</summary>
    public static void Close()
    {
        lock (Lock)
        {
            _file?.Dispose();
            _file = null;
        }
    }
}
