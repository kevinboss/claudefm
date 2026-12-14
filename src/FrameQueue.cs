using System.Diagnostics.CodeAnalysis;

namespace ClaudeFm;

public sealed class CellFrame(int cols, int rows)
{
    public int Cols { get; } = cols;
    public int Rows { get; } = rows;
    public int[] Chars { get; } = new int[cols * rows];
    public int[] Fg { get; } = new int[cols * rows];
    public int[] Bg { get; } = new int[cols * rows];
}

public sealed class VideoFrame(ViewRequest view, double pts, CellFrame cells)
{
    public ViewRequest View { get; } = view;
    public double Pts { get; } = pts;
    public CellFrame Cells { get; } = cells;
    internal CrabSprite? Sprite { get; init; }
    public (int X0, int Y0, int X1, int Y1)? CrabCells { get; init; }

    /// <summary>True when the cells carry no video noise, so the renderer sends every change of every cell.</summary>
    public bool Exact { get; init; }
    public int Halo { get; init; }
    internal byte[]? Samples { get; init; }
    internal bool[]? Drawn { get; init; }
    internal (int X, int Y, int W, int H) Crop { get; init; }
    internal (
        double CropX,
        double CropY,
        double ScaleX,
        double ScaleY,
        double OffsetX,
        double OffsetY
    ) Map { get; init; }
    internal double[]? RowOffsets { get; init; }

    /// <summary>
    /// With <see cref="VideoTarget.Measure"/>, the scene samples of the cells in <see cref="SourceBox"/>, stored row by
    /// row with 4 x 8 RGB samples per cell. <see cref="SourceBox"/> covers the drawn crab and 4 cells around it.
    /// </summary>
    internal byte[]? Source { get; init; }
    internal (int X, int Y, int W, int H) SourceBox { get; init; }
}

[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "A bounded producer/consumer queue, named like FFmpeg's own FrameQueue. Nothing outside this repository references it."
)]
public sealed class FrameQueue(int capacity, Action? onFirst = null)
{
    readonly Queue<VideoFrame> _items = new();
    readonly object _lock = new();

    public int Count
    {
        get
        {
            lock (_lock)
                return _items.Count;
        }
    }

    /// <summary>
    /// Adds a frame. When the queue is full it waits, and drops the frame if <paramref name="ct"/> is cancelled first.
    /// </summary>
    /// <param name="frame">The frame to add.</param>
    /// <param name="dropOldest">Discard the oldest frame instead of waiting when full.</param>
    /// <param name="ct">Cancels the wait.</param>
    public void Add(VideoFrame frame, bool dropOldest, CancellationToken ct)
    {
        lock (_lock)
        {
            while (_items.Count >= capacity)
            {
                if (dropOldest)
                {
                    _items.Dequeue();
                    continue;
                }
                if (ct.IsCancellationRequested)
                    return;
                Monitor.Wait(_lock, 50);
            }
            _items.Enqueue(frame);
            if (_items.Count == 1)
                onFirst?.Invoke();
        }
    }

    /// <summary>Returns the oldest frame without removing it. False when the queue is empty.</summary>
    public bool TryPeek(out VideoFrame? frame)
    {
        lock (_lock)
            return _items.TryPeek(out frame);
    }

    /// <summary>Removes and returns the oldest frame. False when the queue is empty.</summary>
    public bool TryTake(out VideoFrame? frame)
    {
        lock (_lock)
        {
            var ok = _items.TryDequeue(out frame);
            if (ok)
                Monitor.PulseAll(_lock);
            return ok;
        }
    }

    public void Clear()
    {
        lock (_lock)
        {
            _items.Clear();
            Monitor.PulseAll(_lock);
        }
    }
}
