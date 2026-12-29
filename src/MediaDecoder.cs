using System.Diagnostics;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace ClaudeFm;

public sealed class VideoTarget
{
    volatile ViewRequest _view = new(80, 24, 2.0);
    public ViewRequest View => _view;

    public void Set(ViewRequest view) => _view = view;

    public double Fps { get; init; } = 15;
    public bool HardwareDecoding { get; init; } = true;
    public bool Measure { get; init; }
    public bool Dump { get; init; }

    volatile bool _visible = true;
    public bool Visible
    {
        get => _visible;
        set => _visible = value;
    }

    double _due = double.NaN;
    public double Due
    {
        get => Volatile.Read(ref _due);
        set => Volatile.Write(ref _due, value);
    }

    double _columnPx;
    public double ColumnPx
    {
        get => Volatile.Read(ref _columnPx);
        set => Volatile.Write(ref _columnPx, value);
    }

    public GlyphSet Glyphs { get; init; } = GlyphSet.Quadrants;
}

public sealed unsafe class MediaDecoder : IDisposable
{
    const int SpriteHold = 15;
    const int SourceMargin = 4;
    const double SnapHold = 0.7;
    const double LateSeconds = 0.15;
    const double ReadAheadSeconds = 3;
    const int ReadAheadPackets = 2048;
    const int MaxHardwareFailures = 30;

    readonly string _url;
    readonly FrameQueue? _video;
    readonly AudioOutput? _audio;
    readonly VideoTarget _target;
    readonly CancellationToken _ct;
    readonly Thread _thread;
    readonly AVIOInterruptCB_callback _interrupt;

    volatile bool _stopReading;
    int _failedTransfers,
        _failedSends;
    volatile string? _error;
    volatile bool _finished;
    public string? Error => _error;
    public bool Finished => _finished;
    public string? Title => _nowPlaying?.Title;

    readonly NowPlaying? _nowPlaying;
    bool _panelVisible;
    readonly System.Collections.Concurrent.BlockingCollection<(
        byte[] Gray,
        bool Visible
    )> _panelReadings = new(16);

    static bool Receive(AVCodecContext* ctx, AVFrame* frame, out long ticks)
    {
        long start = Stopwatch.GetTimestamp();
        bool ok = ffmpeg.avcodec_receive_frame(ctx, frame) >= 0;
        ticks = Stopwatch.GetTimestamp() - start;
        return ok;
    }

    void ReadPanel()
    {
        try
        {
            foreach (var (gray, visible) in _panelReadings.GetConsumingEnumerable(_ct))
            {
                long t = Stopwatch.GetTimestamp();
                _nowPlaying!.Update(gray, visible);
                Stats.Title(Stopwatch.GetTimestamp() - t);
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
        }
    }

    public MediaDecoder(
        string url,
        FrameQueue? video,
        AudioOutput? audio,
        VideoTarget target,
        CancellationToken ct
    )
    {
        _url = url;
        _video = video;
        _audio = audio;
        _target = target;
        _ct = ct;
        _interrupt = _ => _ct.IsCancellationRequested || _stopReading ? 1 : 0;
        if (video != null)
            _nowPlaying = new NowPlaying();
        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = $"decode-{(video != null ? "v" : "")}{(audio != null ? "a" : "")}",
        };
    }

    /// <summary>Starts the decoding thread and, for video, the thread that reads the now-playing panel.</summary>
    public void Start()
    {
        _thread.Start();
        if (_nowPlaying != null)
            new Thread(ReadPanel) { IsBackground = true, Name = "now playing" }.Start();
    }

    void Run()
    {
        try
        {
            Decode();
        }
        catch (Exception e)
        {
            _error = e.Message;
        }
        finally
        {
            _finished = true;
        }
    }

    void ReadPackets(AVFormatContext* fmt, PacketQueue packets)
    {
        AVPacket* pkt = ffmpeg.av_packet_alloc();
        try
        {
            while (true)
            {
                int rc = ffmpeg.av_read_frame(fmt, pkt);
                if (rc < 0)
                {
                    packets.End(rc);
                    return;
                }
                long ts = pkt->dts != ffmpeg.AV_NOPTS_VALUE ? pkt->dts : pkt->pts;
                double time =
                    ts == ffmpeg.AV_NOPTS_VALUE
                        ? double.NaN
                        : ts * ffmpeg.av_q2d(fmt->streams[pkt->stream_index]->time_base);
                if (!packets.Add(pkt, time))
                    return;
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine(e);
            packets.End(ffmpeg.AVERROR_EXIT);
        }
        finally
        {
            ffmpeg.av_packet_free(&pkt);
        }
    }

    void Decode()
    {
        AVFormatContext* fmt = ffmpeg.avformat_alloc_context();
        fmt->interrupt_callback.callback = new AVIOInterruptCB_callback_func
        {
            Pointer = Marshal.GetFunctionPointerForDelegate(_interrupt),
        };

        AVDictionary* opts = null;
        ffmpeg.av_dict_set(&opts, "reconnect", "1", 0);
        ffmpeg.av_dict_set(&opts, "reconnect_streamed", "1", 0);
        ffmpeg.av_dict_set(&opts, "reconnect_delay_max", "5", 0);
        ffmpeg.av_dict_set(&opts, "rw_timeout", "15000000", 0);
        ffmpeg.av_dict_set(&opts, "user_agent", "Mozilla/5.0", 0);
        var rc = ffmpeg.avformat_open_input(&fmt, _url, null, &opts);
        ffmpeg.av_dict_free(&opts);
        Check(rc, "open input");

        AVCodecContext* vctx = null,
            actx = null;
        SwsContext* swsSearch = null,
            swsPanel = null,
            swsSprite = null,
            swsWide = null;
        SwrContext* swr = null;
        AVPacket* pkt = ffmpeg.av_packet_alloc();
        AVFrame* frame = ffmpeg.av_frame_alloc();
        AVFrame* software = ffmpeg.av_frame_alloc();
        AVFrame* planar = ffmpeg.av_frame_alloc();
        var packets = new PacketQueue(ReadAheadSeconds, ReadAheadPackets);
        Thread? reader = null;
        try
        {
            Check(ffmpeg.avformat_find_stream_info(fmt, null), "read stream info");

            int vi =
                _video != null
                    ? ffmpeg.av_find_best_stream(
                        fmt,
                        AVMediaType.AVMEDIA_TYPE_VIDEO,
                        -1,
                        -1,
                        null,
                        0
                    )
                    : -1;
            int ai =
                _audio != null
                    ? ffmpeg.av_find_best_stream(
                        fmt,
                        AVMediaType.AVMEDIA_TYPE_AUDIO,
                        -1,
                        -1,
                        null,
                        0
                    )
                    : -1;
            if (vi < 0 && ai < 0)
                throw new InvalidOperationException("no usable stream in input");

            for (int i = 0; i < fmt->nb_streams; i++)
                if (i != vi && i != ai)
                    fmt->streams[i]->discard = AVDiscard.AVDISCARD_ALL;

            if (vi >= 0)
            {
                vctx = OpenCodec(fmt->streams[vi], threads: 2, _target.HardwareDecoding);
            }
            if (ai >= 0)
                actx = OpenCodec(fmt->streams[ai], threads: 1);

            var vtb = vi >= 0 ? ffmpeg.av_q2d(fmt->streams[vi]->time_base) : 0;
            var atb = ai >= 0 ? ffmpeg.av_q2d(fmt->streams[ai]->time_base) : 0;
            var input = (IntPtr)fmt;
            reader = new Thread(() => ReadPackets((AVFormatContext*)input, packets))
            {
                IsBackground = true,
                Name = _thread.Name + " read",
            };
            reader.Start();
            byte[] pcm = [];
            byte[]? areaFull = null,
                scaledBuffer = null,
                searchBuffer = null;
            int searchSrcW = 0,
                searchSrcH = 0;
            AVPixelFormat searchSrcFmt = AVPixelFormat.AV_PIX_FMT_NONE;
            var tracker = new CrabTracker();
            int panelSrcW = 0,
                panelSrcH = 0,
                frameCount = 0;
            double lastShown = double.NaN,
                lastPanel = double.NegativeInfinity;
            var panelGray = new byte[NowPlaying.RegionW * NowPlaying.RegionH];
            var analyzer = new AsciiAnalyzer(_target.Glyphs);
            bool waitForKey = false;
            double droppedFrom = double.NaN;
            var droppedFor = new Stopwatch();
            var spriteReader = new CrabSpriteReader(CrabNet.Load());
            var scroll = new ScrollFollow();
            int wideSrcW = 0,
                wideSrcH = 0,
                wideH = 0;
            AVPixelFormat wideSrcFmt = AVPixelFormat.AV_PIX_FMT_NONE;
            byte[]? wideBuffer = null;
            byte[]? spriteBuffer = null,
                chromaBuffer = null;
            bool[]? hiddenBuffer = null,
                staleBuffer = null;
            byte[]? behindBuffer = null;
            (int L, int C)[]? panelPixels = null;
            var sceneFill = new SceneFill();
            var sceneRecall = new SceneRecall();
            var fillHold = new FillHold();
            var rate = new AnalysisRate(_target.Fps);
            var clock = Stopwatch.StartNew();
            CrabSprite? lastSprite = null;
            int lastSpriteAge = 0;
            (double X0, double Y0, double X1, double Y1)? lastBox = null;
            double columnPx = _target.ColumnPx;
            (double, double, double, double) drawnAt = (
                double.NaN,
                double.NaN,
                double.NaN,
                double.NaN
            );
            (double X, double Y, int W, int H, FrameSpec Spec)? lastSection = null;
            bool cutBefore = false;
            bool draining = false;
            var toFlush = new Queue<IntPtr>();

            while (!_ct.IsCancellationRequested)
            {
                AVCodecContext* ctx = null;
                bool flush = draining;
                if (flush)
                {
                    if (toFlush.Count == 0)
                        break;
                    ctx = (AVCodecContext*)toFlush.Dequeue();
                }
                else
                {
                    rc = packets.Take(pkt, _ct);
                    if (rc == ffmpeg.AVERROR_EOF)
                    {
                        draining = true;
                        if (vctx != null && !waitForKey)
                            toFlush.Enqueue((IntPtr)vctx);
                        if (actx != null)
                            toFlush.Enqueue((IntPtr)actx);
                        continue;
                    }
                    if (rc < 0)
                    {
                        if (_ct.IsCancellationRequested)
                            break;
                        Check(rc, "read");
                    }
                    if (pkt->stream_index == vi)
                        ctx = vctx;
                    else if (pkt->stream_index == ai)
                        ctx = actx;
                    if (ctx == null)
                    {
                        ffmpeg.av_packet_unref(pkt);
                        continue;
                    }
                }

                if (ctx == vctx && !flush)
                {
                    if (
                        vctx->hw_device_ctx != null
                        && (
                            _failedTransfers >= MaxHardwareFailures
                            || _failedSends >= MaxHardwareFailures
                        )
                    )
                    {
                        Stats.Event("software", _failedTransfers, _failedSends);
                        ffmpeg.avcodec_free_context(&vctx);
                        vctx = OpenCodec(fmt->streams[vi], threads: 2);
                        ctx = vctx;
                        (_failedTransfers, _failedSends) = (0, 0);
                        waitForKey = true;
                    }
                    if (!_target.Visible)
                    {
                        waitForKey = true;
                        double t = pkt->pts == ffmpeg.AV_NOPTS_VALUE ? double.NaN : pkt->pts * vtb;
                        if (double.IsNaN(droppedFrom))
                        {
                            droppedFrom = t;
                            droppedFor.Restart();
                        }
                        else if (!double.IsNaN(t) && actx == null)
                        {
                            double ahead = t - droppedFrom - droppedFor.Elapsed.TotalSeconds;
                            if (ahead > 0.2)
                                _ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(Math.Min(ahead, 1)));
                        }
                    }
                    else
                        droppedFrom = double.NaN;
                    if (
                        waitForKey
                        && (!_target.Visible || (pkt->flags & ffmpeg.AV_PKT_FLAG_KEY) == 0)
                    )
                    {
                        ffmpeg.av_packet_unref(pkt);
                        continue;
                    }
                    if (waitForKey)
                    {
                        ffmpeg.avcodec_flush_buffers(vctx);
                        waitForKey = false;
                        lastShown = double.NaN;
                    }
                }

                long sendStart = Stopwatch.GetTimestamp();
                rc = ffmpeg.avcodec_send_packet(ctx, flush ? null : pkt);
                ffmpeg.av_packet_unref(pkt);
                long sendTicks = Stopwatch.GetTimestamp() - sendStart;
                bool sent = rc >= 0 || rc == ffmpeg.AVERROR(ffmpeg.EAGAIN);
                if (ctx == vctx && !flush && vctx->hw_device_ctx != null)
                    _failedSends = sent ? 0 : _failedSends + 1;
                if (!sent)
                    continue;

                while (Receive(ctx, frame, out long receiveTicks))
                {
                    long frameStart = Stopwatch.GetTimestamp();
                    double decodeMs = Stats.Ms(sendTicks + receiveTicks);
                    sendTicks = 0;
                    long crabTicks = 0,
                        sceneTicks = 0,
                        scrollTicks = 0;
                    var ts = frame->best_effort_timestamp;
                    if (ctx == vctx)
                    {
                        Par.Begin();
                        var pts = ts == ffmpeg.AV_NOPTS_VALUE ? double.NaN : ts * vtb;
                        double at = double.IsNaN(pts) ? frameCount / 30.0 : pts;
                        frameCount++;
                        if (
                            (at - lastPanel >= NowPlaying.Interval || at < lastPanel)
                            && frame->width >= 1280
                        )
                        {
                            lastPanel = at;
                            if (!ToSoftware(frame, software))
                            {
                                ffmpeg.av_frame_unref(frame);
                                continue;
                            }
                            AVFrame* region = ffmpeg.av_frame_clone(frame);
                            double f = frame->width / 1920.0;
                            int rx = (int)(NowPlaying.RegionX * f) & ~1,
                                ry = (int)(NowPlaying.RegionY * f) & ~1;
                            int rw = Math.Min(
                                (int)Math.Ceiling(NowPlaying.RegionW * f),
                                frame->width - rx
                            );
                            int rh = Math.Min(
                                (int)Math.Ceiling(NowPlaying.RegionH * f),
                                frame->height - ry
                            );
                            region->crop_left = (ulong)rx;
                            region->crop_top = (ulong)ry;
                            region->crop_right = (ulong)(frame->width - rx - rw);
                            region->crop_bottom = (ulong)(frame->height - ry - rh);
                            if (
                                ffmpeg.av_frame_apply_cropping(
                                    region,
                                    (int)AvFrameCrop.AV_FRAME_CROP_UNALIGNED
                                ) >= 0
                            )
                            {
                                if (
                                    swsPanel == null
                                    || region->width != panelSrcW
                                    || region->height != panelSrcH
                                )
                                {
                                    if (swsPanel != null)
                                        ffmpeg.sws_freeContext(swsPanel);
                                    swsPanel = ffmpeg.sws_getContext(
                                        region->width,
                                        region->height,
                                        (AVPixelFormat)region->format,
                                        NowPlaying.RegionW,
                                        NowPlaying.RegionH,
                                        AVPixelFormat.AV_PIX_FMT_GRAY8,
                                        (int)SwsFlags.SWS_BICUBIC,
                                        null,
                                        null,
                                        null
                                    );
                                    (panelSrcW, panelSrcH) = (region->width, region->height);
                                }
                                fixed (byte* p = panelGray)
                                    ffmpeg.sws_scale(
                                        swsPanel,
                                        region->data.ToArray(),
                                        region->linesize.ToArray(),
                                        0,
                                        region->height,
                                        [p, null, null, null],
                                        [NowPlaying.RegionW, 0, 0, 0]
                                    );
                                _panelVisible = NowPlaying.PanelVisible(panelGray);
                                _panelReadings.TryAdd(((byte[])panelGray.Clone(), _panelVisible));
                            }
                            ffmpeg.av_frame_free(&region);
                        }
                        double since = at - lastShown;
                        bool paced = !double.IsNaN(_target.Due);
                        if (since >= 0 && since < 1 / (paced ? rate.Fps : _target.Fps) - 0.004)
                        {
                            ffmpeg.av_frame_unref(frame);
                            continue;
                        }
                        if (at < _target.Due - LateSeconds || !ToSoftware(frame, software))
                        {
                            if (at < _target.Due - LateSeconds)
                                Stats.Skip();
                            ffmpeg.av_frame_unref(frame);
                            continue;
                        }
                        double step =
                            double.IsNaN(since) || since < 0 ? 1 / _target.Fps : Math.Min(since, 1);
                        lastShown = at;
                        var view = _target.View;

                        if (
                            swsSearch == null
                            || frame->width != searchSrcW
                            || frame->height != searchSrcH
                            || (AVPixelFormat)frame->format != searchSrcFmt
                        )
                        {
                            if (swsSearch != null)
                                ffmpeg.sws_freeContext(swsSearch);
                            swsSearch = ffmpeg.sws_getContext(
                                frame->width,
                                frame->height,
                                (AVPixelFormat)frame->format,
                                CrabTracker.SearchWidth,
                                CrabTracker.SearchHeight,
                                AVPixelFormat.AV_PIX_FMT_RGB24,
                                (int)SwsFlags.SWS_POINT,
                                null,
                                null,
                                null
                            );
                            if (swsSearch == null)
                                throw new InvalidOperationException("could not create scaler");
                            (searchSrcW, searchSrcH, searchSrcFmt) = (
                                frame->width,
                                frame->height,
                                (AVPixelFormat)frame->format
                            );
                        }
                        var search = Buffer(
                            ref searchBuffer,
                            CrabTracker.SearchWidth * CrabTracker.SearchHeight * 3
                        );
                        long crabStart = Stopwatch.GetTimestamp();
                        Scale(swsSearch, frame, search, CrabTracker.SearchWidth);
                        tracker.Update(search);
                        crabTicks += Stopwatch.GetTimestamp() - crabStart;

                        int fullW = frame->width,
                            fullH = frame->height;
                        double measured = spriteReader.MeasuredPitch();
                        if (measured > 0 && Math.Abs(measured - columnPx) > columnPx * 0.02)
                        {
                            columnPx = Math.Round(measured, 2);
                            _target.ColumnPx = columnPx;
                        }
                        double cellRatio = columnPx > 0 ? 2.0 : view.CellRatio;
                        var (cx, cy, cw, ch, fx, fy) = tracker.Crop(
                            frame->width,
                            frame->height,
                            view.Cols,
                            view.Rows,
                            cellRatio,
                            step,
                            columnPx
                        );
                        CrabSprite? sprite = null;
                        crabStart = Stopwatch.GetTimestamp();
                        if (tracker.Box != null && cw >= 16 && ch >= 16)
                        {
                            AVFrame* part = ffmpeg.av_frame_clone(frame);
                            part->crop_left = (ulong)cx;
                            part->crop_top = (ulong)cy;
                            part->crop_right = (ulong)(frame->width - cx - cw);
                            part->crop_bottom = (ulong)(frame->height - cy - ch);
                            if (
                                ffmpeg.av_frame_apply_cropping(
                                    part,
                                    (int)AvFrameCrop.AV_FRAME_CROP_UNALIGNED
                                ) >= 0
                            )
                            {
                                int pw = part->width,
                                    ph = part->height;
                                bool interleaved = Interleaved(part);
                                swsSprite = ffmpeg.sws_getCachedContext(
                                    swsSprite,
                                    pw,
                                    ph,
                                    interleaved
                                        ? AVPixelFormat.AV_PIX_FMT_YUV420P
                                        : (AVPixelFormat)part->format,
                                    pw,
                                    ph,
                                    AVPixelFormat.AV_PIX_FMT_RGB24,
                                    (int)(
                                        SwsFlags.SWS_POINT
                                        | SwsFlags.SWS_FULL_CHR_H_INT
                                        | SwsFlags.SWS_FULL_CHR_H_INP
                                    ),
                                    null,
                                    null,
                                    null
                                );
                                if (swsSprite != null)
                                {
                                    Colorspace(swsSprite, part);
                                    var pixels = Buffer(ref spriteBuffer, pw * ph * 3);
                                    if (interleaved)
                                        fixed (
                                            byte* chroma = Buffer(
                                                ref chromaBuffer,
                                                ((pw + 1) >> 1) * ((ph + 1) >> 1) * 2
                                            )
                                        )
                                        {
                                            Planar(part, planar, chroma);
                                            Scale(swsSprite, planar, pixels, pw);
                                        }
                                    else
                                        Scale(swsSprite, part, pixels, pw);
                                    sprite = spriteReader.Read(pixels, pw, ph, cx, cy, at);
                                }
                            }
                            ffmpeg.av_frame_free(&part);
                        }
                        bool heldSprite = false;
                        if (sprite != null)
                        {
                            (lastSprite, lastSpriteAge, lastBox) = (sprite, 0, tracker.Box);
                            tracker.Align(sprite, cutBefore);
                            cutBefore = false;
                        }
                        else if (
                            tracker.Box is { } now
                            && lastSprite != null
                            && lastBox is { } then
                            && ++lastSpriteAge <= SpriteHold
                        )
                            (sprite, heldSprite) = (
                                lastSprite.Moved(
                                    (now.X0 + now.X1 - then.X0 - then.X1) / 2 * fullW,
                                    (now.Y0 + now.Y1 - then.Y0 - then.Y1) / 2 * fullH
                                ),
                                true
                            );
                        crabTicks += Stopwatch.GetTimestamp() - crabStart;

                        var spec = FrameSpec.Fit(view.Cols, view.Rows, cellRatio, (double)cw / ch);
                        long scrollStart = Stopwatch.GetTimestamp();
                        scroll.Measure(frame, cy + fy, ch, spec.ImageRows);
                        int extraW = Math.Min(2, fullW - cx - cw),
                            extraH = Math.Min(2, fullH - cy - ch);
                        frame->crop_left = (ulong)cx;
                        frame->crop_top = (ulong)cy;
                        frame->crop_right = (ulong)(fullW - cx - cw - extraW);
                        frame->crop_bottom = (ulong)(fullH - cy - ch - extraH);
                        Check(
                            ffmpeg.av_frame_apply_cropping(
                                frame,
                                (int)AvFrameCrop.AV_FRAME_CROP_UNALIGNED
                            ),
                            "crop"
                        );

                        int w = spec.ImageCols * AsciiAnalyzer.SamplesX,
                            h = spec.ImageRows * AsciiAnalyzer.SamplesY;
                        int fw = spec.Cols * AsciiAnalyzer.SamplesX,
                            fh = spec.Rows * AsciiAnalyzer.SamplesY;
                        int ox = spec.OffsetX * AsciiAnalyzer.SamplesX,
                            oy = spec.OffsetY * AsciiAnalyzer.SamplesY;
                        var scaled = Buffer(ref scaledBuffer, w * h * 3);
                        bool fills = w == fw && h == fh && ox == 0 && oy == 0;
                        var area = fills ? scaled : Buffer(ref areaFull, fw * fh * 3);
                        var box = _panelVisible
                            ? PanelBox(cx + fx, cy + fy, cw, ch, fullW, w, h)
                            : default;
                        if (!scroll.Resample(frame, h, scaled, w, cw, ch, fx, fy))
                        {
                            fy = 0;
                            frame->height = ch;
                            if (
                                swsWide == null
                                || frame->width != wideSrcW
                                || frame->height != wideSrcH
                                || h != wideH
                                || (AVPixelFormat)frame->format != wideSrcFmt
                            )
                            {
                                if (swsWide != null)
                                    ffmpeg.sws_freeContext(swsWide);
                                swsWide = ffmpeg.sws_getContext(
                                    frame->width,
                                    frame->height,
                                    (AVPixelFormat)frame->format,
                                    frame->width,
                                    h,
                                    AVPixelFormat.AV_PIX_FMT_RGB24,
                                    (int)SwsFlags.SWS_AREA,
                                    null,
                                    null,
                                    null
                                );
                                if (swsWide == null)
                                    throw new InvalidOperationException("could not create scaler");
                                (wideSrcW, wideSrcH, wideH, wideSrcFmt) = (
                                    frame->width,
                                    frame->height,
                                    h,
                                    (AVPixelFormat)frame->format
                                );
                            }
                            var wide = Buffer(ref wideBuffer, frame->width * h * 3);
                            Scale(swsWide, frame, wide, frame->width);
                            scroll.Narrow(wide, frame->width, h, scaled, w, cw, fx);
                        }
                        scrollTicks = Stopwatch.GetTimestamp() - scrollStart;
                        if (box.W > 0)
                            Paint(scaled, w, box, Background(scaled, w, h, box, ref panelPixels));
                        if (!fills)
                            EdgeFill.Extend(scaled, w, h, area, fw, fh, ox, oy);
                        var map = (
                            cx + fx,
                            cy + fy,
                            (double)w / cw,
                            (double)h / ch,
                            (double)ox,
                            (double)oy
                        );
                        int dx = 0,
                            dy = 0;
                        bool slid =
                            lastSection is var (lastX, lastY, lastW, lastH, lastSpec)
                            && lastW == cw
                            && lastH == ch
                            && lastSpec == spec
                            && Slide(
                                (map.Item1 - lastX) * spec.ImageCols / cw,
                                (map.Item2 - lastY) * spec.ImageRows / ch,
                                out dx,
                                out dy
                            );
                        if (slid)
                        {
                            if (dx != 0 || dy != 0)
                            {
                                analyzer.Shift(spec, dx, dy);
                                sceneFill.Shift(spec, dy);
                                sceneRecall.Shift(spec, dx, dy);
                                fillHold.Reset();
                            }
                        }
                        else
                        {
                            analyzer.Forget();
                            sceneFill.Reset();
                            sceneRecall.Reset();
                            fillHold.Reset();
                            drawnAt = (double.NaN, double.NaN, double.NaN, double.NaN);
                        }
                        lastSection = (map.Item1, map.Item2, cw, ch, spec);
                        bool[]? hidden = null,
                            stale = null;
                        byte[]? behind = null;
                        long sceneStart = Stopwatch.GetTimestamp();
                        if (sprite != null)
                            hidden = Hide(
                                Buffer(ref hiddenBuffer, fw * fh),
                                fw,
                                fh,
                                sprite,
                                map,
                                scroll.RowOffsets,
                                heldSprite ? (area, tracker.Box!.Value, fullW, fullH) : null
                            );
                        analyzer.Measure(area, hidden);
                        if (analyzer.Cut)
                        {
                            scroll.Cut();
                            sceneFill.Reset();
                            sceneRecall.Reset();
                            fillHold.Reset();
                            cutBefore = true;
                        }
                        if (sprite != null)
                        {
                            behind = Buffer(ref behindBuffer, fw * fh * 3);
                            stale = Buffer(ref staleBuffer, fw * fh);
                            sceneFill.Fill(
                                area,
                                hidden!,
                                behind,
                                fw,
                                fh,
                                scroll.RowOffsets,
                                oy,
                                AsciiAnalyzer.SamplesX * (double)cw / w,
                                analyzer.Background,
                                stale
                            );
                        }
                        sceneRecall.Apply(area, hidden, behind, fw, fh, stale);
                        var cells = analyzer.Analyze(area, spec.Cols, spec.Rows, hidden, behind);
                        fillHold.Apply(cells, hidden, fw, sceneFill.Shifts, at);
                        sceneTicks = Stopwatch.GetTimestamp() - sceneStart;
                        var drawn = _target.Measure ? new bool[spec.Cols * spec.Rows] : null;
                        var crabCells =
                            sprite == null
                                ? null
                                : CrabDraw.Draw(
                                    cells,
                                    sprite,
                                    area,
                                    fw,
                                    map,
                                    CrabDraw.Place(sprite, map, ref drawnAt, SnapHold),
                                    drawn,
                                    _target.Glyphs
                                );
                        byte[]? source = null;
                        (int X, int Y, int W, int H) sourceBox = default;
                        if (_target.Measure && crabCells is var (bx0, by0, bx1, by1))
                            (source, sourceBox) = Cut(
                                area,
                                spec.Cols,
                                spec.Rows,
                                bx0 - SourceMargin,
                                by0 - SourceMargin,
                                bx1 + SourceMargin,
                                by1 + SourceMargin
                            );
                        byte[]? dump = null;
                        if (_target.Dump)
                        {
                            dump = new byte[fw * fh * 3];
                            for (int i = 0; i < fw * fh; i++)
                            {
                                var src = hidden != null && hidden[i] ? behind! : area;
                                dump[i * 3] = src[i * 3];
                                dump[i * 3 + 1] = src[i * 3 + 1];
                                dump[i * 3 + 2] = src[i * 3 + 2];
                            }
                        }
                        Par.End(1000 / _target.Fps);
                        long addStart = Stopwatch.GetTimestamp();
                        double totalMs = Stats.Ms(addStart - frameStart);
                        if (paced)
                            rate.Add(totalMs, at - _target.Due, clock.Elapsed.TotalSeconds);
                        _video!.Add(
                            new VideoFrame(view, pts, cells)
                            {
                                Sprite = sprite,
                                CrabCells = crabCells,
                                Halo = drawn == null ? 0 : Outside(stale, fw, spec.Cols, drawn),
                                Samples = dump,
                                Source = source,
                                SourceBox = sourceBox,
                                Drawn = drawn,
                                Crop = (cx, cy, cw, ch),
                                Map = map,
                                RowOffsets =
                                    dump == null ? null : (double[])scroll.RowOffsets.Clone(),
                            },
                            dropOldest: ai >= 0,
                            _ct
                        );
                        Stats.Analysis(
                            pts,
                            decodeMs,
                            totalMs,
                            Stats.Ms(crabTicks),
                            Stats.Ms(sceneTicks),
                            Stats.Ms(scrollTicks),
                            Stats.Ms(Stopwatch.GetTimestamp() - addStart),
                            _video.Count,
                            packets.Span
                        );
                    }
                    else
                    {
                        if (swr == null)
                        {
                            AVChannelLayout outLayout;
                            ffmpeg.av_channel_layout_default(&outLayout, AudioOutput.Channels);
                            Check(
                                ffmpeg.swr_alloc_set_opts2(
                                    &swr,
                                    &outLayout,
                                    AVSampleFormat.AV_SAMPLE_FMT_S16,
                                    AudioOutput.SampleRate,
                                    &actx->ch_layout,
                                    actx->sample_fmt,
                                    actx->sample_rate,
                                    0,
                                    null
                                ),
                                "resampler"
                            );
                            Check(ffmpeg.swr_init(swr), "resampler init");
                        }
                        var outMax = ffmpeg.swr_get_out_samples(swr, frame->nb_samples);
                        var bytes = outMax * AudioOutput.BytesPerFrame;
                        if (pcm.Length < bytes)
                            pcm = new byte[bytes];
                        int got;
                        fixed (byte* p = pcm)
                        {
                            byte* outp = p;
                            got = ffmpeg.swr_convert(
                                swr,
                                &outp,
                                outMax,
                                frame->extended_data,
                                frame->nb_samples
                            );
                        }
                        if (got > 0)
                        {
                            var pts = ts == ffmpeg.AV_NOPTS_VALUE ? double.NaN : ts * atb;
                            _audio!.Write(pcm.AsSpan(0, got * AudioOutput.BytesPerFrame), pts);
                        }
                    }
                    ffmpeg.av_frame_unref(frame);
                }
            }
        }
        finally
        {
            _stopReading = true;
            packets.Close();
            reader?.Join();
            ffmpeg.av_frame_free(&frame);
            ffmpeg.av_frame_free(&software);
            ffmpeg.av_frame_free(&planar);
            ffmpeg.av_packet_free(&pkt);
            if (vctx != null)
                ffmpeg.avcodec_free_context(&vctx);
            if (actx != null)
                ffmpeg.avcodec_free_context(&actx);
            if (swsSearch != null)
                ffmpeg.sws_freeContext(swsSearch);
            if (swsPanel != null)
                ffmpeg.sws_freeContext(swsPanel);
            if (swsSprite != null)
                ffmpeg.sws_freeContext(swsSprite);
            if (swsWide != null)
                ffmpeg.sws_freeContext(swsWide);
            if (swr != null)
                ffmpeg.swr_free(&swr);
            ffmpeg.avformat_close_input(&fmt);
        }
    }

    static bool Slide(double cellsX, double cellsY, out int dx, out int dy)
    {
        dx = (int)Math.Round(cellsX);
        dy = (int)Math.Round(cellsY);
        return Math.Abs(cellsX - dx) <= 0.01 && Math.Abs(cellsY - dy) <= 0.01;
    }

    static (int X, int Y, int W, int H) PanelBox(
        double cx,
        double cy,
        int cw,
        int ch,
        int frameW,
        int w,
        int h
    )
    {
        double f = frameW / 1920.0,
            sx = (double)w / cw,
            sy = (double)h / ch;
        int x0 = (int)Math.Floor(((NowPlaying.BoxX - 3) * f - cx) * sx),
            x1 = (int)Math.Ceiling(((NowPlaying.BoxX + NowPlaying.BoxW + 3) * f - cx) * sx);
        int y0 = (int)Math.Floor(((NowPlaying.BoxY - 3) * f - cy) * sy),
            y1 = (int)Math.Ceiling(((NowPlaying.BoxY + NowPlaying.BoxH + 3) * f - cy) * sy);
        x0 = Math.Max(x0, 0);
        y0 = Math.Max(y0, 0);
        x1 = Math.Min(x1, w);
        y1 = Math.Min(y1, h);
        return x1 > x0 && y1 > y0 ? (x0, y0, x1 - x0, y1 - y0) : default;
    }

    static void Colorspace(SwsContext* sws, AVFrame* frame)
    {
        int space =
            frame->colorspace == AVColorSpace.AVCOL_SPC_BT709
                ? ffmpeg.SWS_CS_ITU709
                : ffmpeg.SWS_CS_DEFAULT;
        int fullRange = frame->color_range == AVColorRange.AVCOL_RANGE_JPEG ? 1 : 0;
        ffmpeg.sws_setColorspaceDetails(
            sws,
            Coefficients(space),
            fullRange,
            Coefficients(ffmpeg.SWS_CS_DEFAULT),
            1,
            0,
            1 << 16,
            1 << 16
        );
    }

    static int_array4 Coefficients(int space)
    {
        int* c = ffmpeg.sws_getCoefficients(space);
        var table = new int_array4();
        for (uint i = 0; i < 4; i++)
            table[i] = c[i];
        return table;
    }

    static int Background(
        byte[] rgb,
        int w,
        int h,
        (int X, int Y, int W, int H) box,
        ref (int L, int C)[]? buffer
    )
    {
        int row = box.Y + box.H + 1 < h ? box.Y + box.H + 1 : Math.Max(box.Y - 2, 0);
        if (buffer == null || buffer.Length < box.W)
            buffer = new (int L, int C)[box.W];
        var px = buffer.AsSpan(0, box.W);
        for (int x = box.X; x < box.X + box.W; x++)
        {
            int p = (row * w + x) * 3;
            px[x - box.X] = (
                rgb[p] * 299 + rgb[p + 1] * 587 + rgb[p + 2] * 114,
                (rgb[p] << 16) | (rgb[p + 1] << 8) | rgb[p + 2]
            );
        }
        px.Sort(static (a, b) => a.L.CompareTo(b.L));
        return px[px.Length * 3 / 4].C;
    }

    static (byte[], (int X, int Y, int W, int H)) Cut(
        byte[] area,
        int cols,
        int rows,
        int x0,
        int y0,
        int x1,
        int y1
    )
    {
        (x0, y0, x1, y1) = (
            Math.Max(x0, 0),
            Math.Max(y0, 0),
            Math.Min(x1, cols - 1),
            Math.Min(y1, rows - 1)
        );
        int w = x1 - x0 + 1,
            h = y1 - y0 + 1,
            line = w * AsciiAnalyzer.SamplesX * 3,
            fw = cols * AsciiAnalyzer.SamplesX;
        var cut = new byte[h * AsciiAnalyzer.SamplesY * line];
        for (int y = 0; y < h * AsciiAnalyzer.SamplesY; y++)
            Array.Copy(
                area,
                ((y0 * AsciiAnalyzer.SamplesY + y) * fw + x0 * AsciiAnalyzer.SamplesX) * 3,
                cut,
                y * line,
                line
            );
        return (cut, (x0, y0, w, h));
    }

    static int Outside(bool[]? stale, int fw, int cols, bool[] drawn)
    {
        if (stale == null)
            return 0;
        int count = 0;
        for (int i = 0; i < stale.Length; i++)
            if (
                stale[i]
                && !drawn[i / fw / AsciiAnalyzer.SamplesY * cols + i % fw / AsciiAnalyzer.SamplesX]
            )
                count++;
        return count;
    }

    static bool[] Hide(
        bool[] hidden,
        int fw,
        int fh,
        CrabSprite s,
        (
            double CropX,
            double CropY,
            double ScaleX,
            double ScaleY,
            double OffsetX,
            double OffsetY
        ) map,
        double[] rowOffsets,
        (byte[] Rgb, (double X0, double Y0, double X1, double Y1) Box, int FrameW, int FrameH)? held
    )
    {
        HideSquares(hidden, fw, fh, s, map, rowOffsets);
        if (held is var (rgb, box, frameW, frameH))
            HideColour(hidden, rgb, fw, fh, box, frameW, frameH, s.Pitch, map);
        return hidden;
    }

    static void HideSquares(
        bool[] hidden,
        int fw,
        int fh,
        CrabSprite s,
        (
            double CropX,
            double CropY,
            double ScaleX,
            double ScaleY,
            double OffsetX,
            double OffsetY
        ) map,
        double[] rowOffsets
    )
    {
        Array.Clear(hidden);
        double x0 = (s.OriginX - map.CropX) * map.ScaleX + map.OffsetX,
            y0 = (s.OriginY - map.CropY) * map.ScaleY + map.OffsetY;
        int xa = Math.Max((int)Math.Floor(x0) - 1, 0),
            xb = Math.Min((int)Math.Ceiling(x0 + s.Cols * s.Pitch * map.ScaleX) + 1, fw);
        int ya = Math.Max((int)Math.Floor(y0) - 1, 0),
            yb = Math.Min((int)Math.Ceiling(y0 + s.Rows * s.Pitch * map.ScaleY) + 1, fh);
        double hx = 0.5 / map.ScaleX + 0.75,
            hy = 0.5 / map.ScaleY + 0.75;
        if (xb <= xa)
            return;
        var covered = new bool[s.Cols * s.Rows];
        int c0 = s.Cols,
            c1 = -1,
            r0 = s.Rows,
            r1 = -1;
        for (int i = 0; i < covered.Length; i++)
        {
            if (!(covered[i] = s.Colours[i] >= 0 || s.Blends.Length > 0 && s.Blends[i]))
                continue;
            int c = i % s.Cols,
                r = i / s.Cols;
            c0 = Math.Min(c0, c);
            c1 = Math.Max(c1, c);
            r0 = Math.Min(r0, r);
            r1 = Math.Max(r1, r);
        }
        if (c1 < 0)
            return;
        double top = s.OriginY + r0 * s.Pitch - hy,
            bottom = s.OriginY + (r1 + 1) * s.Pitch + hy;
        ya = Math.Max(ya, (int)Math.Floor((top - map.CropY) * map.ScaleY + map.OffsetY - 0.5) - 1);
        yb = Math.Min(
            yb,
            (int)Math.Ceiling((bottom - map.CropY) * map.ScaleY + map.OffsetY - 0.5) + 2
        );
        if (yb <= ya)
            return;
        double minShift = double.MaxValue,
            maxShift = double.MinValue;
        for (int y = ya; y < yb; y++)
        {
            int py = y - (int)map.OffsetY;
            double shift = py >= 0 && py < rowOffsets.Length ? rowOffsets[py] : 0;
            minShift = Math.Min(minShift, shift);
            maxShift = Math.Max(maxShift, shift);
        }
        double leftEdge = s.OriginX + c0 * s.Pitch - hx,
            rightEdge = s.OriginX + (c1 + 1) * s.Pitch + hx;
        xa = Math.Max(
            xa,
            (int)Math.Floor((leftEdge - map.CropX - maxShift) * map.ScaleX + map.OffsetX - 0.5) - 1
        );
        xb = Math.Min(
            xb,
            (int)Math.Ceiling((rightEdge - map.CropX - minShift) * map.ScaleX + map.OffsetX - 0.5)
                + 2
        );
        if (xb <= xa)
            return;
        Span<int> mid = stackalloc int[xb - xa],
            left = stackalloc int[xb - xa],
            right = stackalloc int[xb - xa];
        double columnsFor = double.NaN;
        for (int y = ya; y < yb; y++)
        {
            int py = y - (int)map.OffsetY;
            double shift = py >= 0 && py < rowOffsets.Length ? rowOffsets[py] : 0;
            double fy = (y + 0.5 - map.OffsetY) / map.ScaleY + map.CropY;
            int rm = Row(s, fy),
                ru = Row(s, fy - hy),
                rd = Row(s, fy + hy);
            if (rm < 0 && ru < 0 && rd < 0)
                continue;
            if (shift.CompareTo(columnsFor) != 0)
            {
                columnsFor = shift;
                for (int x = xa; x < xb; x++)
                {
                    double fx = (x + 0.5 - map.OffsetX) / map.ScaleX + map.CropX + shift;
                    mid[x - xa] = Col(s, fx);
                    left[x - xa] = Col(s, fx - hx);
                    right[x - xa] = Col(s, fx + hx);
                }
            }

            for (int x = xa; x < xb; x++)
            {
                int k = x - xa,
                    m = mid[k],
                    l = left[k],
                    r = right[k];
                hidden[y * fw + x] =
                    Hit(covered, s.Cols, m, rm)
                    || Hit(covered, s.Cols, l, ru)
                    || Hit(covered, s.Cols, r, ru)
                    || Hit(covered, s.Cols, l, rd)
                    || Hit(covered, s.Cols, r, rd);
            }
        }
    }

    static void HideColour(
        bool[] hidden,
        byte[] rgb,
        int fw,
        int fh,
        (double X0, double Y0, double X1, double Y1) box,
        int frameW,
        int frameH,
        double pad,
        (
            double CropX,
            double CropY,
            double ScaleX,
            double ScaleY,
            double OffsetX,
            double OffsetY
        ) map
    )
    {
        int x0 = Math.Max(
            (int)Math.Floor((box.X0 * frameW - pad - map.CropX) * map.ScaleX + map.OffsetX),
            0
        );
        int x1 = Math.Min(
            (int)Math.Ceiling((box.X1 * frameW + pad - map.CropX) * map.ScaleX + map.OffsetX),
            fw
        );
        int y0 = Math.Max(
            (int)Math.Floor((box.Y0 * frameH - pad - map.CropY) * map.ScaleY + map.OffsetY),
            0
        );
        int y1 = Math.Min(
            (int)Math.Ceiling((box.Y1 * frameH + pad - map.CropY) * map.ScaleY + map.OffsetY),
            fh
        );
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int i = y * fw + x,
                p = i * 3;
            int r = rgb[p],
                g = rgb[p + 1],
                b = rgb[p + 2];
            if (PixelArt.Saturation(r, g, b) > PixelArt.MinSaturation)
                hidden[i] = true;
        }
    }

    static int Row(CrabSprite s, double fy)
    {
        int row = (int)Math.Floor((fy - s.OriginY) / s.Pitch);
        return row >= 0 && row < s.Rows ? row : -1;
    }

    static int Col(CrabSprite s, double fx)
    {
        int col = (int)Math.Floor((fx - s.OriginX) / s.Pitch);
        return col >= 0 && col < s.Cols ? col : -1;
    }

    static bool Hit(bool[] covered, int cols, int col, int row) =>
        col >= 0 && row >= 0 && covered[row * cols + col];

    static void Paint(byte[] rgb, int w, (int X, int Y, int W, int H) box, int colour)
    {
        byte r = (byte)(colour >> 16),
            g = (byte)(colour >> 8),
            b = (byte)colour;
        for (int y = box.Y; y < box.Y + box.H; y++)
        for (int x = box.X; x < box.X + box.W; x++)
        {
            int p = (y * w + x) * 3;
            rgb[p] = r;
            rgb[p + 1] = g;
            rgb[p + 2] = b;
        }
    }

    static T[] Buffer<T>(ref T[]? buffer, int size)
    {
        if (buffer is not { } current || current.Length != size)
            buffer = new T[size];
        return buffer;
    }

    static void Scale(SwsContext* sws, AVFrame* frame, byte[] rgb, int width)
    {
        fixed (byte* p = rgb)
            ffmpeg.sws_scale(
                sws,
                frame->data.ToArray(),
                frame->linesize.ToArray(),
                0,
                frame->height,
                [p, null, null, null],
                [width * 3, 0, 0, 0]
            );
    }

    static bool Interleaved(AVFrame* frame) =>
        (AVPixelFormat)frame->format
            is AVPixelFormat.AV_PIX_FMT_NV12
                or AVPixelFormat.AV_PIX_FMT_NV21;

    static void Planar(AVFrame* frame, AVFrame* planar, byte* chroma)
    {
        int w = (frame->width + 1) >> 1,
            h = (frame->height + 1) >> 1;
        bool swapped = (AVPixelFormat)frame->format == AVPixelFormat.AV_PIX_FMT_NV21;
        int first = swapped ? 1 : 0,
            second = 1 - first;
        byte* u = chroma,
            v = chroma + (long)w * h;
        for (int y = 0; y < h; y++)
        {
            byte* pairs = frame->data[1] + (long)y * frame->linesize[1];
            byte* uRow = u + (long)y * w,
                vRow = v + (long)y * w;
            for (int x = 0; x < w; x++)
            {
                uRow[x] = pairs[2 * x + first];
                vRow[x] = pairs[2 * x + second];
            }
        }
        planar->format = (int)AVPixelFormat.AV_PIX_FMT_YUV420P;
        planar->width = frame->width;
        planar->height = frame->height;
        planar->data[0] = frame->data[0];
        planar->data[1] = u;
        planar->data[2] = v;
        planar->linesize[0] = frame->linesize[0];
        planar->linesize[1] = w;
        planar->linesize[2] = w;
    }

    static AVCodecContext* OpenCodec(AVStream* stream, int threads, bool hardware = false)
    {
        var codec = ffmpeg.avcodec_find_decoder(stream->codecpar->codec_id);
        if (codec == null)
            throw new InvalidOperationException(
                $"no decoder for {ffmpeg.avcodec_get_name(stream->codecpar->codec_id)}"
            );
        var ctx = ffmpeg.avcodec_alloc_context3(codec);
        try
        {
            Check(ffmpeg.avcodec_parameters_to_context(ctx, stream->codecpar), "codec parameters");
            ctx->thread_count = threads;
            if (hardware && HardwareDevice(codec) is var device && device != null)
            {
                ctx->hw_device_ctx = device;
                ctx->thread_count = 1;
            }
            Check(ffmpeg.avcodec_open2(ctx, codec, null), "open decoder");
            return ctx;
        }
        catch
        {
            ffmpeg.avcodec_free_context(&ctx);
            throw;
        }
    }

    const int DeviceContextMethod = 1;

    static readonly AVHWDeviceType[] DeviceTypes = OperatingSystem.IsWindows()
        ?
        [
            AVHWDeviceType.AV_HWDEVICE_TYPE_D3D11VA,
            AVHWDeviceType.AV_HWDEVICE_TYPE_CUDA,
            AVHWDeviceType.AV_HWDEVICE_TYPE_DXVA2,
        ]
        : [AVHWDeviceType.AV_HWDEVICE_TYPE_VAAPI, AVHWDeviceType.AV_HWDEVICE_TYPE_CUDA];

    static AVBufferRef* HardwareDevice(AVCodec* codec)
    {
        foreach (var type in DeviceTypes)
        {
            bool supported = false;
            for (
                int i = 0;
                ffmpeg.avcodec_get_hw_config(codec, i) is var config && config != null;
                i++
            )
                if (config->device_type == type && (config->methods & DeviceContextMethod) != 0)
                    supported = true;
            if (!supported)
                continue;
            AVBufferRef* device = null;
            if (ffmpeg.av_hwdevice_ctx_create(&device, type, null, null, 0) >= 0)
                return device;
        }
        return null;
    }

    bool ToSoftware(AVFrame* frame, AVFrame* software)
    {
        if (frame->hw_frames_ctx == null)
            return true;
        ffmpeg.av_frame_unref(software);
        if (ffmpeg.av_hwframe_transfer_data(software, frame, 0) < 0)
        {
            ffmpeg.av_frame_unref(software);
            _failedTransfers++;
            return false;
        }
        _failedTransfers = 0;
        ffmpeg.av_frame_copy_props(software, frame);
        ffmpeg.av_frame_unref(frame);
        ffmpeg.av_frame_move_ref(frame, software);
        return true;
    }

    static void Check(int rc, string what)
    {
        if (rc >= 0)
            return;
        var buf = stackalloc byte[256];
        ffmpeg.av_strerror(rc, buf, 256);
        throw new InvalidOperationException($"{what}: {Marshal.PtrToStringAnsi((IntPtr)buf)}");
    }

    public void Dispose() => _thread.Join(TimeSpan.FromSeconds(3));
}
