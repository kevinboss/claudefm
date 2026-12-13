using System.Buffers;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ClaudeFm;

public abstract class AudioOutput : IDisposable
{
    public const int SampleRate = 48000;
    public const int Channels = 2;
    public const int BytesPerFrame = Channels * 2;

    double _endPts = double.NaN;
    long _written;
    readonly Lock _clockLock = new();

    readonly object _queueLock = new();
    readonly Queue<(byte[] Buffer, int Length, double Pts, int Generation)> _queue = new();
    double _queuedSeconds,
        _reserveSeconds;
    int _generation;
    bool _stopping,
        _writing,
        _reopening,
        _finishing;
    IOException? _failure;
    Thread? _feeder;

    volatile float _volume = 0.8f;
    volatile bool _muted;

    public float Volume
    {
        get => _volume;
        set => _volume = value;
    }
    public bool Muted
    {
        get => _muted;
        set => _muted = value;
    }

    /// <summary>Seconds of audio waiting in the queue ahead of the device.</summary>
    public double QueuedSeconds
    {
        get
        {
            lock (_queueLock)
                return _queuedSeconds;
        }
    }

    /// <summary>The error that stopped the device, or null while it works.</summary>
    public IOException? Failure
    {
        get
        {
            lock (_queueLock)
                return _failure;
        }
    }

    /// <summary>True when no audio waits in the queue and the device has played what it was given.</summary>
    public bool Drained
    {
        get
        {
            lock (_queueLock)
                if (_queue.Count > 0 || _writing || _finishing)
                    return false;
            long written;
            lock (_clockLock)
                written = _written;
            return written == 0 || LatencySeconds(written) < DrainedSeconds;
        }
    }

    const double DrainedSeconds = 0.02;

    public double Clock
    {
        get
        {
            double end;
            long written;
            lock (_clockLock)
                (end, written) = (_endPts, _written);
            return double.IsNaN(end) ? double.NaN : end - LatencySeconds(written);
        }
    }

    /// <summary>Creates the output for this OS, waveOut on Windows and PulseAudio elsewhere, and starts the thread that hands queued audio to it.</summary>
    public static AudioOutput Create()
    {
        AudioOutput output = OperatingSystem.IsWindows()
            ? new WinMmAudioOutput()
            : new PulseAudioOutput();
        output._feeder = new Thread(output.Feed) { IsBackground = true, Name = "audio out" };
        output._feeder.Start();
        return output;
    }

    /// <summary>
    /// Queues <paramref name="pcm"/> for playback; <paramref name="pts"/> is the time of its first sample in seconds.
    /// Waits while the queue holds audio and adding this would take it past the reserve set by <see cref="Restart"/>.
    /// Throws <see cref="IOException"/> once the device has failed.
    /// </summary>
    public void Write(ReadOnlySpan<byte> pcm, double pts)
    {
        double seconds = Seconds(pcm.Length);
        var buffer = ArrayPool<byte>.Shared.Rent(pcm.Length);
        pcm.CopyTo(buffer);
        lock (_queueLock)
        {
            while (
                !_stopping
                && _failure == null
                && _queue.Count > 0
                && _queuedSeconds + seconds > _reserveSeconds
            )
                Monitor.Wait(_queueLock);
            if (_stopping || _failure != null)
            {
                ArrayPool<byte>.Shared.Return(buffer);
                if (_failure != null)
                    throw new IOException(_failure.Message, _failure);
                return;
            }
            _queue.Enqueue((buffer, pcm.Length, pts, _generation));
            _queuedSeconds += seconds;
            Monitor.PulseAll(_queueLock);
        }
    }

    /// <summary>
    /// Drops queued audio and forgets the playback clock, for example after the stream was reopened, and sets how many
    /// seconds of audio may wait in the queue ahead of the device from now on. When the device has failed, closes it
    /// and opens it again; throws when that fails, and <see cref="Failure"/> then holds that error.
    /// </summary>
    public void Restart(double reserveSeconds)
    {
        bool reopen;
        lock (_queueLock)
        {
            while (_queue.Count > 0)
                ArrayPool<byte>.Shared.Return(_queue.Dequeue().Buffer);
            _queuedSeconds = 0;
            _reserveSeconds = reserveSeconds;
            _finishing = false;
            lock (_clockLock)
            {
                _generation++;
                _endPts = double.NaN;
            }
            reopen = _failure != null;
            if (reopen)
            {
                _reopening = true;
                while (_writing)
                    Monitor.Wait(_queueLock);
            }
            Monitor.PulseAll(_queueLock);
        }
        if (!reopen)
            return;
        try
        {
            Reopen();
            lock (_clockLock)
                _written = 0;
            lock (_queueLock)
                _failure = null;
        }
        catch (IOException e)
        {
            lock (_queueLock)
                _failure = e;
            throw;
        }
        finally
        {
            lock (_queueLock)
            {
                _reopening = false;
                Monitor.PulseAll(_queueLock);
            }
        }
    }

    /// <summary>
    /// Tells the output that no more audio follows the queued audio, so the device plays all of it, including what
    /// it would otherwise hold back until more arrives. <see cref="Restart"/> ends this state.
    /// </summary>
    public void Finish()
    {
        lock (_queueLock)
        {
            _finishing = true;
            Monitor.PulseAll(_queueLock);
        }
    }

    void Feed()
    {
        while (true)
        {
            (byte[] Buffer, int Length, double Pts, int Generation) chunk = default;
            bool failed,
                finish;
            lock (_queueLock)
            {
                if (!_stopping && _queue.Count == 0 && !_finishing && _written > 0)
                    Stats.Underrun();
                while (!_stopping && (_queue.Count == 0 && !_finishing || _reopening))
                    Monitor.Wait(_queueLock);
                if (_stopping)
                    return;
                finish = _queue.Count == 0;
                if (finish)
                    _finishing = false;
                else
                {
                    chunk = _queue.Dequeue();
                    _queuedSeconds -= Seconds(chunk.Length);
                }
                failed = _failure != null;
                _writing = true;
                Monitor.PulseAll(_queueLock);
            }
            var pcm = finish ? default : chunk.Buffer.AsSpan(0, chunk.Length);
            if (!finish)
            {
                ApplyVolume(pcm);
                lock (_clockLock)
                {
                    _written += chunk.Length;
                    if (chunk.Generation == _generation)
                        _endPts = chunk.Pts + Seconds(chunk.Length);
                }
            }
            try
            {
                if (!failed && finish)
                    FinishCore();
                else if (!failed)
                    WriteCore(pcm);
            }
            catch (IOException e)
            {
                lock (_queueLock)
                    _failure = e;
            }
            finally
            {
                lock (_queueLock)
                {
                    _writing = false;
                    Monitor.PulseAll(_queueLock);
                }
            }
            if (!finish)
                ArrayPool<byte>.Shared.Return(chunk.Buffer!);
        }
    }

    protected static double Seconds(long bytes) => (double)bytes / (BytesPerFrame * SampleRate);

    void ApplyVolume(Span<byte> pcm)
    {
        var gain = Muted ? 0f : Volume;
        if (gain >= 0.999f)
            return;
        var samples = MemoryMarshal.Cast<byte, short>(pcm);
        for (int i = 0; i < samples.Length; i++)
            samples[i] = (short)(samples[i] * gain);
    }

    protected bool Stopping => Volatile.Read(ref _stopping);

    protected abstract void WriteCore(ReadOnlySpan<byte> pcm);
    protected abstract void FinishCore();
    protected abstract double LatencySeconds(long written);
    protected abstract void Reopen();
    protected abstract void Interrupt();

    /// <summary>Stops the thread that feeds the device and releases the device.</summary>
    public void Dispose()
    {
        Dispose(true);
        GC.SuppressFinalize(this);
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposing)
            return;
        lock (_queueLock)
        {
            _stopping = true;
            Monitor.PulseAll(_queueLock);
        }
        Interrupt();
        _feeder?.Join();
        lock (_queueLock)
            while (_queue.Count > 0)
                ArrayPool<byte>.Shared.Return(_queue.Dequeue().Buffer);
    }
}

sealed unsafe class PulseAudioOutput : AudioOutput
{
    const string Lib = "libpulse.so.0";

    [StructLayout(LayoutKind.Sequential)]
    struct SampleSpec
    {
        public int Format;
        public uint Rate;
        public byte ChannelCount;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BufferAttr
    {
        public uint MaxLength,
            TLength,
            PreBuf,
            MinReq,
            FragSize;
    }

    [DllImport(Lib)]
    static extern IntPtr pa_threaded_mainloop_new();

    [DllImport(Lib)]
    static extern int pa_threaded_mainloop_start(IntPtr m);

    [DllImport(Lib)]
    static extern void pa_threaded_mainloop_stop(IntPtr m);

    [DllImport(Lib)]
    static extern void pa_threaded_mainloop_free(IntPtr m);

    [DllImport(Lib)]
    static extern void pa_threaded_mainloop_lock(IntPtr m);

    [DllImport(Lib)]
    static extern void pa_threaded_mainloop_unlock(IntPtr m);

    [DllImport(Lib)]
    static extern void pa_threaded_mainloop_wait(IntPtr m);

    [DllImport(Lib)]
    static extern void pa_threaded_mainloop_signal(IntPtr m, int waitForAccept);

    [DllImport(Lib)]
    static extern IntPtr pa_threaded_mainloop_get_api(IntPtr m);

    [DllImport(Lib)]
    static extern IntPtr pa_context_new(IntPtr api, string name);

    [DllImport(Lib)]
    static extern void pa_context_set_state_callback(
        IntPtr c,
        delegate* unmanaged<IntPtr, IntPtr, void> cb,
        IntPtr userdata
    );

    [DllImport(Lib)]
    static extern int pa_context_connect(IntPtr c, string? server, int flags, IntPtr api);

    [DllImport(Lib)]
    static extern int pa_context_get_state(IntPtr c);

    [DllImport(Lib)]
    static extern int pa_context_errno(IntPtr c);

    [DllImport(Lib)]
    static extern void pa_context_disconnect(IntPtr c);

    [DllImport(Lib)]
    static extern void pa_context_unref(IntPtr c);

    [DllImport(Lib)]
    static extern IntPtr pa_stream_new(IntPtr c, string name, ref SampleSpec ss, IntPtr map);

    [DllImport(Lib)]
    static extern void pa_stream_set_state_callback(
        IntPtr s,
        delegate* unmanaged<IntPtr, IntPtr, void> cb,
        IntPtr userdata
    );

    [DllImport(Lib)]
    static extern void pa_stream_set_write_callback(
        IntPtr s,
        delegate* unmanaged<IntPtr, nuint, IntPtr, void> cb,
        IntPtr userdata
    );

    [DllImport(Lib)]
    static extern int pa_stream_connect_playback(
        IntPtr s,
        string? dev,
        ref BufferAttr attr,
        int flags,
        IntPtr volume,
        IntPtr sync
    );

    [DllImport(Lib)]
    static extern int pa_stream_get_state(IntPtr s);

    [DllImport(Lib)]
    static extern nuint pa_stream_writable_size(IntPtr s);

    [DllImport(Lib)]
    static extern int pa_stream_write(
        IntPtr s,
        byte* data,
        nuint bytes,
        IntPtr freeCb,
        long offset,
        int seek
    );

    [DllImport(Lib)]
    static extern int pa_stream_get_time(IntPtr s, out ulong usec);

    [DllImport(Lib)]
    static extern IntPtr pa_stream_update_timing_info(IntPtr s, IntPtr cb, IntPtr userdata);

    [DllImport(Lib)]
    static extern void pa_operation_unref(IntPtr o);

    [DllImport(Lib)]
    static extern IntPtr pa_stream_drain(IntPtr s, IntPtr cb, IntPtr userdata);

    [DllImport(Lib)]
    static extern int pa_stream_disconnect(IntPtr s);

    [DllImport(Lib)]
    static extern void pa_stream_unref(IntPtr s);

    const int PaSampleS16Le = 3;
    const int ContextReady = 4,
        ContextFailed = 5;
    const int StreamReady = 2,
        StreamFailed = 3;
    const int StreamFlags = 0x2 | 0x8 | 0x2000;
    const long TimingUpdateMs = 100;

    IntPtr _loop,
        _context,
        _stream;
    double _latency;
    long _lastTimingUpdate;
    bool _freed;

    public PulseAudioOutput() => Connect();

    void Connect()
    {
        _loop = pa_threaded_mainloop_new();
        if (_loop == IntPtr.Zero)
            throw new IOException("PulseAudio: could not open playback stream (no main loop)");
        int err = 0;
        pa_threaded_mainloop_lock(_loop);
        try
        {
            err = Open();
        }
        finally
        {
            pa_threaded_mainloop_unlock(_loop);
        }
        if (err == 0)
            return;
        Close();
        throw new IOException($"PulseAudio: could not open playback stream (error {err})");
    }

    protected override void Reopen()
    {
        Close();
        (_latency, _lastTimingUpdate) = (0, 0);
        Connect();
    }

    protected override void Interrupt()
    {
        if (_loop == IntPtr.Zero)
            return;
        pa_threaded_mainloop_lock(_loop);
        pa_threaded_mainloop_signal(_loop, 0);
        pa_threaded_mainloop_unlock(_loop);
    }

    int Open()
    {
        _context = pa_context_new(pa_threaded_mainloop_get_api(_loop), "claudefm");
        if (_context == IntPtr.Zero)
            return -1;
        pa_context_set_state_callback(_context, &OnState, _loop);
        if (pa_context_connect(_context, null, 0, IntPtr.Zero) < 0)
            return pa_context_errno(_context);
        if (pa_threaded_mainloop_start(_loop) < 0)
            return -1;
        int state;
        while ((state = pa_context_get_state(_context)) is not ContextReady and < ContextFailed)
            pa_threaded_mainloop_wait(_loop);
        if (state != ContextReady)
            return pa_context_errno(_context);

        var spec = new SampleSpec
        {
            Format = PaSampleS16Le,
            Rate = SampleRate,
            ChannelCount = Channels,
        };
        _stream = pa_stream_new(_context, "Claude FM", ref spec, IntPtr.Zero);
        if (_stream == IntPtr.Zero)
            return pa_context_errno(_context);
        pa_stream_set_state_callback(_stream, &OnState, _loop);
        pa_stream_set_write_callback(_stream, &OnWritable, _loop);
        var target = (uint)(SampleRate * BytesPerFrame / 5);
        var attr = new BufferAttr
        {
            MaxLength = uint.MaxValue,
            TLength = target,
            PreBuf = uint.MaxValue,
            MinReq = uint.MaxValue,
            FragSize = uint.MaxValue,
        };
        if (
            pa_stream_connect_playback(
                _stream,
                null,
                ref attr,
                StreamFlags,
                IntPtr.Zero,
                IntPtr.Zero
            ) < 0
        )
            return pa_context_errno(_context);
        while ((state = pa_stream_get_state(_stream)) is not StreamReady and < StreamFailed)
            pa_threaded_mainloop_wait(_loop);
        return state == StreamReady ? 0 : pa_context_errno(_context);
    }

    [UnmanagedCallersOnly]
    static void OnState(IntPtr source, IntPtr loop) => pa_threaded_mainloop_signal(loop, 0);

    [UnmanagedCallersOnly]
    static void OnWritable(IntPtr stream, nuint bytes, IntPtr loop) =>
        pa_threaded_mainloop_signal(loop, 0);

    protected override void WriteCore(ReadOnlySpan<byte> pcm)
    {
        pa_threaded_mainloop_lock(_loop);
        try
        {
            fixed (byte* p = pcm)
            {
                int done = 0;
                while (done < pcm.Length && !Stopping)
                {
                    if (pa_stream_get_state(_stream) != StreamReady)
                        throw new IOException(
                            $"PulseAudio write failed (error {pa_context_errno(_context)})"
                        );
                    var room = pa_stream_writable_size(_stream);
                    if (room == nuint.MaxValue)
                        throw new IOException(
                            $"PulseAudio write failed (error {pa_context_errno(_context)})"
                        );
                    var n = (int)Math.Min((nuint)(pcm.Length - done), room);
                    n -= n % BytesPerFrame;
                    if (n == 0)
                    {
                        pa_threaded_mainloop_wait(_loop);
                        continue;
                    }
                    if (pa_stream_write(_stream, p + done, (nuint)n, IntPtr.Zero, 0, 0) < 0)
                        throw new IOException(
                            $"PulseAudio write failed (error {pa_context_errno(_context)})"
                        );
                    done += n;
                }
            }
        }
        finally
        {
            pa_threaded_mainloop_unlock(_loop);
        }
    }

    protected override void FinishCore()
    {
        pa_threaded_mainloop_lock(_loop);
        try
        {
            var op = pa_stream_drain(_stream, IntPtr.Zero, IntPtr.Zero);
            if (op != IntPtr.Zero)
                pa_operation_unref(op);
        }
        finally
        {
            pa_threaded_mainloop_unlock(_loop);
        }
    }

    protected override double LatencySeconds(long written)
    {
        int rc;
        ulong usec;
        if (_stream == IntPtr.Zero)
            return _latency;
        pa_threaded_mainloop_lock(_loop);
        try
        {
            rc = pa_stream_get_time(_stream, out usec);
            long now = Environment.TickCount64;
            if (now - _lastTimingUpdate >= TimingUpdateMs)
            {
                _lastTimingUpdate = now;
                var op = pa_stream_update_timing_info(_stream, IntPtr.Zero, IntPtr.Zero);
                if (op != IntPtr.Zero)
                    pa_operation_unref(op);
            }
        }
        finally
        {
            pa_threaded_mainloop_unlock(_loop);
        }
        if (rc == 0)
            _latency = Math.Max(Seconds(written) - usec / 1_000_000.0, 0);
        return _latency;
    }

    void Close()
    {
        if (_loop == IntPtr.Zero)
            return;
        pa_threaded_mainloop_lock(_loop);
        if (_stream != IntPtr.Zero)
        {
            pa_stream_set_state_callback(_stream, null, IntPtr.Zero);
            pa_stream_set_write_callback(_stream, null, IntPtr.Zero);
            _ = pa_stream_disconnect(_stream);
            pa_stream_unref(_stream);
            _stream = IntPtr.Zero;
        }
        if (_context != IntPtr.Zero)
        {
            pa_context_set_state_callback(_context, null, IntPtr.Zero);
            pa_context_disconnect(_context);
            pa_context_unref(_context);
            _context = IntPtr.Zero;
        }
        pa_threaded_mainloop_unlock(_loop);
        pa_threaded_mainloop_stop(_loop);
        pa_threaded_mainloop_free(_loop);
        _loop = IntPtr.Zero;
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (_freed)
            return;
        _freed = true;
        Close();
    }
}

sealed unsafe class WinMmAudioOutput : AudioOutput
{
    const string Lib = "winmm.dll";

    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct WaveFormatEx
    {
        public ushort FormatTag,
            ChannelCount;
        public uint SamplesPerSec,
            AvgBytesPerSec;
        public ushort BlockAlign,
            BitsPerSample,
            Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct WaveHdr
    {
        public IntPtr Data;
        public uint BufferLength,
            BytesRecorded;
        public IntPtr User;
        public uint Flags,
            Loops;
        public IntPtr Next,
            Reserved;
    }

    [StructLayout(LayoutKind.Sequential, Size = 12)]
    struct MmTime
    {
        public uint Type,
            Value;
    }

    [DllImport(Lib)]
    static extern int waveOutOpen(
        out IntPtr hwo,
        uint deviceId,
        ref WaveFormatEx fmt,
        IntPtr callback,
        IntPtr instance,
        uint flags
    );

    [DllImport(Lib)]
    static extern int waveOutPrepareHeader(IntPtr hwo, WaveHdr* hdr, uint size);

    [DllImport(Lib)]
    static extern int waveOutUnprepareHeader(IntPtr hwo, WaveHdr* hdr, uint size);

    [DllImport(Lib)]
    static extern int waveOutWrite(IntPtr hwo, WaveHdr* hdr, uint size);

    [DllImport(Lib)]
    static extern int waveOutGetPosition(IntPtr hwo, MmTime* time, uint size);

    [DllImport(Lib)]
    static extern int waveOutReset(IntPtr hwo);

    [DllImport(Lib)]
    static extern int waveOutClose(IntPtr hwo);

    const uint WaveMapper = 0xFFFFFFFF;
    const uint CallbackEvent = 0x00050000;
    const uint WhdrDone = 0x1;
    const uint TimeSamples = 0x2;
    const uint ShortWrap = 1u << 27;
    const int BufferCount = 8;
    const int BufferBytes = SampleRate * BytesPerFrame / 40;
    static readonly TimeSpan WaitRound = TimeSpan.FromMilliseconds(500),
        StallTime = TimeSpan.FromSeconds(2);

    IntPtr _handle;
    readonly AutoResetEvent _done = new(false);
    readonly WaveHdr* _headers;
    readonly byte* _data;
    int _next;
    int _fill;
    long _submitted;

    uint _lastRaw;
    long _played;
    long _lastCompleted;
    bool _havePosition;

    public WinMmAudioOutput()
    {
        _headers = (WaveHdr*)NativeMemory.AllocZeroed((nuint)(sizeof(WaveHdr) * BufferCount));
        _data = (byte*)NativeMemory.AllocZeroed(BufferBytes * BufferCount);
        try
        {
            OpenDevice();
        }
        catch
        {
            _done.Dispose();
            NativeMemory.Free(_headers);
            NativeMemory.Free(_data);
            throw;
        }
    }

    void OpenDevice()
    {
        for (int i = 0; i < BufferCount; i++)
        {
            _headers[i] = default;
            _headers[i].Data = (IntPtr)(_data + i * BufferBytes);
            _headers[i].BufferLength = BufferBytes;
            _headers[i].Flags = WhdrDone;
        }
        (_next, _fill, _submitted) = (0, 0, 0);
        (_lastRaw, _played, _lastCompleted, _havePosition) = (0, 0, 0, false);
        _done.Reset();
        var fmt = new WaveFormatEx
        {
            FormatTag = 1,
            ChannelCount = Channels,
            SamplesPerSec = SampleRate,
            AvgBytesPerSec = SampleRate * BytesPerFrame,
            BlockAlign = BytesPerFrame,
            BitsPerSample = 16,
        };
        var rc = waveOutOpen(
            out var handle,
            WaveMapper,
            ref fmt,
            _done.SafeWaitHandle.DangerousGetHandle(),
            IntPtr.Zero,
            CallbackEvent
        );
        if (rc != 0)
            throw new IOException($"waveOutOpen failed ({rc})");
        _handle = handle;
    }

    void CloseDevice()
    {
        if (_handle == IntPtr.Zero)
            return;
        _ = waveOutReset(_handle);
        for (int i = 0; i < BufferCount; i++)
            _ = waveOutUnprepareHeader(_handle, &_headers[i], (uint)sizeof(WaveHdr));
        _ = waveOutClose(_handle);
        _handle = IntPtr.Zero;
    }

    protected override void Reopen()
    {
        CloseDevice();
        OpenDevice();
    }

    protected override void Interrupt()
    {
        if (_handle != IntPtr.Zero)
            _ = waveOutReset(_handle);
        _done.Set();
    }

    protected override void WriteCore(ReadOnlySpan<byte> pcm)
    {
        while (!pcm.IsEmpty)
        {
            var hdr = &_headers[_next];
            if (_fill == 0)
            {
                long waitStart = Stopwatch.GetTimestamp();
                while ((Volatile.Read(ref hdr->Flags) & WhdrDone) == 0)
                {
                    if (Stopping)
                        return;
                    if (Stopwatch.GetElapsedTime(waitStart) > StallTime)
                        throw new IOException("waveOut stopped playing");
                    _done.WaitOne(WaitRound);
                }
                _ = waveOutUnprepareHeader(_handle, hdr, (uint)sizeof(WaveHdr));
            }
            var n = Math.Min(pcm.Length, BufferBytes - _fill);
            pcm[..n].CopyTo(new Span<byte>((byte*)hdr->Data + _fill, n));
            _fill += n;
            pcm = pcm[n..];
            if (_fill == BufferBytes)
                Submit(hdr);
        }
    }

    protected override void FinishCore()
    {
        if (_fill > 0)
            Submit(&_headers[_next]);
    }

    void Submit(WaveHdr* hdr)
    {
        hdr->BufferLength = (uint)_fill;
        hdr->Flags = 0;
        Volatile.Write(ref _submitted, _submitted + _fill);
        int rc = waveOutPrepareHeader(_handle, hdr, (uint)sizeof(WaveHdr));
        if (rc == 0)
        {
            rc = waveOutWrite(_handle, hdr, (uint)sizeof(WaveHdr));
            if (rc != 0)
                _ = waveOutUnprepareHeader(_handle, hdr, (uint)sizeof(WaveHdr));
        }
        if (rc != 0)
        {
            Volatile.Write(ref hdr->Flags, WhdrDone);
            Volatile.Write(ref _submitted, _submitted - _fill);
            throw new IOException($"waveOut write failed ({rc})");
        }
        _next = (_next + 1) % BufferCount;
        _fill = 0;
    }

    protected override double LatencySeconds(long written)
    {
        long queued = 0;
        for (int i = 0; i < BufferCount; i++)
            if ((Volatile.Read(ref _headers[i].Flags) & WhdrDone) == 0)
                queued += _headers[i].BufferLength;
        long completed = Volatile.Read(ref _submitted) - queued;
        double estimate = Seconds(written - completed);
        return PlayedBytes(completed) is { } played
            ? Seconds(Math.Max(written - played, 0))
            : estimate;
    }

    long? PlayedBytes(long completed)
    {
        MmTime time = new() { Type = TimeSamples };
        bool advanced = completed > _lastCompleted;
        _lastCompleted = completed;
        if (
            waveOutGetPosition(_handle, &time, (uint)sizeof(MmTime)) != 0
            || time.Type != TimeSamples
        )
            return null;
        uint raw = time.Value;
        if (!_havePosition)
        {
            _havePosition = true;
            _lastRaw = raw;
            _played = raw;
            advanced = false;
        }
        uint step = raw - _lastRaw;
        bool usable = true;
        if (step > int.MaxValue)
        {
            uint shortStep = (raw - _lastRaw) & (ShortWrap - 1);
            if (_lastRaw < ShortWrap && raw < _lastRaw && shortStep < SampleRate)
                step = shortStep;
            else
            {
                step = 0;
                usable = false;
            }
        }
        else if (step == 0 && advanced)
            usable = false;
        _lastRaw = raw;
        _played += step;
        long played = _played * BytesPerFrame;
        if (Math.Abs(played - completed) > 2 * BufferBytes)
            usable = false;
        return usable ? played : null;
    }

    bool _freed;

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (_freed)
            return;
        _freed = true;
        CloseDevice();
        _done.Dispose();
        NativeMemory.Free(_headers);
        NativeMemory.Free(_data);
    }
}
