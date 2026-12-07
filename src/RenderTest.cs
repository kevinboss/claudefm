using System.Diagnostics;
using System.Text.Json;

namespace ClaudeFm;

sealed record ClipMetrics(double Held, double Flicker, double Wobble, double Ghost, double Halo, double Dropout, double Ms);

static class RenderTest
{
    const double WarmUp = 2;
    const int SheetFrames = 12;
    const int GhostReach = 2;
    const int Align = 2;
    const int Reach = 4;
    const int MinPart = 5;
    const float CrabColour = 36;
    const int SceneGap = 6;
    const double SceneShare = 0.001;

    /// <summary>
    /// Plays <paramref name="path"/> through the full video pipeline at <paramref name="cols"/> x <paramref name="rows"/> cells,
    /// as fast as it decodes, and measures the drawn crab. When <paramref name="sheet"/> is set, writes the cells of 12 frames from the
    /// middle of the clip there as JSON; when <paramref name="dump"/> is set, writes every frame's scene samples and cells
    /// into that folder for the training tools.
    /// </summary>
    public static ClipMetrics Run(string path, int cols, int rows, string? sheet, string? dump)
    {
        var target = new VideoTarget { Fps = 15, Measure = true, Dump = dump != null };
        target.Set(new ViewRequest(cols, rows, 2.0));
        var queue = new FrameQueue(4);
        using var cts = new CancellationTokenSource();
        var decoder = new MediaDecoder(path, queue, null, target, cts.Token);
        var frames = new List<VideoFrame>();
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        decoder.Start();
        while (true)
        {
            if (queue.TryTake(out var f)) { frames.Add(f!); continue; }
            if (decoder.Finished)
            {
                while (queue.TryTake(out f)) frames.Add(f!);
                break;
            }
            Thread.Sleep(1);
        }
        double cpuMs = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds;
        cts.Cancel();
        decoder.Dispose();
        if (decoder.Error != null) throw new InvalidOperationException($"{path}: {decoder.Error}");
        if (frames.Count == 0) throw new InvalidOperationException($"{path}: no frames");

        double start = frames[0].Pts + WarmUp;
        var used = frames.Where(f => f.Pts >= start).ToList();
        if (used.Count == 0) used = frames;

        int held = used.Count(f => f.Sprite == null);
        var changes = new List<double>();
        for (int i = 1; i < used.Count; i++)
            if (used[i - 1].Sprite is { } a && used[i].Sprite is { } b) changes.Add(Change(a, b));
        double ghost = used.Select(Ghost).Average();

        if (sheet != null) WriteSheet(sheet, used, cols, rows);
        if (dump != null) WriteDump(Path.Combine(dump, $"{Path.GetFileNameWithoutExtension(path)}@{cols}x{rows}.bin"), frames, cols, rows);
        return new ClipMetrics(
            Held: 100.0 * held / used.Count,
            Flicker: changes.Count > 0 ? 100 * changes.Average() : 0,
            Wobble: Wobble(used),
            Ghost: ghost,
            Halo: used.Average(f => (double)f.Halo / (AsciiAnalyzer.SamplesX * AsciiAnalyzer.SamplesY)),
            Dropout: Dropout(used),
            Ms: cpuMs / frames.Count);
    }

    static int CrabAt(CrabSprite s, int c, int r) =>
        c < s.Coloured.C0 - Reach || c > s.Coloured.C1 + Reach || r < s.Coloured.R0 - Reach || r > s.Coloured.R1 + Reach ? -1 : s.At(c, r);

    static (int X, int Y) Centre(CrabSprite s) => ((s.Coloured.C0 + s.Coloured.C1) / 2, (s.Coloured.R0 + s.Coloured.R1) / 2);

    static double Change(CrabSprite a, CrabSprite b)
    {
        var (ax, ay) = Centre(a);
        var (bx, by) = Centre(b);
        double best = 1;
        for (int sy = -Align; sy <= Align; sy++)
            for (int sx = -Align; sx <= Align; sx++)
                best = Math.Min(best, Change(a, b, ax, ay, bx + sx, by + sy));
        return best;
    }

    static double Change(CrabSprite a, CrabSprite b, int ax, int ay, int bx, int by)
    {
        int union = 0, differ = 0;
        for (int r = Math.Min(-ay, -by); r <= Math.Max(a.Rows - ay, b.Rows - by); r++)
            for (int c = Math.Min(-ax, -bx); c <= Math.Max(a.Cols - ax, b.Cols - bx); c++)
            {
                int ca = CrabAt(a, c + ax, r + ay), cb = CrabAt(b, c + bx, r + by);
                if (ca < 0 && cb < 0) continue;
                union++;
                if (ca < 0 || cb < 0 || Distance(ca, cb) > CrabColour) differ++;
            }
        return union == 0 ? 0 : (double)differ / union;
    }

    static double Wobble(List<VideoFrame> frames)
    {
        var shares = new List<double>();
        for (int i = 1; i < frames.Count; i++)
        {
            var (a, b) = (frames[i - 1], frames[i]);
            if (a.Sprite is not { } sa || b.Sprite == null) continue;
            var colours = sa.Colours.Where(c => c >= 0 && Saturation(c) > 45).Distinct().ToList();
            var crab = CrabCells(a.Cells, colours);
            if (crab.Count == 0) continue;
            double best = 1;
            for (int dy = -Align; dy <= Align; dy++)
                for (int dx = -Align; dx <= Align; dx++)
                {
                    int differ = 0;
                    foreach (int o in crab)
                    {
                        int x = o % a.Cells.Cols + dx, y = o / a.Cells.Cols + dy;
                        if (x < 0 || y < 0 || x >= b.Cells.Cols || y >= b.Cells.Rows) { differ++; continue; }
                        int q = y * b.Cells.Cols + x;
                        if (a.Cells.Chars[o] != b.Cells.Chars[q] || Distance(a.Cells.Fg[o], b.Cells.Fg[q]) > CrabColour
                            || Distance(a.Cells.Bg[o], b.Cells.Bg[q]) > CrabColour) differ++;
                    }
                    best = Math.Min(best, (double)differ / crab.Count);
                }
            shares.Add(best);
        }
        return shares.Count > 0 ? 100 * shares.Average() : 0;
    }

    static List<int> CrabCells(CellFrame cells, List<int> colours)
    {
        var list = new List<int>();
        for (int o = 0; o < cells.Chars.Length; o++)
            if (colours.Any(c => Distance(c, cells.Bg[o]) < CrabColour || cells.Chars[o] != ' ' && Distance(c, cells.Fg[o]) < CrabColour))
                list.Add(o);
        return list;
    }

    static double Ghost(VideoFrame f)
    {
        if (f.Sprite is not { } s || f.CrabCells is not { } box) return 0;
        var cells = f.Cells;
        bool Far(int x, int y) => x < box.X0 - SceneGap || x > box.X1 + SceneGap || y < box.Y0 - SceneGap || y > box.Y1 + SceneGap;
        bool Matches(int c, int o) => Distance(c, cells.Bg[o]) < CrabColour || cells.Chars[o] != ' ' && Distance(c, cells.Fg[o]) < CrabColour;
        var colours = s.Colours.Where(c => c >= 0 && Saturation(c) > 45).Distinct().Where(c =>
        {
            int far = 0, hits = 0;
            for (int y = 0; y < cells.Rows; y++)
                for (int x = 0; x < cells.Cols; x++)
                    if (Far(x, y)) { far++; if (Matches(c, y * cells.Cols + x)) hits++; }
            return far == 0 || hits < far * SceneShare;
        }).ToList();
        if (colours.Count == 0) return 0;
        int count = 0;
        for (int y = Math.Max(box.Y0 - GhostReach, 0); y <= Math.Min(box.Y1 + GhostReach, cells.Rows - 1); y++)
            for (int x = Math.Max(box.X0 - GhostReach, 0); x <= Math.Min(box.X1 + GhostReach, cells.Cols - 1); x++)
            {
                if (x >= box.X0 && x <= box.X1 && y >= box.Y0 && y <= box.Y1) continue;
                int o = y * cells.Cols + x;
                if (colours.Any(c => Matches(c, o))) count++;
            }
        return count;
    }

    static IEnumerable<int> Crab(CrabSprite s)
    {
        for (int r = 0; r < s.Rows; r++)
            for (int c = 0; c < s.Cols; c++)
                if (CrabAt(s, c, r) is >= 0 and var v) yield return v;
    }

    static double Dropout(List<VideoFrame> frames)
    {
        var read = frames.Where(f => f.Sprite != null).ToList();
        var totals = new Dictionary<int, int>();
        foreach (var f in read)
            foreach (int c in Crab(f.Sprite!))
                totals[c] = totals.GetValueOrDefault(c) + 1;
        var classes = new List<int>();
        var classOf = new Dictionary<int, int>();
        foreach (var (c, _) in totals.OrderByDescending(kv => kv.Value))
        {
            int j = classes.FindIndex(k => Distance(k, c) < CrabColour);
            if (j < 0) { j = classes.Count; classes.Add(c); }
            classOf[c] = j;
        }
        var counts = new int[classes.Count, read.Count];
        for (int i = 0; i < read.Count; i++)
            foreach (int c in Crab(read[i].Sprite!))
                counts[classOf[c], i]++;
        double events = 0, checks = 0;
        for (int j = 0; j < classes.Count; j++)
        {
            var n = Enumerable.Range(0, read.Count).Select(i => counts[j, i]).ToArray();
            int median = n.Order().ElementAt(n.Length / 2);
            if (median < MinPart) continue;
            int drops = n.Count(v => v < median / 2.0);
            checks += (double)n.Length * median;
            events += (double)drops * median;
        }
        return checks == 0 ? 0 : 100.0 * events / checks;
    }

    const int DumpVersion = 2;

    static void WriteDump(string file, List<VideoFrame> frames, int cols, int rows)
    {
        using var w = new BinaryWriter(File.Create(file));
        w.Write(-DumpVersion); w.Write(cols); w.Write(rows); w.Write(frames.Count);
        foreach (var f in frames)
        {
            w.Write(f.Pts); w.Write(f.Crop.X); w.Write(f.Crop.Y); w.Write(f.Crop.W); w.Write(f.Crop.H);
            w.Write(f.Samples!);
            foreach (int c in f.Cells.Chars) w.Write(c);
            foreach (int c in f.Cells.Fg) w.Write(c);
            foreach (int c in f.Cells.Bg) w.Write(c);
            foreach (bool d in f.Drawn!) w.Write(d);
            var m = f.Map;
            w.Write(m.CropX); w.Write(m.CropY); w.Write(m.ScaleX); w.Write(m.ScaleY); w.Write(m.OffsetX); w.Write(m.OffsetY);
            w.Write(f.RowOffsets!.Length);
            foreach (double o in f.RowOffsets) w.Write(o);
            var s = f.Sprite;
            w.Write(s == null ? 0 : 1);
            if (s == null) continue;
            w.Write(s.Pitch); w.Write(s.OriginX); w.Write(s.OriginY); w.Write(s.Cols); w.Write(s.Rows);
            foreach (int c in s.Colours) w.Write(c);
        }
    }

    static void WriteSheet(string file, List<VideoFrame> frames, int cols, int rows)
    {
        int first = Math.Max(frames.Count / 2 - SheetFrames / 2, 0);
        var pick = frames.Skip(first).Take(SheetFrames).Select(f => new
        {
            pts = f.Pts,
            crab = f.CrabCells is { } b ? new[] { b.X0, b.Y0, b.X1, b.Y1 } : null,
            chars = f.Cells.Chars,
            fg = f.Cells.Fg,
            bg = f.Cells.Bg,
        });
        File.WriteAllText(file, JsonSerializer.Serialize(new { cols, rows, frames = pick }));
    }

    static float Distance(int a, int b)
    {
        int dr = (a >> 16 & 255) - (b >> 16 & 255), dg = (a >> 8 & 255) - (b >> 8 & 255), db = (a & 255) - (b & 255);
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }

    static int Saturation(int c) =>
        Math.Max(c >> 16 & 255, Math.Max(c >> 8 & 255, c & 255)) - Math.Min(c >> 16 & 255, Math.Min(c >> 8 & 255, c & 255));
}
