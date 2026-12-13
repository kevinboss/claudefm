using System.Diagnostics;

namespace ClaudeFm;

static class Par
{
    const double Smoothing = 0.25;
    const double UpAt = 0.7;
    const double DownAt = 0.5;

    static volatile bool _parallel;
    static long _credit;
    static double _smoothed;
    static long _start;

    /// <summary>
    /// Marks the start of one frame's analysis on the decoder's thread, when the decoded frame arrives.
    /// </summary>
    public static void Begin()
    {
        Interlocked.Exchange(ref _credit, 0);
        _start = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Ends the frame's analysis, before the frame goes into the queue, and updates the smoothed time the whole
    /// analysis would take on one core. Above 0.7 of <paramref name="intervalMs"/> the loops spread over a few cores;
    /// below 0.5 they run on the calling thread.
    /// </summary>
    public static void End(double intervalMs)
    {
        double wall = Stopwatch.GetElapsedTime(_start).TotalMilliseconds;
        double extra = Interlocked.Exchange(ref _credit, 0) * 1000.0 / Stopwatch.Frequency;
        double serial = wall + extra;
        _smoothed = _smoothed == 0 ? serial : _smoothed + Smoothing * (serial - _smoothed);
        bool before = _parallel;
        if (_parallel)
        {
            if (_smoothed < DownAt * intervalMs)
                _parallel = false;
        }
        else if (_smoothed > UpAt * intervalMs)
            _parallel = true;
        if (_parallel != before)
            Stats.ParSwitch(_parallel, _smoothed);
    }

    public static bool IsParallel => _parallel;

    public static double Smoothed => _smoothed;

    /// <summary>
    /// Runs <paramref name="body"/> for 0 to <paramref name="count"/> - 1 on the calling thread, or spread over at most
    /// min(4, cores - 1, at least 2) threads while the analysis is too slow for one core.
    /// </summary>
    public static void For(int count, Action<int> body)
    {
        if (!_parallel)
        {
            for (int i = 0; i < count; i++)
                body(i);
            return;
        }
        long begin = Stopwatch.GetTimestamp();
        long busy = 0;
        Parallel.For(0, count, Options, i =>
        {
            long t = Stopwatch.GetTimestamp();
            body(i);
            Interlocked.Add(ref busy, Stopwatch.GetTimestamp() - t);
        });
        Interlocked.Add(ref _credit, busy - (Stopwatch.GetTimestamp() - begin));
    }

    /// <summary>
    /// Splits 0 to <paramref name="count"/> - 1 into up to 16 ranges whose starts are multiples of
    /// <paramref name="align"/> and runs <paramref name="body"/> with each range's start, its end (exclusive) and its
    /// index, through <see cref="For"/>. The ranges are the same in both modes.
    /// </summary>
    /// <returns>The number of ranges.</returns>
    public static int Ranges(int count, int align, Action<int, int, int> body)
    {
        int size = Math.Max((count + MaxRanges - 1) / MaxRanges, 1);
        size = (size + align - 1) / align * align;
        int ranges = (count + size - 1) / size;
        For(ranges, k => body(k * size, Math.Min((k + 1) * size, count), k));
        return ranges;
    }

    public const int MaxRanges = 16;

    static readonly ParallelOptions Options = new()
    {
        MaxDegreeOfParallelism = Math.Max(2, Math.Min(4, Environment.ProcessorCount - 1)),
    };
}
