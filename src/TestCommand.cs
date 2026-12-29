using System.ComponentModel;
using System.Text.Json;
using Spectre.Console;
using Spectre.Console.Cli;

namespace ClaudeFm;

sealed class TestCommand : Command<TestCommand.Settings>
{
    public sealed class Settings : CommandSettings
    {
        [CommandArgument(0, "[clips]")]
        [Description("Folder with the test recordings. Default: $CLAUDEFM_CLIPS")]
        public string? Clips { get; init; }

        [CommandOption("--size <SIZES>")]
        [Description("Terminal sizes as COLSxROWS, separated by commas")]
        [DefaultValue("58x55,120x34")]
        public string Sizes { get; init; } = "58x55,120x34";

        [CommandOption("--baseline <FILE>")]
        [Description("Metrics to compare against")]
        [DefaultValue("tests/baseline.json")]
        public string Baseline { get; init; } = "tests/baseline.json";

        [CommandOption("--update")]
        [Description("Write the measured metrics as the new baseline instead of comparing")]
        public bool Update { get; init; }

        [CommandOption("--sheets <DIR>")]
        [Description("Write 12 frames of every clip and size there, for tools/sheet.py")]
        public string? Sheets { get; init; }

        [CommandOption("--dump <DIR>")]
        [Description(
            "Write every frame's scene samples, cells, picture position and crab reading there, for the tools in tools/glyphs and tools/crab"
        )]
        public string? Dump { get; init; }

        [CommandOption("--only <NAME>")]
        [Description("Run only clips whose file name contains NAME")]
        public string? Only { get; init; }

        [CommandOption("--glyphs <SET>")]
        [Description("Block-drawing tier to render with: quadrants or half")]
        [DefaultValue("quadrants")]
        public string Glyphs { get; init; } = "quadrants";
    }

    static readonly string[] Names =
    [
        "held",
        "flicker",
        "wobble",
        "ghost",
        "halo",
        "dropout",
        "leftover",
        "stale",
        "ms",
    ];
    static readonly double[] Slack = [1, 1, 1, 0.3, 0.3, 1, 1, 0.3, 0];
    const int CpuMetric = 8;
    static readonly JsonSerializerOptions IndentedJson = new() { WriteIndented = true };

    /// <summary>
    /// Runs every clip at every size, prints the metrics next to the baseline, and returns 1 when a metric got worse
    /// than its baseline by more than 10% plus a small fixed amount (CPU time only warns), otherwise 0.
    /// </summary>
    public override int Execute(
        CommandContext context,
        Settings settings,
        CancellationToken cancellationToken
    )
    {
        string? dir = settings.Clips ?? Environment.GetEnvironmentVariable("CLAUDEFM_CLIPS");
        if (dir == null || !Directory.Exists(dir))
        {
            AnsiConsole.MarkupLine("[red]No clips folder: pass one or set CLAUDEFM_CLIPS.[/]");
            return 2;
        }
        if (Console.IsOutputRedirected)
            AnsiConsole.Profile.Width = 200;
        FFmpegLoader.Init();
        var clips = Directory
            .GetFiles(dir)
            .Where(f => f.EndsWith(".ts") || f.EndsWith(".mp4") || f.EndsWith(".mkv"))
            .Where(f => settings.Only == null || Path.GetFileName(f).Contains(settings.Only))
            .Order(StringComparer.Ordinal)
            .ToList();
        var sizes = new List<(int Cols, int Rows)>();
        foreach (var text in settings.Sizes.Split(','))
        {
            var p = text.Trim().Split('x');
            if (
                p.Length != 2
                || !int.TryParse(p[0], out int c)
                || !int.TryParse(p[1], out int r)
                || c < 1
                || r < 1
            )
            {
                AnsiConsole.MarkupLine(
                    $"[red]Bad --size value '{Markup.Escape(text)}': use COLSxROWS, for example 120x34.[/]"
                );
                return 2;
            }
            sizes.Add((c, r));
        }
        if (!GlyphSets.TryParse(settings.Glyphs, out var glyphs))
        {
            AnsiConsole.MarkupLine(
                $"[red]Bad --glyphs value '{Markup.Escape(settings.Glyphs)}': use quadrants or half.[/]"
            );
            return 2;
        }
        if (clips.Count == 0)
        {
            AnsiConsole.MarkupLine(
                settings.Only == null
                    ? $"[red]No clips (.ts, .mp4, .mkv) in {Markup.Escape(dir)}.[/]"
                    : $"[red]No clip in {Markup.Escape(dir)} matches --only {Markup.Escape(settings.Only)}.[/]"
            );
            return 2;
        }
        if (!settings.Update && !File.Exists(settings.Baseline))
        {
            AnsiConsole.MarkupLine(
                $"[red]Baseline file {Markup.Escape(settings.Baseline)} not found. Create it with --update.[/]"
            );
            return 2;
        }
        if (settings.Sheets != null)
            Directory.CreateDirectory(settings.Sheets);
        if (settings.Dump != null)
            Directory.CreateDirectory(settings.Dump);

        var baseline = File.Exists(settings.Baseline)
            ? JsonSerializer.Deserialize<Dictionary<string, double[]>>(
                File.ReadAllText(settings.Baseline)
            ) ?? new()
            : new Dictionary<string, double[]>();
        var measured = new SortedDictionary<string, double[]>(
            baseline,
            StringComparer.CurrentCulture
        );
        int worse = 0,
            failed = 0,
            unknown = 0;
        var table = new Table().AddColumn("clip");
        foreach (var name in Names)
            table.AddColumn(new TableColumn(name).RightAligned());

        foreach (var clip in clips)
        foreach (var (cols, rows) in sizes)
        {
            string key = $"{Path.GetFileNameWithoutExtension(clip)}@{cols}x{rows}";
            string? sheet =
                settings.Sheets != null ? Path.Combine(settings.Sheets, key + ".json") : null;
            ClipMetrics m;
            try
            {
                m = RenderTest.Run(clip, cols, rows, sheet, settings.Dump, glyphs);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                AnsiConsole.MarkupLine(
                    $"[red]{Markup.Escape(key)} failed: {Markup.Escape(e.Message)}[/]"
                );
                failed++;
                continue;
            }
            double[] values =
            [
                m.Held,
                m.Flicker,
                m.Wobble,
                m.Ghost,
                m.Halo,
                m.Dropout,
                m.Leftover,
                m.Stale,
                m.Ms,
            ];
            measured[key] = values.Select(v => Math.Round(v, 2)).ToArray();
            baseline.TryGetValue(key, out var b);
            if (b == null && !settings.Update)
                unknown++;
            var cells = new List<string> { key };
            for (int i = 0; i < values.Length; i++)
            {
                string text = $"{values[i]:0.00}";
                if (b != null && i < b.Length)
                {
                    bool bad = values[i] > b[i] * (i == CpuMetric ? 1.3 : 1.1) + Slack[i];
                    bool good = values[i] < b[i] * 0.9 - Slack[i];
                    if (bad && i != CpuMetric)
                        worse++;
                    string colour = "";
                    if (bad)
                        colour = i == CpuMetric ? "[yellow]" : "[red]";
                    else if (good)
                        colour = "[green]";
                    text =
                        $"{colour}{values[i]:0.00}{(bad || good ? "[/]" : "")} [grey]{b[i]:0.00}[/]";
                }
                cells.Add(text);
            }
            table.AddRow(cells.ToArray());
        }
        AnsiConsole.Write(table);

        if (settings.Update)
        {
            if (failed > 0)
            {
                AnsiConsole.MarkupLine($"[red]{failed} clip(s) failed; baseline not written.[/]");
                return 1;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(settings.Baseline))!);
            File.WriteAllText(
                settings.Baseline,
                JsonSerializer.Serialize(measured, IndentedJson) + "\n"
            );
            AnsiConsole.MarkupLine($"Baseline written to {settings.Baseline}.");
            return 0;
        }
        if (failed > 0)
            AnsiConsole.MarkupLine($"[red]{failed} clip(s) failed.[/]");
        if (unknown > 0)
            AnsiConsole.MarkupLine(
                $"[red]{unknown} clip/size(s) have no baseline entry. Add them with --update.[/]"
            );
        if (worse > 0)
            AnsiConsole.MarkupLine($"[red]{worse} metric(s) worse than the baseline.[/]");
        return worse > 0 || failed > 0 || unknown > 0 ? 1 : 0;
    }
}
