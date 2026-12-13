using FFmpeg.AutoGen;

namespace ClaudeFm.Tests;

public unsafe class ResampleTests
{
    const int Width = 203,
        Height = 151,
        Stride = 224,
        ChromaStride = 128,
        PairStride = 224;

    sealed record Picture(byte[] Y, byte[] U, byte[] V, byte[] Pairs, byte[] SwappedPairs);

    static Picture Make(int seed)
    {
        var random = new Random(seed);
        int chromaW = (Width + 1) / 2,
            chromaH = (Height + 1) / 2;
        var y = new byte[Stride * Height];
        var u = new byte[ChromaStride * chromaH];
        var v = new byte[ChromaStride * chromaH];
        var pairs = new byte[PairStride * chromaH];
        var swapped = new byte[PairStride * chromaH];
        for (int r = 0; r < Height; r++)
        for (int c = 0; c < Width; c++)
            y[r * Stride + c] = (byte)(
                random.Next(4) == 0 ? random.Next(256) : 16 + (r * 3 + c * 5) % 220
            );
        for (int r = 0; r < chromaH; r++)
        for (int c = 0; c < chromaW; c++)
        {
            byte a = (byte)random.Next(256),
                b = (byte)random.Next(256);
            u[r * ChromaStride + c] = a;
            v[r * ChromaStride + c] = b;
            pairs[r * PairStride + 2 * c] = a;
            pairs[r * PairStride + 2 * c + 1] = b;
            swapped[r * PairStride + 2 * c] = b;
            swapped[r * PairStride + 2 * c + 1] = a;
        }
        return new Picture(y, u, v, pairs, swapped);
    }

    static byte[] Resample(
        AVPixelFormat format,
        byte* y,
        byte* first,
        int firstStride,
        byte* second,
        int secondStride,
        int w,
        int h,
        int sampledW,
        int sampledH,
        double left,
        double top
    )
    {
        var frame = ffmpeg.av_frame_alloc();
        try
        {
            frame->format = (int)format;
            frame->width = Width;
            frame->height = Height;
            frame->data[0] = y;
            frame->data[1] = first;
            frame->data[2] = second;
            frame->linesize[0] = Stride;
            frame->linesize[1] = firstStride;
            frame->linesize[2] = secondStride;
            var rgb = new byte[w * h * 3];
            Assert.True(
                new ScrollFollow().Resample(frame, h, rgb, w, sampledW, sampledH, left, top)
            );
            return rgb;
        }
        finally
        {
            ffmpeg.av_frame_free(&frame);
        }
    }

    [Theory]
    [InlineData(true, 48, 40, 200, 150, 0.37, 0.5)]
    [InlineData(false, 48, 40, 200, 150, 0.37, 0.5)]
    [InlineData(true, 61, 23, 190, 140, 3.0, 4.25)]
    [InlineData(false, 61, 23, 190, 140, 3.0, 4.25)]
    public void InterleavedChromaGivesTheSameRgbAsPlanarChroma(
        bool accelerated,
        int w,
        int h,
        int sampledW,
        int sampledH,
        double left,
        double top
    )
    {
        FFmpegLoader.Init();
        var picture = Make(w * 31 + h);
        Resources.WithAcceleration(accelerated, () =>
        {
            fixed (
                byte* y = picture.Y,
                    u = picture.U,
                    v = picture.V,
                    pairs = picture.Pairs,
                    swapped = picture.SwappedPairs
            )
            {
                var planar = Resample(
                    AVPixelFormat.AV_PIX_FMT_YUV420P,
                    y,
                    u,
                    ChromaStride,
                    v,
                    ChromaStride,
                    w,
                    h,
                    sampledW,
                    sampledH,
                    left,
                    top
                );
                var nv12 = Resample(
                    AVPixelFormat.AV_PIX_FMT_NV12,
                    y,
                    pairs,
                    PairStride,
                    null,
                    0,
                    w,
                    h,
                    sampledW,
                    sampledH,
                    left,
                    top
                );
                var nv21 = Resample(
                    AVPixelFormat.AV_PIX_FMT_NV21,
                    y,
                    swapped,
                    PairStride,
                    null,
                    0,
                    w,
                    h,
                    sampledW,
                    sampledH,
                    left,
                    top
                );
                Assert.Equal(planar, nv12);
                Assert.Equal(planar, nv21);
            }
        });
    }

    [Fact]
    public void AcceleratedAndScalarInterleavedPathsAgree()
    {
        if (!System.Runtime.Intrinsics.X86.Avx2.IsSupported)
            return;
        FFmpegLoader.Init();
        var picture = Make(5);
        byte[]? fast = null,
            slow = null;
        fixed (
            byte* y = picture.Y,
                pairs = picture.Pairs
        )
        {
            var (py, pp) = ((IntPtr)y, (IntPtr)pairs);
            Resources.WithAcceleration(true, () =>
                fast = Resample(
                    AVPixelFormat.AV_PIX_FMT_NV12,
                    (byte*)py,
                    (byte*)pp,
                    PairStride,
                    null,
                    0,
                    48,
                    40,
                    200,
                    150,
                    0.37,
                    0.5
                )
            );
            Resources.WithAcceleration(false, () =>
                slow = Resample(
                    AVPixelFormat.AV_PIX_FMT_NV12,
                    (byte*)py,
                    (byte*)pp,
                    PairStride,
                    null,
                    0,
                    48,
                    40,
                    200,
                    150,
                    0.37,
                    0.5
                )
            );
        }
        Assert.Equal(slow, fast);
    }
}
