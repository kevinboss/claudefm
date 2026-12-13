using System.ComponentModel;
using Spectre.Console.Cli;

namespace ClaudeFm;

sealed class ZenCommand : Command<ZenCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "<recording>")]
        [Description("Recording of the stream to take the loop from")]
        public string Recording { get; init; } = "";

        [CommandOption("--from <SECONDS>")]
        [Description("Start of the range to search, in seconds from the recording's first frame")]
        [DefaultValue(0.0)]
        public double From { get; init; }

        [CommandOption("--seconds <N>")]
        [Description("Length of the range to search")]
        [DefaultValue(10.0)]
        public double Seconds { get; init; } = 10;

        [CommandOption("-o|--output <PATH>")]
        [Description("File to write")]
        [DefaultValue("src/zen.bin")]
        public string Output { get; init; } = "src/zen.bin";
    }

    const int Fps = 15;
    const int Cols = 120,
        Rows = 34;
    const int Reach = 6;
    const double PitchSpread = 0.05;
    const double PoseColour = 16;
    const double PoseGap = 0.02;
    const int MinPoseFrames = 3;
    const int PaperLuma = 200;
    const int PaperSpread = 80;
    const double SameColour = 20;
    const double MinLoopSeconds = 3;
    const int SeamSmooth = 2;
    const double PeriodSlack = 0.0005;

    /// <summary>
    /// Decodes the recording as the render test does at 120 x 34, cuts the crab out of every drawn frame in the given
    /// range, sorts the frames into the crab's poses, draws each frame as its pose's typical squares, finds the period
    /// after which the sequence of poses repeats and writes one period as a zen loop. Returns 0 on success and 1 when
    /// the recording cannot be read or the range holds too few frames with the crab.
    /// </summary>
    public override int Execute(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken
    )
    {
        try
        {
            FFmpegLoader.Init();
            var sprites = Decode(settings.Recording, settings.From, settings.Seconds);
            if (sprites.Count < 4)
                throw new InvalidOperationException(
                    $"only {sprites.Count} frames with a crab in the range"
                );
            var crabs = Cut(sprites);
            var (width, height, grids) = Frame(crabs);
            var (poses, members) = Poses(grids, width, height);
            Steady(members);
            var (palette, images) = Quantise(poses);
            var frames = members.Select(p => images[p]).ToArray();
            var (first, end, seam, step) = FindLoop(frames, width * height);
            var loop = new ZenLoop(width, height, Fps, palette, frames[first..end]);
            using (var file = File.Create(settings.Output))
                loop.Write(file);
            Console.WriteLine(
                $"{sprites.Count} frames, {crabs.Count} on the common grid, {width} x {height} squares, {palette.Length} colours"
            );
            var used = members[first..end].Distinct().Order().ToList();
            Console.WriteLine($"{poses.Count} poses, {used.Count} in the loop");
            foreach (int p in used)
                Console.WriteLine(
                    $"  pose {p}: {members.Count(m => m == p)} frames, {members[first..end].Count(m => m == p)} in the loop, {images[p].Count(v => v != 0)} squares"
                );
            Console.WriteLine(
                $"loop: frames {first} to {end - 1} ({settings.From + (double)first / Fps:0.00} s to {settings.From + (double)end / Fps:0.00} s, {(double)(end - first) / Fps:0.00} s)"
            );
            Console.WriteLine(
                $"seam difference {100 * step:0.00}% of the squares, {100 * seam:0.00}% averaged over {2 * SeamSmooth + 1} frames around it"
            );
            Console.WriteLine(
                $"wrote {settings.Output}, {new FileInfo(settings.Output).Length} bytes"
            );
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"Could not make the zen loop: {e.Message}");
            return 1;
        }
    }

    static List<CrabSprite> Decode(string path, double from, double seconds)
    {
        var target = new VideoTarget { Fps = Fps };
        target.Set(new ViewRequest(Cols, Rows, 2.0));
        var queue = new FrameQueue(4);
        using var cts = new CancellationTokenSource();
        var decoder = new MediaDecoder(path, queue, null, target, cts.Token);
        var sprites = new List<CrabSprite>();
        double start = double.NaN;
        decoder.Start();
        while (true)
        {
            if (queue.TryTake(out var f))
            {
                if (double.IsNaN(start))
                    start = f!.Pts;
                double t = f!.Pts - start;
                if (t >= from && t < from + seconds && f.Sprite != null)
                    sprites.Add(f.Sprite);
                continue;
            }
            if (decoder.Finished && !queue.TryPeek(out _))
                break;
            Thread.Sleep(1);
        }
        cts.Cancel();
        decoder.Dispose();
        if (decoder.Error != null)
            throw new InvalidOperationException(decoder.Error);
        return sprites;
    }

    static List<Dictionary<(int X, int Y), int>> Cut(List<CrabSprite> sprites)
    {
        var pitches = sprites.Select(s => s.Pitch).Order().ToList();
        double pitch = pitches[pitches.Count / 2];
        var anchor = sprites.First(s => Math.Abs(s.Pitch - pitch) <= pitch * PitchSpread);
        var crabs = new List<Dictionary<(int X, int Y), int>>();
        foreach (var s in sprites)
        {
            if (Math.Abs(s.Pitch - pitch) > pitch * PitchSpread)
                continue;
            int dx = (int)Math.Round((s.OriginX - anchor.OriginX) / s.Pitch),
                dy = (int)Math.Round((s.OriginY - anchor.OriginY) / s.Pitch);
            crabs.Add(Squares(s).ToDictionary(p => (p.Key.X + dx, p.Key.Y + dy), p => p.Value));
        }
        return crabs;
    }

    static Dictionary<(int X, int Y), int> Squares(CrabSprite s)
    {
        var (c0, c1, r0, r1) = s.Coloured;
        var keep = new bool[s.Cols * s.Rows];
        var open = new Stack<(int, int)>();
        for (int row = 0; row < s.Rows; row++)
        for (int col = 0; col < s.Cols; col++)
            if (
                s.At(col, row) is var c
                && c >= 0
                && PixelArt.Saturation(c) > PixelArt.MinSaturation
            )
            {
                keep[row * s.Cols + col] = true;
                open.Push((col, row));
            }
        while (open.Count > 0)
        {
            var (col, row) = open.Pop();
            for (int y = row - 1; y <= row + 1; y++)
            for (int x = col - 1; x <= col + 1; x++)
            {
                if (
                    x < c0 - Reach
                    || x > c1 + Reach
                    || y < r0 - Reach
                    || y > r1 + Reach
                    || s.At(x, y) < 0
                    || keep[y * s.Cols + x]
                )
                    continue;
                keep[y * s.Cols + x] = true;
                open.Push((x, y));
            }
        }
        var squares = new Dictionary<(int, int), int>();
        for (int i = 0; i < keep.Length; i++)
            if (keep[i])
                squares[(i % s.Cols, i / s.Cols)] = s.Colours[i];
        return squares;
    }

    static (int Width, int Height, List<int[]> Grids) Frame(
        List<Dictionary<(int X, int Y), int>> crabs
    )
    {
        var keys = crabs.SelectMany(p => p.Keys).ToList();
        if (keys.Count == 0)
            throw new InvalidOperationException(
                "no frame in the range shows a coloured square of the crab"
            );
        int x0 = keys.Min(k => k.X),
            x1 = keys.Max(k => k.X),
            y0 = keys.Min(k => k.Y),
            y1 = keys.Max(k => k.Y);
        int w = x1 - x0 + 1,
            h = y1 - y0 + 1;
        var grids = crabs
            .Select(p =>
            {
                var g = new int[w * h];
                Array.Fill(g, -1);
                foreach (var ((x, y), c) in p)
                    g[(y - y0) * w + x - x0] = c;
                return g;
            })
            .ToList();
        return (w, h, grids);
    }

    static (List<int[]> Poses, int[] Members) Poses(List<int[]> grids, int width, int height)
    {
        var poses = new List<int[]>();
        var members = new int[grids.Count];
        for (int f = 0; f < grids.Count; f++)
        {
            int at = Nearest(poses, grids[f], out double gap);
            if (at < 0 || gap > PoseGap)
            {
                poses.Add(grids[f]);
                at = poses.Count - 1;
            }
            members[f] = at;
        }
        poses = Images(grids, members, poses.Count, width, height);
        for (int f = 0; f < grids.Count; f++)
        {
            int at = Nearest(poses, grids[f], out double gap);
            if (gap <= PoseGap)
                members[f] = at;
        }
        poses = Images(grids, members, poses.Count, width, height);
        while (true)
        {
            var counts = new int[poses.Count];
            foreach (int m in members)
                counts[m]++;
            var small = Enumerable
                .Range(0, poses.Count)
                .Where(p => counts[p] > 0 && counts[p] < MinPoseFrames)
                .OrderBy(p => counts[p])
                .ToList();
            if (small.Count == 0 || counts.Count(c => c > 0) < 2)
                break;
            IReadOnlyList<int[]?> others = poses
                .Select((image, p) => p != small[0] && counts[p] > 0 ? image : null)
                .ToList();
            for (int f = 0; f < grids.Count; f++)
                if (members[f] == small[0])
                    members[f] = Nearest(others, grids[f], out _);
        }
        var live = members.Distinct().Order().ToList();
        var renumber = live.Select((p, i) => (p, i)).ToDictionary(e => e.p, e => e.i);
        for (int f = 0; f < members.Length; f++)
            members[f] = renumber[members[f]];
        return (Images(grids, members, live.Count, width, height), members);
    }

    static int Nearest(IReadOnlyList<int[]?> poses, int[] grid, out double gap)
    {
        int best = -1;
        gap = double.MaxValue;
        for (int p = 0; p < poses.Count; p++)
        {
            if (poses[p] is not { } image)
                continue;
            double d = Difference(image, grid);
            if (d < gap)
                (best, gap) = (p, d);
        }
        return best;
    }

    static double Difference(int[] a, int[] b)
    {
        int union = 0,
            differ = 0;
        for (int i = 0; i < a.Length; i++)
        {
            if (a[i] < 0 && b[i] < 0)
                continue;
            union++;
            if (a[i] < 0 || b[i] < 0 || PixelArt.Distance(a[i], b[i]) > PoseColour)
                differ++;
        }
        return union == 0 ? 0 : (double)differ / union;
    }

    static List<int[]> Images(List<int[]> grids, int[] members, int count, int width, int height)
    {
        var images = new List<int[]>();
        for (int p = 0; p < count; p++)
        {
            var frames = Enumerable
                .Range(0, grids.Count)
                .Where(f => members[f] == p)
                .Select(f => grids[f])
                .ToList();
            var image = new int[width * height];
            for (int i = 0; i < image.Length; i++)
            {
                var read = frames.Select(g => g[i]).Where(c => c >= 0).ToList();
                bool shown = frames.Count > 0 && read.Count * 2 >= frames.Count;
                image[i] = shown ? Median(read) : -1;
            }
            for (int i = 0; i < image.Length; i++)
                if (image[i] >= 0 && Paper(image[i]))
                    image[i] = -1;
            images.Add(image);
        }
        return images;
    }

    static bool Paper(int c)
    {
        int r = c >> 16 & 255,
            g = c >> 8 & 255,
            b = c & 255;
        int luma = (r * 299 + g * 587 + b * 114) / 1000;
        return luma >= PaperLuma
            && Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) <= PaperSpread;
    }

    static int Median(List<int> colours)
    {
        int Channel(int shift)
        {
            var v = colours.Select(c => c >> shift & 255).Order().ToList();
            return v[v.Count / 2];
        }
        return Channel(16) << 16 | Channel(8) << 8 | Channel(0);
    }

    static void Steady(int[] members)
    {
        var before = (int[])members.Clone();
        for (int k = 1; k + 1 < members.Length; k++)
            if (before[k - 1] == before[k + 1])
                members[k] = before[k - 1];
    }

    static (int[] Palette, byte[][] Images) Quantise(List<int[]> poses)
    {
        var groups = poses
            .SelectMany(g => g)
            .Where(c => c >= 0)
            .GroupBy(c => c)
            .Select(g =>
                (
                    R: (double)(g.Key >> 16 & 255),
                    G: (double)(g.Key >> 8 & 255),
                    B: (double)(g.Key & 255),
                    N: g.Count(),
                    Colours: new List<int> { g.Key }
                )
            )
            .ToList();
        for (double merge = SameColour; ; merge *= 1.25)
        {
            while (groups.Count > 1)
            {
                (int A, int B, double D) closest = (0, 0, double.MaxValue);
                for (int a = 0; a < groups.Count; a++)
                for (int b = a + 1; b < groups.Count; b++)
                {
                    double dr = groups[a].R - groups[b].R,
                        dg = groups[a].G - groups[b].G,
                        db = groups[a].B - groups[b].B;
                    double d = Math.Sqrt(dr * dr + dg * dg + db * db);
                    if (d < closest.D)
                        closest = (a, b, d);
                }
                if (closest.D > merge)
                    break;
                var (x, y) = (groups[closest.A], groups[closest.B]);
                int n = x.N + y.N;
                groups[closest.A] = (
                    (x.R * x.N + y.R * y.N) / n,
                    (x.G * x.N + y.G * y.N) / n,
                    (x.B * x.N + y.B * y.N) / n,
                    n,
                    [.. x.Colours, .. y.Colours]
                );
                groups.RemoveAt(closest.B);
            }
            if (groups.Count > 255)
                continue;
            groups = groups.OrderByDescending(g => g.N).ToList();
            var palette = groups
                .Select(g =>
                    PixelArt.Pack(
                        (float)Math.Round(g.R),
                        (float)Math.Round(g.G),
                        (float)Math.Round(g.B)
                    )
                )
                .ToArray();
            var index = new Dictionary<int, byte>();
            for (int i = 0; i < groups.Count; i++)
                foreach (int c in groups[i].Colours)
                    index[c] = (byte)(i + 1);
            var images = poses
                .Select(g => g.Select(c => c < 0 ? (byte)0 : index[c]).ToArray())
                .ToArray();
            return (palette, images);
        }
    }

    static (int First, int End, double Seam, double Step) FindLoop(byte[][] frames, int squares)
    {
        int n = frames.Length;
        var d = new double[n, n];
        for (int a = 0; a < n; a++)
        for (int b = a; b < n; b++)
        {
            if (ReferenceEquals(frames[a], frames[b]))
                continue;
            int union = 0,
                differ = 0;
            for (int i = 0; i < squares; i++)
            {
                byte x = frames[a][i],
                    y = frames[b][i];
                if (x == 0 && y == 0)
                    continue;
                union++;
                if (x != y)
                    differ++;
            }
            d[a, b] = d[b, a] = union == 0 ? 0 : (double)differ / union;
        }
        int minLength = Math.Max(Math.Min((int)Math.Round(MinLoopSeconds * Fps), n / 2), 2);
        var repeat = new List<(int Length, double Mean)>();
        for (int length = minLength; length <= n / 2; length++)
        {
            double sum = 0;
            for (int i = 0; i + length < n; i++)
                sum += d[i, i + length];
            repeat.Add((length, sum / (n - length)));
        }
        int period =
            repeat.Count == 0
                ? n - 1
                : repeat.First(r => r.Mean <= repeat.Min(q => q.Mean) + PeriodSlack).Length;
        (int First, double Seam) best = (0, double.MaxValue);
        for (int first = 0; first + period < n; first++)
        {
            double sum = 0;
            int count = 0;
            for (int k = -SeamSmooth; k <= SeamSmooth; k++)
                if (first + k >= 0 && first + period + k < n)
                {
                    sum += d[first + k, first + period + k];
                    count++;
                }
            if (sum / count < best.Seam)
                best = (first, sum / count);
        }
        return (best.First, best.First + period, best.Seam, d[best.First, best.First + period]);
    }
}
