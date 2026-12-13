namespace ClaudeFm.Tests;

static class Resources
{
    public static byte[] Read(string name)
    {
        using var stream = typeof(GlyphNet).Assembly.GetManifestResourceStream("ClaudeFm." + name)
            ?? throw new InvalidOperationException(name + " missing");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }

    public static float Mad(float a, float w, float acc) =>
        System.Runtime.Intrinsics.X86.Fma.IsSupported
            ? MathF.FusedMultiplyAdd(a, w, acc)
            : acc + a * w;

    public static void WithAcceleration(bool on, Action body)
    {
        bool before = Pixels.Accelerated;
        Pixels.Accelerated = on && System.Runtime.Intrinsics.X86.Avx2.IsSupported;
        try
        {
            body();
        }
        finally
        {
            Pixels.Accelerated = before;
        }
    }
}
