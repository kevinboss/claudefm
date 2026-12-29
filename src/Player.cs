using System.Diagnostics;

namespace ClaudeFm;

static class Player
{
    const int StreamHeight = 1080;
    const double AudioReserveSeconds = 3;
    const double VideoQueueSeconds = 3;

    const double SmoothSeconds = 1;
    const double SnapSeconds = 0.1;
    const double MinWaitMs = 1;
    const double MaxWaitMs = 50;
    const double SizeCheckSeconds = 0.25;
    const int ZenMargin = 3;
    const int MaxAudioFailures = 5;
    const double PlayOutSeconds = 1;

    static double SmoothClock(
        double audioClock,
        double wall,
        ref double offset,
        ref double lastWall
    )
    {
        if (double.IsNaN(audioClock))
            return double.NaN;
        double d = audioClock - wall;
        if (double.IsNaN(offset) || Math.Abs(d - offset) > SnapSeconds)
            offset = d;
        else
            offset += (d - offset) * (1 - Math.Exp(-(wall - lastWall) / SmoothSeconds));
        lastWall = wall;
        return wall + offset;
    }

    static string TitlePending =>
        (Environment.TickCount64 / 400 % 3) switch
        {
            0 => ".  ",
            1 => ".. ",
            _ => "...",
        };

    /// <summary>
    /// Plays a YouTube id or URL, a local file or an HLS URL until the user quits or a local file ends, and writes the
    /// timing statistics to <paramref name="statsFile"/> when it is given. Returns the exit code: 0 after a normal run,
    /// 1 when FFmpeg or the audio output cannot be opened, the first connection fails, a local file cannot be read to
    /// its end or the audio output cannot be opened again after it failed.
    /// </summary>
    public static async Task<int> RunAsync(
        string input,
        bool softwareDecoding,
        double fps,
        string? statsFile = null,
        GlyphSet glyphs = GlyphSet.Quadrants
    )
    {
        try
        {
            if (statsFile != null)
                Stats.Open(statsFile);
            return await PlayAsync(input, softwareDecoding, fps, glyphs);
        }
        finally
        {
            Stats.Close();
        }
    }

    static async Task<int> PlayAsync(
        string input,
        bool softwareDecoding,
        double fps,
        GlyphSet glyphs
    )
    {
        try
        {
            FFmpegLoader.Init();
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync($"Could not load the FFmpeg libraries: {e.Message}");
            return 1;
        }

        AudioOutput audioOutput;
        try
        {
            audioOutput = AudioOutput.Create();
        }
        catch (Exception e)
        {
            await Console.Error.WriteLineAsync($"Could not open the audio output: {e.Message}");
            return 1;
        }
        using var audio = audioOutput;
        if (VolumeStore.Load() is { } savedVolume)
            audio.Volume = savedVolume;
        bool isFile = File.Exists(input);
        using var screen = new TerminalRenderer();
        var stage = new Stage(
            screen,
            GlyphNet.Characters(glyphs).Where(c => c != GlyphNet.BlockGlyph).ToArray()
        );
        WindowPin.Initialize();
        string? status = "Connecting...";
        (string, bool)[][]? bar = null;
        (bool, float, bool, string?, string?, bool, int, string?) barInputs = default;
        var quit = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            quit.Cancel();
        };
        Console.TreatControlCAsInput = true;
        using var onTerm = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGTERM,
            c =>
            {
                c.Cancel = true;
                quit.Cancel();
            }
        );
        using var onHangUp = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGHUP,
            c =>
            {
                c.Cancel = true;
                quit.Cancel();
            }
        );
        AppDomain.CurrentDomain.UnhandledException += (_, _) => TerminalRenderer.Restore();

        var target = new VideoTarget
        {
            Fps = fps,
            HardwareDecoding = !softwareDecoding,
            Glyphs = glyphs,
        };
        bool focused = true,
            zen = false,
            overlay = false;
        UpdateBar(null, false);
        ZenLoop? zenLoop = null;
        void ShowVideo() => target.Visible = Volatile.Read(ref focused) && !Volatile.Read(ref zen);

        var sizeChecked = Stopwatch.StartNew();
        bool checkSize = false;

        var wake = new SemaphoreSlim(0, 1);
        void Wake()
        {
            try
            {
                wake.Release();
            }
            catch (SemaphoreFullException) { }
        }
        quit.Token.Register(Wake);

        var inputThread = new Thread(() =>
        {
            int escape = 0;
            while (!quit.IsCancellationRequested)
            {
                ConsoleKeyInfo key;
                try
                {
                    key = Console.ReadKey(intercept: true);
                }
                catch
                {
                    return;
                }
                Wake();
                char c = key.KeyChar;
                if (
                    !OperatingSystem.IsWindows()
                    && c == '\0'
                    && key.Key is ConsoleKey.PageUp or ConsoleKey.F3
                )
                {
                    Volatile.Write(ref focused, key.Key == ConsoleKey.PageUp);
                    ShowVideo();
                    continue;
                }
                if (escape == 3)
                {
                    if (c == '\a')
                        escape = 0;
                    else if (c == '\x1b')
                        escape = 4;
                    continue;
                }
                if (escape == 4)
                {
                    escape = c == '\\' ? 0 : 3;
                    continue;
                }
                if (c == ']' && (escape == 1 || (key.Modifiers & ConsoleModifiers.Alt) != 0))
                {
                    escape = 3;
                    continue;
                }
                if (c == '\x1b' || key.Key == ConsoleKey.Escape)
                {
                    escape = 1;
                    continue;
                }
                if (escape == 1 && c == '[')
                {
                    escape = 2;
                    continue;
                }
                if (escape == 2 && c is 'I' or 'O')
                {
                    escape = 0;
                    Volatile.Write(ref focused, c == 'I');
                    ShowVideo();
                    continue;
                }
                escape = 0;
                switch (c)
                {
                    case 'q' or 'Q' or '\x03':
                        quit.Cancel();
                        break;
                    case '+' or '=':
                        audio.Volume = Math.Min(audio.Volume + 0.05f, 1f);
                        _ = VolumeStore.Save(audio.Volume);
                        break;
                    case '-' or '_':
                        audio.Volume = Math.Max(audio.Volume - 0.05f, 0f);
                        _ = VolumeStore.Save(audio.Volume);
                        break;
                    case 'm' or 'M':
                        audio.Muted = !audio.Muted;
                        break;
                    case 't' or 'T':
                        WindowPin.ToggleOnTop();
                        break;
                    case 'b' or 'B':
                        WindowPin.ToggleBorder();
                        Volatile.Write(ref checkSize, true);
                        break;
                    case 'd' or 'D':
                        Volatile.Write(ref overlay, !Volatile.Read(ref overlay));
                        break;
                    case 'z' or 'Z':
                        Volatile.Write(ref zen, !Volatile.Read(ref zen));
                        ShowVideo();
                        break;
                }
            }
        })
        {
            IsBackground = true,
        };
        inputThread.Start();

        Stopwatch? zenClock = null;
        int zenShown = -1;
        ViewRequest? zenView = null;

        bool connected = false;
        int audioFailures = 0;
        while (!quit.IsCancellationRequested)
        {
            var error = await RunSession();
            if (quit.IsCancellationRequested || error == null)
                break;
            var audioFailure = audio.Failure;
            if (audioFailure != null && (isFile || ++audioFailures >= MaxAudioFailures))
                return await Fail($"audio output failed: {audioFailure.Message}");
            if (!connected)
                return await Fail($"Could not play '{input}': {error}");
            if (isFile)
                return await Fail($"Playback failed: {error}");
            status =
                audioFailure != null
                    ? $"Audio output failed: {audioFailure.Message}. Opening it again..."
                    : $"Connection lost: {error}. Reconnecting...";
            await Idle(Task.Delay(3000, quit.Token));
        }
        return 0;

        async Task<int> Fail(string message)
        {
            screen.Dispose();
            await Console.Error.WriteLineAsync(message);
            return 1;
        }

        void UpdateBar(string? title, bool zenOn)
        {
            string? overlayText = Volatile.Read(ref overlay) ? Stats.Overlay : null;
            var inputs = (
                audio.Muted,
                audio.Volume,
                WindowPin.OnTop,
                title,
                status,
                zenOn,
                screen.Columns,
                overlayText
            );
            if (bar != null && inputs.Equals(barInputs))
                return;
            barInputs = inputs;
            bar = ControlBar(audio, title, status, zenOn, screen.Columns, overlayText);
            screen.SetBar(bar);
        }

        ViewRequest CheckSize()
        {
            if (
                Volatile.Read(ref checkSize)
                || sizeChecked.Elapsed.TotalSeconds >= SizeCheckSeconds
            )
            {
                Volatile.Write(ref checkSize, false);
                sizeChecked.Restart();
                screen.UpdateSize();
            }
            return screen.View;
        }

        double OfferZen(ViewRequest view)
        {
            bool zenOn = Volatile.Read(ref zen);
            if (!zenOn && !stage.Showing(Layer.Zen))
            {
                (zenClock, zenShown, zenView) = (null, -1, null);
                return double.PositiveInfinity;
            }
            zenLoop ??= ZenLoop.Load();
            zenClock ??= Stopwatch.StartNew();
            double t = zenClock.Elapsed.TotalSeconds * zenLoop.Fps;
            int index = (int)(t % zenLoop.Frames.Length);
            if (index != zenShown || view != zenView || zenOn && !stage.Has(Layer.Zen))
                stage.Offer(Layer.Zen, zenLoop.Draw(index, view.Cols, view.Rows, ZenMargin));
            (zenShown, zenView) = (index, view);
            return (Math.Floor(t) + 1 - t) * 1000 / zenLoop.Fps;
        }

        async Task Idle(Task work)
        {
            _ = work.ContinueWith(_ => Wake(), TaskScheduler.Default);
            while (!work.IsCompleted && !quit.IsCancellationRequested)
            {
                var view = CheckSize();
                UpdateBar(null, Volatile.Read(ref zen));
                stage.Paused = !Volatile.Read(ref focused);
                double waitMs = OfferZen(view);
                waitMs = Math.Min(
                    waitMs,
                    stage.Show(Volatile.Read(ref zen) ? Layer.Zen : Layer.Wall, view)
                );
                try
                {
                    await wake.WaitAsync(
                        TimeSpan.FromMilliseconds(Math.Clamp(waitMs, MinWaitMs, MaxWaitMs)),
                        quit.Token
                    );
                }
                catch (OperationCanceledException) { }
            }
        }

        static (string, bool)[] TopKey()
        {
            if (!WindowPin.CanKeepOnTop)
                return [];
            return WindowPin.OnTop
                ? [("bo", false), ("t", true), ("tom | ", false)]
                : [("t", true), ("op | ", false)];
        }

        static (string, bool)[][] ControlBar(
            AudioOutput audio,
            string? title,
            string? status,
            bool zenOn,
            int columns,
            string? overlay
        )
        {
            (string, bool)[] controls =
            [
                ($" volume {(audio.Muted ? 0 : audio.Volume * 100):0}% +/- | ", false),
                (audio.Muted ? "un" : "", false),
                ("m", true),
                ("ute | ", false),
                .. TopKey(),
                .. (
                    WindowPin.CanRemoveBorder
                        ? (ReadOnlySpan<(string, bool)>)[("b", true), ("order | ", false)]
                        : []
                ),
                (zenOn ? "un" : "", false),
                ("z", true),
                ("en | ", false),
                ("q", true),
                ("uit ", false),
            ];
            int room = columns - 6 - " ♫ ".Length - 1;
            var text = status ?? title;
            (string, bool)[][] extra =
                overlay == null
                    ? []
                    :
                    [
                        [(overlay, false)],
                    ];
            if (text == null || room < 8)
                return [.. extra, controls];
            if (text.Length > room)
                text = TerminalRenderer.Cut(text, room - 1).TrimEnd() + "…";
            return
            [
                .. extra,
                status != null
                    ? [($" {text} ", false)]
                    : [(" ", false), ("♫", true), ($" {text} ", false)],
                controls,
            ];
        }

        async Task<string?> RunSession()
        {
            var resolve = StreamSource.ResolveAsync(input, StreamHeight, quit.Token);
            await Idle(resolve);
            MediaUrls urls;
            try
            {
                urls = await resolve;
            }
            catch (OperationCanceledException)
            {
                return "cancelled";
            }
            catch (Exception e)
            {
                return e.Message;
            }

            try
            {
                audio.Restart(urls.AudioUrl is null ? 0 : AudioReserveSeconds);
            }
            catch (Exception e)
            {
                return e.Message;
            }

            using var session = CancellationTokenSource.CreateLinkedTokenSource(quit.Token);
            var frames = new FrameQueue((int)Math.Ceiling(fps * VideoQueueSeconds), Wake);
            target.Set(screen.View);
            target.Due = double.NaN;

            var decoders = new List<MediaDecoder>();
            if (urls.AudioUrl is null)
                decoders.Add(new MediaDecoder(urls.VideoUrl, frames, audio, target, session.Token));
            else
            {
                decoders.Add(new MediaDecoder(urls.VideoUrl, frames, null, target, session.Token));
                decoders.Add(new MediaDecoder(urls.AudioUrl, null, audio, target, session.Token));
            }
            var videoDecoder = decoders[0];
            foreach (var d in decoders)
                d.Start();

            var wall = Stopwatch.StartNew();
            double offset = double.NaN;
            double wallBase = double.NaN;
            double smoothed = double.NaN;
            double lastWall = 0;
            double waitedMs = 0;
            Stopwatch? ended = null,
                playedOut = null;

            try
            {
                while (!session.IsCancellationRequested)
                {
                    if (decoders.FirstOrDefault(d => d.Finished) is { } done)
                    {
                        if (done.Error != null || !isFile)
                            return done.Error ?? "stream ended";
                        if (decoders.All(d => d.Finished))
                        {
                            if (ended == null)
                            {
                                ended = Stopwatch.StartNew();
                                audio.Finish();
                            }
                            if (audio.Failure is { } failure)
                                return failure.Message;
                            if (playedOut == null && audio.Drained)
                                playedOut = Stopwatch.StartNew();
                            if (
                                playedOut != null
                                    && (
                                        frames.Count == 0
                                        || !target.Visible
                                        || playedOut.Elapsed.TotalSeconds > PlayOutSeconds
                                    )
                                || ended.Elapsed.TotalSeconds
                                    > AudioReserveSeconds + 2 * PlayOutSeconds
                            )
                                return null;
                        }
                    }

                    var view = CheckSize();
                    if (view != target.View)
                        target.Set(view);

                    VideoFrame? show = null;
                    double now = wall.Elapsed.TotalSeconds;
                    double rawClock = audio.Clock;
                    double clock = SmoothClock(rawClock, now, ref smoothed, ref lastWall);
                    if (!double.IsNaN(clock) && !double.IsNaN(offset))
                        target.Due = clock + offset;
                    else if (!double.IsNaN(wallBase))
                        target.Due = now + wallBase;
                    else
                        target.Due = double.NaN;
                    if (!target.Visible)
                        frames.Clear();
                    while (frames.TryPeek(out var f) && f != null)
                    {
                        if (double.IsNaN(f.Pts))
                        {
                            frames.TryTake(out show);
                            continue;
                        }
                        double due;
                        if (double.IsNaN(clock))
                        {
                            if (double.IsNaN(wallBase))
                                wallBase = f.Pts - now;
                            due = now + wallBase;
                        }
                        else
                        {
                            if (double.IsNaN(offset))
                                offset = Math.Abs(f.Pts - clock) > 5 ? f.Pts - clock : 0;
                            due = clock + offset;
                        }
                        if (f.Pts > due)
                            break;
                        frames.TryTake(out show);
                    }

                    if (show != null && show.View == view)
                        stage.Offer(Layer.Video, show.Cells, show.CrabCells);
                    if (show != null || !double.IsNaN(clock))
                        (connected, status) = (true, null);
                    if (!double.IsNaN(rawClock))
                        audioFailures = 0;

                    bool zenOn = Volatile.Read(ref zen);
                    UpdateBar(zenOn ? null : videoDecoder.Title ?? TitlePending, zenOn);
                    double waitMs = OfferZen(view);
                    stage.Paused = !Volatile.Read(ref focused);
                    var want = zenOn ? Layer.Zen : Layer.Video;
                    long draws = screen.Draws;
                    waitMs = Math.Clamp(
                        Math.Min(waitMs, stage.Show(want, view)),
                        MinWaitMs,
                        MaxWaitMs
                    );
                    if (show != null && show.View == view && screen.Draws != draws)
                    {
                        var (build, write, bytes, cells) = screen.LastDraw;
                        Stats.Draw(
                            show.Pts,
                            clock,
                            rawClock,
                            target.Due,
                            build,
                            write,
                            bytes,
                            cells,
                            waitedMs
                        );
                        waitedMs = 0;
                    }
                    Stats.Tick(audio.QueuedSeconds, Volatile.Read(ref overlay));
                    if (
                        target.Visible
                        && !double.IsNaN(target.Due)
                        && frames.TryPeek(out var head)
                        && head != null
                        && !double.IsNaN(head.Pts)
                    )
                        waitMs = Math.Min(
                            waitMs,
                            Math.Clamp((head.Pts - target.Due) * 1000, MinWaitMs, MaxWaitMs)
                        );
                    long waitStart = Stopwatch.GetTimestamp();
                    try
                    {
                        await wake.WaitAsync(TimeSpan.FromMilliseconds(waitMs), session.Token);
                    }
                    catch (OperationCanceledException) { }
                    waitedMs += Stats.Ms(Stopwatch.GetTimestamp() - waitStart);
                }
                return "cancelled";
            }
            finally
            {
                await session.CancelAsync();
                foreach (var d in decoders)
                    d.Dispose();
                frames.Clear();
            }
        }
    }
}
