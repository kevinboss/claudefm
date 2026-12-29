namespace ClaudeFm;

static class PixelArt
{
    public const int MinSaturation = 45;

    const string Quadrants = " ▘▝▀▖▌▞▛▗▚▐▜▄▙▟█";

    const float DarkDetailContrast = 70;
    const int DarkDetailShareEighths = 2;
    const float DarkDetailSpread = 60;

    /// <summary>
    /// Draws a cell of 4 x 8 samples as quarter blocks if it contains coloured pixels. Returns false for other
    /// cells, which are left to the scene analysis.
    /// </summary>
    /// <param name="r">Red samples of the cell.</param>
    /// <param name="g">Green samples of the cell.</param>
    /// <param name="b">Blue samples of the cell.</param>
    /// <param name="force">Also draw a cell without colour, if its samples have few brightness steps.</param>
    /// <param name="detailBelow">Brightness up to which a dark sample counts as detail.</param>
    /// <param name="background">Background colour of the scene, used for cells whose texture is flat.</param>
    /// <param name="ch">The block character drawn.</param>
    /// <param name="fg">Foreground colour of the cell.</param>
    /// <param name="bg">Background colour of the cell.</param>
    /// <param name="error">Mean brightness difference between the drawn blocks and the samples.</param>
    /// <param name="coloured">Whether the cell itself contains colour.</param>
    public static bool TryDraw(
        ReadOnlySpan<float> r,
        ReadOnlySpan<float> g,
        ReadOnlySpan<float> b,
        bool force,
        float detailBelow,
        int background,
        out int ch,
        out int fg,
        out int bg,
        out float error,
        out bool coloured,
        GlyphSet glyphs = GlyphSet.Quadrants
    )
    {
        const int bands = 2,
            blocks = 4;

        bool anyColour = false;
        for (int i = 0; i < 32 && !anyColour; i++)
            anyColour = Saturation(r[i], g[i], b[i]) > MinSaturation;
        bool flat = (anyColour || force) && Flat(r, g, b);
        if (!anyColour && !flat)
        {
            ch = ' ';
            fg = bg = 0;
            error = 0;
            coloured = false;
            return false;
        }

        Span<float> c = stackalloc float[blocks * 3];
        Span<bool> texture = stackalloc bool[blocks];
        for (int row = 0; row < bands; row++)
        for (int col = 0; col < 2; col++)
            texture[row * 2 + col] = BlockColour(
                r,
                g,
                b,
                col * 2,
                col * 2 + 2,
                row * 4,
                row * 4 + 4,
                detailBelow,
                c.Slice((row * 2 + col) * 3, 3)
            );

        coloured = false;
        error = 0;
        for (int i = 0; i < blocks && !coloured; i++)
            coloured =
                MathF.Max(c[i * 3], MathF.Max(c[i * 3 + 1], c[i * 3 + 2]))
                    - MathF.Min(c[i * 3], MathF.Min(c[i * 3 + 1], c[i * 3 + 2]))
                > MinSaturation;
        if (!coloured && (!force || !flat))
        {
            ch = ' ';
            fg = bg = 0;
            return false;
        }

        for (int i = 0; i < blocks && !flat; i++)
            if (texture[i])
            {
                c[i * 3] = (background >> 16) & 255;
                c[i * 3 + 1] = (background >> 8) & 255;
                c[i * 3 + 2] = background & 255;
            }

        int full = (1 << blocks) - 1,
            bestMask = full;
        float bestErr = float.MaxValue;
        Span<float> mf = stackalloc float[3],
            mb = stackalloc float[3];
        for (int mask = 1; mask <= full; mask++)
        {
            if (glyphs == GlyphSet.Half && mask is not (3 or 12 or 15))
                continue;
            GroupMean(c, blocks, mask, mf);
            GroupMean(c, blocks, ~mask & full, mb);
            float err = 0;
            for (int i = 0; i < blocks; i++)
            {
                var m = (mask >> i & 1) != 0 ? mf : mb;
                for (int k = 0; k < 3; k++)
                {
                    var d = c[i * 3 + k] - m[k];
                    err += d * d;
                }
            }
            if (err < bestErr - 1e-3f)
            {
                bestErr = err;
                bestMask = mask;
            }
        }
        GroupMean(c, blocks, bestMask, mf);
        GroupMean(c, blocks, ~bestMask & full, mb);

        for (int row = 0; row < bands; row++)
        for (int col = 0; col < 2; col++)
        {
            var m = (bestMask >> (row * 2 + col) & 1) != 0 ? mf : mb;
            float ml = Luma(m[0], m[1], m[2]);
            for (int y = row * 4; y < row * 4 + 4; y++)
            for (int x = col * 2; x < col * 2 + 2; x++)
                error += MathF.Abs(Luma(r[y * 4 + x], g[y * 4 + x], b[y * 4 + x]) - ml);
        }
        error /= 32;
        fg = Pack(mf[0], mf[1], mf[2]);
        if (bestMask == full)
        {
            ch = ' ';
            bg = fg;
            return true;
        }
        bg = Pack(mb[0], mb[1], mb[2]);
        ch = BlockChar(bestMask);
        return true;
    }

    static bool Flat(ReadOnlySpan<float> r, ReadOnlySpan<float> g, ReadOnlySpan<float> b)
    {
        Span<float> l = stackalloc float[32];
        for (int i = 0; i < 32; i++)
            l[i] = Luma(r[i], g[i], b[i]);
        int total = 0;
        for (int y = 0; y < 8; y++)
        {
            int inRow = 0;
            for (int x = 0; x < 3; x++)
                if (MathF.Abs(l[y * 4 + x] - l[y * 4 + x + 1]) > StepContrast)
                    inRow++;
            if (inRow > 1)
                return false;
            total += inRow;
        }
        for (int i = 0; i < 28; i++)
            if (MathF.Abs(l[i] - l[i + 4]) > StepContrast)
                total++;
        return total <= FlatMaxSteps;
    }

    const float StepContrast = 60;
    const int FlatMaxSteps = 10;

    /// <summary>Quarter block character for a mask of the quarters drawn in the foreground colour.</summary>
    public static int BlockChar(int mask) => Quadrants[mask];

    static bool BlockColour(
        ReadOnlySpan<float> r,
        ReadOnlySpan<float> g,
        ReadOnlySpan<float> b,
        int x0,
        int x1,
        int y0,
        int y1,
        float detailBelow,
        Span<float> outRgb
    )
    {
        int best = -1,
            darkest = -1;
        float bestSum = float.MaxValue,
            darkestL = float.MaxValue;
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int i = y * Width + x;
            float sum = 0;
            for (int yy = y0; yy < y1; yy++)
            for (int xx = x0; xx < x1; xx++)
            {
                int j = yy * Width + xx;
                float dr = r[i] - r[j],
                    dg = g[i] - g[j],
                    db = b[i] - b[j];
                sum += MathF.Sqrt(dr * dr + dg * dg + db * db);
            }
            float sat =
                MathF.Max(r[i], MathF.Max(g[i], b[i])) - MathF.Min(r[i], MathF.Min(g[i], b[i]));
            if (sat > MinSaturation)
                sum *= 0.95f;
            if (sum < bestSum)
            {
                bestSum = sum;
                best = i;
            }
            float l = Luma(r[i], g[i], b[i]);
            if (l < darkestL)
            {
                darkestL = l;
                darkest = i;
            }
        }
        outRgb[0] = r[best];
        outRgb[1] = g[best];
        outRgb[2] = b[best];

        int art = 0,
            background = 0,
            detail = 0;
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int i = y * Width + x;
            float l = Luma(r[i], g[i], b[i]);
            if (Saturation(r[i], g[i], b[i]) > MinSaturation)
                art++;
            else if (l <= detailBelow)
                detail++;
            else
                background++;
        }
        if (art * 8 >= (x1 - x0) * (y1 - y0) * 2 && background > 0 && detail > 0)
        {
            int artSample = -1;
            float artSum = float.MaxValue;
            for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = y * Width + x;
                if (Saturation(r[i], g[i], b[i]) <= MinSaturation)
                    continue;
                float sum = 0;
                for (int yy = y0; yy < y1; yy++)
                for (int xx = x0; xx < x1; xx++)
                {
                    int j = yy * Width + xx;
                    if (Saturation(r[j], g[j], b[j]) <= MinSaturation)
                        continue;
                    float dr = r[i] - r[j],
                        dg = g[i] - g[j],
                        db = b[i] - b[j];
                    sum += MathF.Sqrt(dr * dr + dg * dg + db * db);
                }
                if (sum < artSum)
                {
                    artSum = sum;
                    artSample = i;
                }
            }
            outRgb[0] = r[artSample];
            outRgb[1] = g[artSample];
            outRgb[2] = b[artSample];
            return false;
        }

        float brightestL = 0;
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
            brightestL = MathF.Max(
                brightestL,
                Luma(r[y * Width + x], g[y * Width + x], b[y * Width + x])
            );
        bool texture = art == 0 && brightestL - darkestL > TextureRange;

        if (
            Luma(r[best], g[best], b[best]) - darkestL < DarkDetailContrast
            || darkestL > detailBelow
        )
            return texture;

        float sr = 0,
            sg = 0,
            sb = 0;
        int n = 0,
            total = (x1 - x0) * (y1 - y0);
        for (int y = y0; y < y1; y++)
        for (int x = x0; x < x1; x++)
        {
            int i = y * Width + x;
            float dr = r[i] - r[darkest],
                dg = g[i] - g[darkest],
                db = b[i] - b[darkest];
            if (dr * dr + dg * dg + db * db > DarkDetailSpread * DarkDetailSpread)
                continue;
            if (Luma(r[i], g[i], b[i]) > detailBelow)
                continue;
            sr += r[i];
            sg += g[i];
            sb += b[i];
            n++;
        }
        if (n * 8 < total * DarkDetailShareEighths)
            return texture;
        outRgb[0] = sr / n;
        outRgb[1] = sg / n;
        outRgb[2] = sb / n;
        return texture;
    }

    const float TextureRange = 60;
    const int Width = 4;

    static float Luma(float r, float g, float b) => 0.299f * r + 0.587f * g + 0.114f * b;

    /// <summary>Returns the largest of the three channels minus the smallest.</summary>
    public static float Saturation(float r, float g, float b) =>
        MathF.Max(r, MathF.Max(g, b)) - MathF.Min(r, MathF.Min(g, b));

    /// <summary>Returns the largest of the three channels minus the smallest.</summary>
    public static int Saturation(int r, int g, int b) =>
        Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));

    /// <summary>Returns the largest channel of a 0xRRGGBB colour minus the smallest.</summary>
    public static int Saturation(int c) => Saturation(c >> 16 & 255, c >> 8 & 255, c & 255);

    /// <summary>Returns the Euclidean distance in RGB between two 0xRRGGBB colours.</summary>
    public static double Distance(int a, int b)
    {
        int dr = (a >> 16 & 255) - (b >> 16 & 255),
            dg = (a >> 8 & 255) - (b >> 8 & 255),
            db = (a & 255) - (b & 255);
        return Math.Sqrt(dr * dr + dg * dg + db * db);
    }

    static void GroupMean(ReadOnlySpan<float> c, int blocks, int mask, Span<float> outRgb)
    {
        outRgb.Clear();
        int n = 0;
        for (int i = 0; i < blocks; i++)
            if ((mask >> i & 1) != 0)
            {
                outRgb[0] += c[i * 3];
                outRgb[1] += c[i * 3 + 1];
                outRgb[2] += c[i * 3 + 2];
                n++;
            }
        if (n > 0)
            for (int k = 0; k < 3; k++)
                outRgb[k] /= n;
    }

    /// <summary>Packs red, green and blue (0 to 255, clamped) into one 0xRRGGBB value.</summary>
    public static int Pack(float r, float g, float b) =>
        ((int)Math.Clamp(r, 0, 255) << 16)
        | ((int)Math.Clamp(g, 0, 255) << 8)
        | (int)Math.Clamp(b, 0, 255);
}
