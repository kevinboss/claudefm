namespace ClaudeFm;

static class EdgeFill
{
    const double EdgeShare = 0.03;

    const double ShiftedRows = 0.5;

    /// <summary>
    /// Copies the RGB24 picture <paramref name="src"/> (w x h) into <paramref name="dst"/> (dstW x dstH) at
    /// (ox, oy) and fills everything around it.
    /// </summary>
    public static void Extend(
        byte[] src,
        int w,
        int h,
        byte[] dst,
        int dstW,
        int dstH,
        int ox,
        int oy
    )
    {
        int bandX = Math.Max((int)(w * EdgeShare), 1),
            bandY = Math.Max((int)(h * EdgeShare), 1);
        for (int y = 0; y < dstH; y++)
        {
            int py = y - oy;
            bool outsideY = py < 0 || py >= h;
            int sy;
            if (!outsideY)
                sy = py;
            else if (py < 0)
                sy = bandY - 1 - (-py - 1) % bandY;
            else
                sy = h - bandY + (py - h) % bandY;

            int shift = Shift(y, outsideY ? w : bandX, outsideY ? 1.0 : ShiftedRows);
            var srcRow = src.AsSpan(sy * w * 3, w * 3);
            var dstRow = dst.AsSpan(y * dstW * 3, dstW * 3);
            for (int x = 0; x < dstW; x++)
            {
                int px = x - ox,
                    sx;
                if (px < 0)
                    sx = bandX - 1 - (-px - 1 + shift) % bandX;
                else if (px >= w)
                    sx = w - bandX + (px - w + shift) % bandX;
                else
                    sx = outsideY ? (px + shift) % w : px;
                int s = sx * 3,
                    d = x * 3;
                dstRow[d] = srcRow[s];
                dstRow[d + 1] = srcRow[s + 1];
                dstRow[d + 2] = srcRow[s + 2];
            }
        }
    }

    static int Shift(int row, int range, double share)
    {
        uint hsh = (uint)row * 2654435761u;
        hsh ^= hsh >> 15;
        hsh *= 2246822519u;
        hsh ^= hsh >> 13;
        if ((hsh & 0xFFFF) / 65536.0 >= share)
            return 0;
        return (int)((hsh >> 16) % (uint)Math.Max(range, 1));
    }
}
