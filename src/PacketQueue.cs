using System.Diagnostics.CodeAnalysis;
using FFmpeg.AutoGen;

namespace ClaudeFm;

[SuppressMessage(
    "Naming",
    "CA1711:Identifiers should not have incorrect suffix",
    Justification = "A bounded producer/consumer queue, named like FFmpeg's own PacketQueue. Nothing outside this repository references it."
)]
public sealed unsafe class PacketQueue(double seconds, int maxPackets)
{
    readonly Queue<(IntPtr Packet, double Time)> _items = new();
    readonly object _lock = new();
    double _newest;
    int _end;
    bool _closed;

    /// <summary>Seconds of stream time between the oldest and the newest queued packet.</summary>
    public double Span
    {
        get
        {
            lock (_lock)
                return SpanLocked();
        }
    }

    double SpanLocked()
    {
        if (_items.Count < 2)
            return 0;
        double span = _newest - _items.Peek().Time;
        return double.IsNaN(span) ? 0 : span;
    }

    /// <summary>
    /// Takes over the data of <paramref name="packet"/>, whose stream time is <paramref name="time"/> seconds, and
    /// queues it. Waits while the queue spans the given seconds or holds the given number of packets. Returns false,
    /// and drops the data, once the queue is closed.
    /// </summary>
    public bool Add(AVPacket* packet, double time)
    {
        lock (_lock)
        {
            while (
                !_closed
                && _items.Count > 0
                && (SpanLocked() >= seconds || _items.Count >= maxPackets)
            )
                Monitor.Wait(_lock);
            if (_closed)
            {
                ffmpeg.av_packet_unref(packet);
                return false;
            }
            var copy = ffmpeg.av_packet_alloc();
            ffmpeg.av_packet_move_ref(copy, packet);
            _items.Enqueue(((IntPtr)copy, time));
            _newest = time;
            Monitor.PulseAll(_lock);
            return true;
        }
    }

    /// <summary>Marks the end of the input with the negative FFmpeg code of the read that ended it.</summary>
    public void End(int code)
    {
        lock (_lock)
        {
            _end = code;
            Monitor.PulseAll(_lock);
        }
    }

    /// <summary>
    /// Moves the oldest packet into <paramref name="packet"/> and returns 0. Waits while the queue is empty, returns
    /// the code given to <see cref="End"/> once every packet before it is taken, and <c>AVERROR_EXIT</c> when the queue
    /// is closed or <paramref name="ct"/> is cancelled.
    /// </summary>
    public int Take(AVPacket* packet, CancellationToken ct)
    {
        lock (_lock)
        {
            while (_items.Count == 0 && _end == 0 && !_closed && !ct.IsCancellationRequested)
                Monitor.Wait(_lock, 50);
            if (_closed || ct.IsCancellationRequested)
                return ffmpeg.AVERROR_EXIT;
            if (_items.Count == 0)
                return _end;
            var item = (AVPacket*)_items.Dequeue().Packet;
            ffmpeg.av_packet_move_ref(packet, item);
            ffmpeg.av_packet_free(&item);
            Monitor.PulseAll(_lock);
            return 0;
        }
    }

    /// <summary>Frees the queued packets, wakes every wait and refuses packets from now on.</summary>
    public void Close()
    {
        lock (_lock)
        {
            _closed = true;
            while (_items.Count > 0)
            {
                var item = (AVPacket*)_items.Dequeue().Packet;
                ffmpeg.av_packet_free(&item);
            }
            Monitor.PulseAll(_lock);
        }
    }
}
