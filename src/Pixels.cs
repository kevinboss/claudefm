using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.X86;

namespace ClaudeFm;

static unsafe class Pixels
{
    public static bool Accelerated { get; internal set; } = Avx2.IsSupported;

    static readonly Vector128<byte>[] Deinterleave = BuildDeinterleave();

    static Vector128<byte>[] BuildDeinterleave()
    {
        var masks = new Vector128<byte>[9];
        Span<byte> bytes = stackalloc byte[16];
        for (int channel = 0; channel < 3; channel++)
        for (int part = 0; part < 3; part++)
        {
            for (int i = 0; i < 16; i++)
            {
                int at = 3 * i + channel;
                bytes[i] = at / 16 == part ? (byte)(at % 16) : (byte)0x80;
            }
            masks[channel * 3 + part] = Vector128.Create<byte>(bytes);
        }
        return masks;
    }

    /// <summary>Splits 16 RGB24 pixels at <paramref name="at"/> into one vector per channel.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Split(
        byte* at,
        out Vector128<byte> r,
        out Vector128<byte> g,
        out Vector128<byte> b
    )
    {
        var v0 = Vector128.Load(at);
        var v1 = Vector128.Load(at + 16);
        var v2 = Vector128.Load(at + 32);
        r =
            Ssse3.Shuffle(v0, Deinterleave[0])
            | Ssse3.Shuffle(v1, Deinterleave[1])
            | Ssse3.Shuffle(v2, Deinterleave[2]);
        g =
            Ssse3.Shuffle(v0, Deinterleave[3])
            | Ssse3.Shuffle(v1, Deinterleave[4])
            | Ssse3.Shuffle(v2, Deinterleave[5]);
        b =
            Ssse3.Shuffle(v0, Deinterleave[6])
            | Ssse3.Shuffle(v1, Deinterleave[7])
            | Ssse3.Shuffle(v2, Deinterleave[8]);
    }

    /// <summary>Returns 0xFF for each pixel whose largest channel exceeds its smallest by more than <see cref="PixelArt.MinSaturation"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static Vector128<byte> Strong(Vector128<byte> r, Vector128<byte> g, Vector128<byte> b) =>
        Vector128.GreaterThan(
            Vector128.Max(r, Vector128.Max(g, b)) - Vector128.Min(r, Vector128.Min(g, b)),
            Vector128.Create((byte)PixelArt.MinSaturation)
        );

    /// <summary>
    /// Fills <paramref name="luma"/> with each pixel's (299 r + 587 g + 114 b) / 1000 and <paramref name="sat"/> with whether
    /// its saturation exceeds <see cref="PixelArt.MinSaturation"/>, for the first <paramref name="n"/> pixels of the RGB24
    /// picture <paramref name="rgb"/>.
    /// </summary>
    /// <returns>The number of saturated pixels.</returns>
    public static int LumaAndSaturation(byte[] rgb, byte[] luma, bool[] sat, int n)
    {
        int saturated = 0;
        Par.Ranges(n, 16, (from, to, _) =>
            Interlocked.Add(ref saturated, LumaAndSaturation(rgb, luma, sat, from, to))
        );
        return saturated;
    }

    static int LumaAndSaturation(byte[] rgb, byte[] luma, bool[] sat, int from, int to)
    {
        int saturated = 0,
            i = from;
        if (Accelerated)
        {
            var one = Vector128.Create((byte)1);
            var scaleR = Vector256.Create(299);
            var scaleG = Vector256.Create(587);
            var scaleB = Vector256.Create(114);
            var thousand = Vector256.Create(1000f);
            fixed (
                byte* src = rgb,
                    dstLuma = luma
            )
            fixed (bool* dstSat = sat)
                for (; i + 16 <= to; i += 16)
                {
                    Split(src + i * 3, out var r, out var g, out var b);
                    var strong = Strong(r, g, b);
                    (strong & one).Store((byte*)dstSat + i);
                    saturated += BitOperations.PopCount(strong.ExtractMostSignificantBits());
                    var lo = Luma(r, g, b, scaleR, scaleG, scaleB, thousand);
                    var hi = Luma(
                        Sse2.ShiftRightLogical128BitLane(r, 8),
                        Sse2.ShiftRightLogical128BitLane(g, 8),
                        Sse2.ShiftRightLogical128BitLane(b, 8),
                        scaleR,
                        scaleG,
                        scaleB,
                        thousand
                    );
                    Vector128.Narrow(lo, hi).Store(dstLuma + i);
                }
        }
        for (; i < to; i++)
        {
            int r = rgb[i * 3],
                g = rgb[i * 3 + 1],
                b = rgb[i * 3 + 2];
            luma[i] = (byte)((r * 299 + g * 587 + b * 114) / 1000);
            sat[i] =
                Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)) > PixelArt.MinSaturation;
            if (sat[i])
                saturated++;
        }
        return saturated;
    }

    static Vector128<ushort> Luma(
        Vector128<byte> r,
        Vector128<byte> g,
        Vector128<byte> b,
        Vector256<int> scaleR,
        Vector256<int> scaleG,
        Vector256<int> scaleB,
        Vector256<float> thousand
    )
    {
        var sum =
            Avx2.ConvertToVector256Int32(r) * scaleR
            + Avx2.ConvertToVector256Int32(g) * scaleG
            + Avx2.ConvertToVector256Int32(b) * scaleB;
        var level = Vector256.ConvertToInt32(Vector256.ConvertToSingle(sum) / thousand).AsUInt32();
        return Vector128.Narrow(level.GetLower(), level.GetUpper());
    }
}
