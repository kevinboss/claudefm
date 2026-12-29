using System.Diagnostics;
using System.Text.Json;

namespace ClaudeFm;

sealed record ClipMetrics(
    double Held,
    double Flicker,
    double Wobble,
    double Ghost,
    double Halo,
    double Dropout,
    double Leftover,
    double Stale,
    double Ms
);

static class RenderTest
{
    const double WarmUp = 2;
    const int SheetFrames = 12;
    const int GhostReach = 2;
    const int Align = 2;
    const int Reach = 4;
    const int MinPart = 5;
    const double MaxGap = 1;
    const float CrabColour = 36;
    const float FlatSpread = 24;
    const int FullBlock = 0x2588;
    const int StillDifference = 8;
    const int SceneGap = 6;
    const double SceneShare = 0.001;

    /// <summary>
    /// Plays <paramref name="path"/> through the full video pipeline at <paramref name="cols"/> x <paramref name="rows"/> cells,
    /// as fast as it decodes, and measures the drawn crab. When <paramref name="sheet"/> is set, writes the cells of 12 frames from the
    /// middle of the clip there as JSON; when <paramref name="dump"/> is set, writes every frame's scene samples and cells
    /// into that folder for the training tools.
    /// </summary>
    public static ClipMetrics Run(
        string path,
        int cols,
        int rows,
        string? sheet,
        string? dump,
        GlyphSet glyphs = GlyphSet.Quadrants
    )
    {
        var target = new VideoTarget
        {
            Fps = 15,
            Measure = true,
            Dump = dump != null,
            Glyphs = glyphs,
        };
        target.Set(new ViewRequest(cols, rows, 2.0));
        var queue = new FrameQueue(4);
        using var cts = new CancellationTokenSource();
        var decoder = new MediaDecoder(path, queue, null, target, cts.Token);
        var frames = new List<VideoFrame>();
        var cpu = Process.GetCurrentProcess().TotalProcessorTime;
        decoder.Start();
        while (true)
        {
            if (queue.TryTake(out var f))
            {
                frames.Add(f!);
                continue;
            }
            if (decoder.Finished)
            {
                while (queue.TryTake(out f))
                    frames.Add(f!);
                break;
            }
            Thread.Sleep(1);
        }
        double cpuMs = (Process.GetCurrentProcess().TotalProcessorTime - cpu).TotalMilliseconds;
        cts.Cancel();
        decoder.Dispose();
        if (decoder.Error != null)
            throw new InvalidOperationException($"{path}: {decoder.Error}");
        if (frames.Count == 0)
            throw new InvalidOperationException($"{path}: no frames");

        double start = frames[0].Pts + WarmUp;
        var used = frames.Where(f => f.Pts >= start).ToList();
        if (used.Count == 0)
            used = frames;

        int held = used.Count(f => f.Sprite == null);
        var changes = new List<double>();
        for (int i = 1; i < used.Count; i++)
            if (used[i - 1].Sprite is { } a && used[i].Sprite is { } b)
                changes.Add(Change(a, b));
        double ghost = used.Select(Ghost).Average();

        if (sheet != null)
            WriteSheet(sheet, used, cols, rows);
        if (dump != null)
            WriteDump(
                Path.Combine(dump, $"{Path.GetFileNameWithoutExtension(path)}@{cols}x{rows}.bin"),
                frames,
                cols,
                rows
            );
        return new ClipMetrics(
            Held: 100.0 * held / used.Count,
            Flicker: changes.Count > 0 ? 100 * changes.Average() : 0,
            Wobble: Wobble(used),
            Ghost: ghost,
            Halo: used.Average(f =>
                (double)f.Halo / (AsciiAnalyzer.SamplesX * AsciiAnalyzer.SamplesY)
            ),
            Dropout: Dropout(used),
            Leftover: used.Average(Leftover),
            Stale: Stale(frames, start),
            Ms: cpuMs / frames.Count
        );
    }

    /// <summary>
    /// Returns the number of cells outside the drawn crab and within 4 cells of its box where the video is flat, yet
    /// the cell shows a visible character or a colour far from the video's.
    /// </summary>
    static double Leftover(VideoFrame f)
    {
        if (f.Source is not { } source || f.Drawn is not { } drawn)
            return 0;
        var (bx, by, bw, bh) = f.SourceBox;
        var cells = f.Cells;
        int line = bw * AsciiAnalyzer.SamplesX * 3,
            count = 0;
        for (int y = by; y < by + bh; y++)
        for (int x = bx; x < bx + bw; x++)
        {
            int o = y * cells.Cols + x;
            if (drawn[o])
                continue;
            int at =
                (y - by) * AsciiAnalyzer.SamplesY * line + (x - bx) * AsciiAnalyzer.SamplesX * 3;
            float r = 0,
                g = 0,
                b = 0;
            for (int sy = 0; sy < AsciiAnalyzer.SamplesY; sy++)
            for (int sx = 0; sx < AsciiAnalyzer.SamplesX; sx++)
            {
                int p = at + sy * line + sx * 3;
                (r, g, b) = (r + source[p], g + source[p + 1], b + source[p + 2]);
            }
            int n = AsciiAnalyzer.SamplesX * AsciiAnalyzer.SamplesY;
            int mean = PixelArt.Pack(r / n, g / n, b / n);
            bool flat = true;
            for (int sy = 0; sy < AsciiAnalyzer.SamplesY && flat; sy++)
            for (int sx = 0; sx < AsciiAnalyzer.SamplesX && flat; sx++)
            {
                int p = at + sy * line + sx * 3;
                flat =
                    Distance(mean, source[p] << 16 | source[p + 1] << 8 | source[p + 2])
                    <= FlatSpread;
            }
            if (!flat)
                continue;
            int ch = cells.Chars[o],
                fg = cells.Fg[o],
                bg = cells.Bg[o];
            bool full = ch == FullBlock;
            bool plain = full || ch == ' ' || Distance(fg, bg) < CrabColour;
            if (!plain || Distance(full ? fg : bg, mean) > CrabColour)
                count++;
        }
        return count;
    }

    /// <summary>
    /// Returns the percentage of cells in the crab's box, from <paramref name="start"/> on, that the terminal leaves
    /// showing something other than the frame, because <see cref="ScreenCache"/> skipped the change.
    /// </summary>
    static double Stale(List<VideoFrame> frames, double start)
    {
        var screen = new ScreenCache();
        long stale = 0,
            crab = 0;
        foreach (var f in frames)
        {
            var c = f.Cells;
            if (screen.Cols != c.Cols || screen.Rows != c.Rows)
                screen.Resize(c.Cols, c.Rows);
            screen.Begin(f.CrabCells);
            for (int row = 0; row < c.Rows; row++)
            for (int col = 0; col < c.Cols; col++)
            {
                int i = row * c.Cols + col;
                screen.Take(row, col, c.Chars[i], c.Fg[i], c.Bg[i]);
            }
            if (f.Pts < start || f.CrabCells is not var (x0, y0, x1, y1))
                continue;
            for (int row = y0; row <= y1; row++)
            for (int col = x0; col <= x1; col++)
            {
                int i = row * c.Cols + col;
                crab++;
                if (
                    screen.Chars[i] != c.Chars[i]
                    || screen.Bg[i] != c.Bg[i]
                    || c.Chars[i] != ' ' && screen.Fg[i] != c.Fg[i]
                )
                    stale++;
            }
        }
        return crab == 0 ? 0 : 100.0 * stale / crab;
    }

    static int CrabAt(CrabSprite s, int c, int r) =>
        c < s.Coloured.C0 - Reach
        || c > s.Coloured.C1 + Reach
        || r < s.Coloured.R0 - Reach
        || r > s.Coloured.R1 + Reach
            ? -1
            : s.At(c, r);

    static (int X, int Y) Centre(CrabSprite s) =>
        ((s.Coloured.C0 + s.Coloured.C1) / 2, (s.Coloured.R0 + s.Coloured.R1) / 2);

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
        int union = 0,
            differ = 0;
        for (int r = Math.Min(-ay, -by); r <= Math.Max(a.Rows - ay, b.Rows - by); r++)
        for (int c = Math.Min(-ax, -bx); c <= Math.Max(a.Cols - ax, b.Cols - bx); c++)
        {
            int ca = CrabAt(a, c + ax, r + ay),
                cb = CrabAt(b, c + bx, r + by);
            if (ca < 0 && cb < 0)
                continue;
            union++;
            if (ca < 0 || cb < 0 || Distance(ca, cb) > CrabColour)
                differ++;
        }
        return union == 0 ? 0 : (double)differ / union;
    }

    /// <summary>
    /// Returns the percentage of crab-coloured cells that change between frames while the video under them stays the
    /// same. It aligns each pair of frames by the shift of up to 2 cells that changes the fewest crab cells. Cells
    /// whose video changes are left out, so the crab's own animation does not count.
    /// </summary>
    static double Wobble(List<VideoFrame> frames)
    {
        var shares = new List<double>();
        for (int i = 1; i < frames.Count; i++)
        {
            var (a, b) = (frames[i - 1], frames[i]);
            if (a.Sprite is not { } sa || b.Sprite == null)
                continue;
            var colours = sa.Colours.Where(c => c >= 0 && Saturation(c) > 45).Distinct().ToList();
            var crab = CrabCells(a.Cells, colours);
            if (crab.Count == 0)
                continue;
            int bestDiffer = int.MaxValue,
                bestDx = 0,
                bestDy = 0;
            for (int dy = -Align; dy <= Align; dy++)
            for (int dx = -Align; dx <= Align; dx++)
            {
                int differ = crab.Count(o => Changed(a, b, o, dx, dy));
                if (differ < bestDiffer)
                    (bestDiffer, bestDx, bestDy) = (differ, dx, dy);
            }
            int still = 0,
                moved = 0;
            foreach (int o in crab)
            {
                if (!Still(a, b, o, bestDx, bestDy))
                    continue;
                still++;
                if (Changed(a, b, o, bestDx, bestDy))
                    moved++;
            }
            if (still > 0)
                shares.Add((double)moved / still);
        }
        return shares.Count > 0 ? 100 * shares.Average() : 0;
    }

    static bool Changed(VideoFrame a, VideoFrame b, int o, int dx, int dy)
    {
        int x = o % a.Cells.Cols + dx,
            y = o / a.Cells.Cols + dy;
        if (x < 0 || y < 0 || x >= b.Cells.Cols || y >= b.Cells.Rows)
            return true;
        int q = y * b.Cells.Cols + x;
        return a.Cells.Chars[o] != b.Cells.Chars[q]
            || Distance(a.Cells.Fg[o], b.Cells.Fg[q]) > CrabColour
            || Distance(a.Cells.Bg[o], b.Cells.Bg[q]) > CrabColour;
    }

    static bool Still(VideoFrame a, VideoFrame b, int o, int dx, int dy)
    {
        int x = o % a.Cells.Cols,
            y = o / a.Cells.Cols;
        if (
            !SourceAt(a, x, y, out int pa, out int lineA)
            || !SourceAt(b, x + dx, y + dy, out int pb, out int lineB)
        )
            return false;
        int total = 0;
        for (int sy = 0; sy < AsciiAnalyzer.SamplesY; sy++)
        for (int k = 0; k < AsciiAnalyzer.SamplesX * 3; k++)
            total += Math.Abs(a.Source![pa + sy * lineA + k] - b.Source![pb + sy * lineB + k]);
        return total < StillDifference * AsciiAnalyzer.SamplesX * AsciiAnalyzer.SamplesY * 3;
    }

    static bool SourceAt(VideoFrame f, int x, int y, out int offset, out int line)
    {
        var (bx, by, bw, bh) = f.SourceBox;
        line = bw * AsciiAnalyzer.SamplesX * 3;
        offset = ((y - by) * AsciiAnalyzer.SamplesY * bw + x - bx) * AsciiAnalyzer.SamplesX * 3;
        return f.Source != null && x >= bx && y >= by && x < bx + bw && y < by + bh;
    }

    static List<int> CrabCells(CellFrame cells, List<int> colours)
    {
        var list = new List<int>();
        for (int o = 0; o < cells.Chars.Length; o++)
            if (
                colours.Any(c =>
                    Distance(c, cells.Bg[o]) < CrabColour
                    || cells.Chars[o] != ' ' && Distance(c, cells.Fg[o]) < CrabColour
                )
            )
                list.Add(o);
        return list;
    }

    static double Ghost(VideoFrame f)
    {
        if (f.Sprite is not { } s || f.CrabCells is not { } box)
            return 0;
        var cells = f.Cells;
        bool Far(int x, int y) =>
            x < box.X0 - SceneGap
            || x > box.X1 + SceneGap
            || y < box.Y0 - SceneGap
            || y > box.Y1 + SceneGap;
        bool Matches(int c, int o) =>
            Distance(c, cells.Bg[o]) < CrabColour
            || cells.Chars[o] != ' ' && Distance(c, cells.Fg[o]) < CrabColour;
        var colours = s
            .Colours.Where(c => c >= 0 && Saturation(c) > 45)
            .Distinct()
            .Where(c =>
            {
                int far = 0,
                    hits = 0;
                for (int y = 0; y < cells.Rows; y++)
                for (int x = 0; x < cells.Cols; x++)
                    if (Far(x, y))
                    {
                        far++;
                        if (Matches(c, y * cells.Cols + x))
                            hits++;
                    }
                return far == 0 || hits < far * SceneShare;
            })
            .ToList();
        if (colours.Count == 0)
            return 0;
        int count = 0;
        for (
            int y = Math.Max(box.Y0 - GhostReach, 0);
            y <= Math.Min(box.Y1 + GhostReach, cells.Rows - 1);
            y++
        )
        for (
            int x = Math.Max(box.X0 - GhostReach, 0);
            x <= Math.Min(box.X1 + GhostReach, cells.Cols - 1);
            x++
        )
        {
            if (x >= box.X0 && x <= box.X1 && y >= box.Y0 && y <= box.Y1)
                continue;
            int o = y * cells.Cols + x;
            if (colours.Any(c => Matches(c, o)))
                count++;
        }
        return count;
    }

    static IEnumerable<int> Crab(CrabSprite s)
    {
        for (int r = 0; r < s.Rows; r++)
        for (int c = 0; c < s.Cols; c++)
            if (CrabAt(s, c, r) is >= 0 and var v)
                yield return v;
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
            if (j < 0)
            {
                j = classes.Count;
                classes.Add(c);
            }
            classOf[c] = j;
        }
        var counts = new int[classes.Count, read.Count];
        for (int i = 0; i < read.Count; i++)
            foreach (int c in Crab(read[i].Sprite!))
                counts[classOf[c], i]++;
        double events = 0,
            checks = 0;
        for (int j = 0; j < classes.Count; j++)
        {
            var n = Enumerable.Range(0, read.Count).Select(i => counts[j, i]).ToArray();
            var shown = n.Where(v => v > 0).Order().ToArray();
            if (shown.Length == 0)
                continue;
            int median = shown[shown.Length / 2];
            if (median < MinPart)
                continue;
            int first = Array.FindIndex(n, v => v >= median / 2.0),
                last = Array.FindLastIndex(n, v => v >= median / 2.0);
            int drops = 0;
            for (int i = first + 1; i < last; i++)
            {
                if (n[i] >= median / 2.0)
                    continue;
                int end = i;
                while (n[end + 1] < median / 2.0)
                    end++;
                if (read[end + 1].Pts - read[i - 1].Pts <= MaxGap)
                    drops += end - i + 1;
                i = end;
            }
            checks += (double)(last - first + 1) * median;
            events += (double)drops * median;
        }
        return checks == 0 ? 0 : 100.0 * events / checks;
    }

    const int DumpVersion = 2;

    static void WriteDump(string file, List<VideoFrame> frames, int cols, int rows)
    {
        using var w = new BinaryWriter(File.Create(file));
        w.Write(-DumpVersion);
        w.Write(cols);
        w.Write(rows);
        w.Write(frames.Count);
        foreach (var f in frames)
        {
            w.Write(f.Pts);
            w.Write(f.Crop.X);
            w.Write(f.Crop.Y);
            w.Write(f.Crop.W);
            w.Write(f.Crop.H);
            w.Write(f.Samples!);
            foreach (int c in f.Cells.Chars)
                w.Write(c);
            foreach (int c in f.Cells.Fg)
                w.Write(c);
            foreach (int c in f.Cells.Bg)
                w.Write(c);
            foreach (bool d in f.Drawn!)
                w.Write(d);
            var m = f.Map;
            w.Write(m.CropX);
            w.Write(m.CropY);
            w.Write(m.ScaleX);
            w.Write(m.ScaleY);
            w.Write(m.OffsetX);
            w.Write(m.OffsetY);
            w.Write(f.RowOffsets!.Length);
            foreach (double o in f.RowOffsets)
                w.Write(o);
            var s = f.Sprite;
            w.Write(s == null ? 0 : 1);
            if (s == null)
                continue;
            w.Write(s.Pitch);
            w.Write(s.OriginX);
            w.Write(s.OriginY);
            w.Write(s.Cols);
            w.Write(s.Rows);
            foreach (int c in s.Colours)
                w.Write(c);
        }
    }

    static void WriteSheet(string file, List<VideoFrame> frames, int cols, int rows)
    {
        int first = Math.Max(frames.Count / 2 - SheetFrames / 2, 0);
        var pick = frames
            .Skip(first)
            .Take(SheetFrames)
            .Select(f => new
            {
                pts = f.Pts,
                crab = f.CrabCells is { } b ? new[] { b.X0, b.Y0, b.X1, b.Y1 } : null,
                chars = f.Cells.Chars,
                fg = f.Cells.Fg,
                bg = f.Cells.Bg,
            });
        File.WriteAllText(
            file,
            JsonSerializer.Serialize(
                new
                {
                    cols,
                    rows,
                    frames = pick,
                }
            )
        );
    }

    static float Distance(int a, int b)
    {
        int dr = (a >> 16 & 255) - (b >> 16 & 255),
            dg = (a >> 8 & 255) - (b >> 8 & 255),
            db = (a & 255) - (b & 255);
        return MathF.Sqrt(dr * dr + dg * dg + db * db);
    }

    static int Saturation(int c) =>
        Math.Max(c >> 16 & 255, Math.Max(c >> 8 & 255, c & 255))
        - Math.Min(c >> 16 & 255, Math.Min(c >> 8 & 255, c & 255));
}
