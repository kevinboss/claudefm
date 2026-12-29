namespace ClaudeFm;

/// <summary>The block-drawing tier used for the scene and the crab.</summary>
public enum GlyphSet
{
    /// <summary>Quarter blocks, Unicode symbols and ASCII.</summary>
    Quadrants,

    /// <summary>Half blocks, Unicode symbols and ASCII.</summary>
    Half,
}

static class GlyphSets
{
    public static string ResourceName(GlyphSet set) =>
        set switch
        {
            GlyphSet.Quadrants => "ClaudeFm.glyphs.bin",
            GlyphSet.Half => "ClaudeFm.glyphs-half.bin",
            _ => throw new ArgumentOutOfRangeException(nameof(set), set, null),
        };

    public static string FileName(GlyphSet set) =>
        set switch
        {
            GlyphSet.Quadrants => "glyphs.bin",
            GlyphSet.Half => "glyphs-half.bin",
            _ => throw new ArgumentOutOfRangeException(nameof(set), set, null),
        };

    public static bool TryParse(string? text, out GlyphSet set)
    {
        switch (text?.Trim().ToLowerInvariant())
        {
            case "quadrants":
                set = GlyphSet.Quadrants;
                return true;
            case "half":
                set = GlyphSet.Half;
                return true;
            default:
                set = default;
                return false;
        }
    }

    public static bool TryResolve(string? text, out GlyphSet set)
    {
        if (
            string.IsNullOrWhiteSpace(text)
            || text.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase)
        )
        {
            set = Detect();
            return true;
        }
        return TryParse(text, out set);
    }

    /// <summary>
    /// Picks a block tier for the active terminal environment: half blocks for macOS Terminal.app,
    /// the Linux console and the legacy Windows console host, and quarter blocks elsewhere.
    /// </summary>
    public static GlyphSet Detect() =>
        Detect(
            OperatingSystem.IsWindows(),
            Environment.GetEnvironmentVariable("TERM"),
            Environment.GetEnvironmentVariable("WT_SESSION"),
            Environment.GetEnvironmentVariable("TERM_PROGRAM"),
            Environment.GetEnvironmentVariable("ConEmuPID"),
            Environment.GetEnvironmentVariable("ANSICON")
        );

    internal static GlyphSet Detect(
        bool isWindows,
        string? term,
        string? wtSession,
        string? termProgram,
        string? conEmuPid,
        string? ansicon
    )
    {
        if (string.Equals(term, "linux", StringComparison.OrdinalIgnoreCase))
            return GlyphSet.Half;
        if (string.Equals(termProgram, "Apple_Terminal", StringComparison.OrdinalIgnoreCase))
            return GlyphSet.Half;
        if (
            isWindows
            && string.IsNullOrEmpty(wtSession)
            && string.IsNullOrEmpty(termProgram)
            && string.IsNullOrEmpty(term)
            && string.IsNullOrEmpty(conEmuPid)
            && string.IsNullOrEmpty(ansicon)
        )
            return GlyphSet.Half;
        return GlyphSet.Quadrants;
    }
}
