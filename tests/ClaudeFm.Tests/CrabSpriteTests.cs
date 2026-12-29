namespace ClaudeFm.Tests;

public class CrabSpriteTests
{
    static byte[] GridFrame(int w, int h, int pitch, int cols, int rows)
    {
        var rgb = new byte[w * h * 3];
        Array.Fill(rgb, (byte)230);
        int left = (w - cols * pitch) / 2,
            top = (h - rows * pitch) / 2;
        for (int r = 0; r < rows; r++)
        for (int c = 0; c < cols; c++)
        {
            bool alt = (r + c) % 2 == 0;
            byte cr = alt ? (byte)217 : (byte)160,
                cg = alt ? (byte)119 : (byte)70,
                cb = alt ? (byte)87 : (byte)45;
            for (int dy = 0; dy < pitch; dy++)
            for (int dx = 0; dx < pitch; dx++)
            {
                int i = ((top + r * pitch + dy) * w + left + c * pitch + dx) * 3;
                rgb[i] = cr;
                rgb[i + 1] = cg;
                rgb[i + 2] = cb;
            }
        }
        return rgb;
    }

    [Fact]
    public void FailedReadDoesNotOverwriteMeasuredPitch()
    {
        var reader = new CrabSpriteReader();
        var crab = GridFrame(160, 120, 5, 6, 5);
        double t = 0;
        for (int i = 0; i < 30; i++, t += 0.1)
            Assert.NotNull(reader.Read(crab, 160, 120, 0, 0, t));
        double before = reader.MeasuredPitch();
        Assert.InRange(before, 4.9, 5.1);

        var sparse = GridFrame(160, 120, 6, 3, 4);
        Assert.Null(reader.Read(sparse, 160, 120, 0, 0, t));
        Assert.Equal(before, reader.MeasuredPitch(), 6);
    }

    [Fact]
    public void LargePitchJumpRequiresConsecutiveReadings()
    {
        var reader = new CrabSpriteReader();
        var small = GridFrame(160, 120, 5, 6, 5);
        var large = GridFrame(160, 120, 6, 6, 5);
        double t = 0;
        for (int i = 0; i < 30; i++, t += 0.1)
            Assert.NotNull(reader.Read(small, 160, 120, 0, 0, t));
        Assert.InRange(reader.MeasuredPitch(), 4.9, 5.1);

        Assert.NotNull(reader.Read(large, 160, 120, 0, 0, t));
        t += 0.1;
        Assert.InRange(reader.MeasuredPitch(), 4.9, 5.1);

        for (int i = 0; i < 30; i++, t += 0.1)
            Assert.NotNull(reader.Read(small, 160, 120, 0, 0, t));
        Assert.InRange(reader.MeasuredPitch(), 4.9, 5.1);

        Assert.NotNull(reader.Read(large, 160, 120, 0, 0, t));
        t += 0.1;
        Assert.InRange(reader.MeasuredPitch(), 4.9, 5.1);

        Assert.NotNull(reader.Read(large, 160, 120, 0, 0, t));
        t += 0.1;
        Assert.InRange(reader.MeasuredPitch(), 4.9, 5.1);

        Assert.NotNull(reader.Read(large, 160, 120, 0, 0, t));
        Assert.InRange(reader.MeasuredPitch(), 5.9, 6.1);
    }
}
