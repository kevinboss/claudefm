namespace ClaudeFm;

/// <summary>
/// The crab's shades, learned from the colours the network gives its squares. Each colour joins the nearest shade
/// within 12 of it, or starts one, and is drawn in that shade's colour, so noise in the network's colours neither
/// mottles the crab nor leaves half-faded squares of an outline that moved. The crab's shades can lie as little as
/// 20 apart, such as the outline of an arm over its body, so a wider gap would merge them. A shade's colour is the
/// mean of its colours over the last frames, with each frame counting 0.9 times the one after it. The drawn colour
/// only changes when that mean moves more than 8 away, so it stays still while the mean wanders.
/// </summary>
sealed class ShadePalette
{
    const double Gap = 12,
        Hold = 8,
        Switch = 4;
    const double Fade = 0.9,
        MinWeight = 0.5;

    sealed class Shade
    {
        public double R,
            G,
            B,
            Weight,
            SumR,
            SumG,
            SumB;
        public int Count,
            Shown;
    }

    readonly List<Shade> _shades = [];

    /// <summary>The number of shades.</summary>
    public int Count => _shades.Count;

    /// <summary>Forgets every shade, as when the scene changes.</summary>
    public void Reset() => _shades.Clear();

    /// <summary>Starts a frame: drops the shades that have not been seen for a long time.</summary>
    public void Begin()
    {
        var kept = _shades.Distinct().Where(s => s.Weight >= MinWeight).ToList();
        _shades.Clear();
        _shades.AddRange(kept);
    }

    /// <summary>Adds a colour of this frame and returns the shade it joined, to look up with <see cref="Colour"/> after <see cref="End"/>.</summary>
    public int Add(int colour)
    {
        double r = colour >> 16 & 255,
            g = colour >> 8 & 255,
            b = colour & 255;
        int best = -1;
        double nearest = Gap * Gap;
        for (int i = 0; i < _shades.Count; i++)
        {
            var s = _shades[i];
            double d = (s.R - r) * (s.R - r) + (s.G - g) * (s.G - g) + (s.B - b) * (s.B - b);
            if (d < nearest)
                (nearest, best) = (d, i);
        }
        if (best < 0)
        {
            _shades.Add(
                new Shade
                {
                    R = r,
                    G = g,
                    B = b,
                    Shown = colour & 0xFFFFFF,
                }
            );
            best = _shades.Count - 1;
        }
        var shade = _shades[best];
        (shade.SumR, shade.SumG, shade.SumB, shade.Count) = (
            shade.SumR + r,
            shade.SumG + g,
            shade.SumB + b,
            shade.Count + 1
        );
        return best;
    }

    /// <summary>Ends a frame: moves every shade's mean by this frame's colours and its drawn colour when the mean moved far.</summary>
    public void End()
    {
        for (int i = 0; i < _shades.Count; i++)
        for (int j = i + 1; j < _shades.Count; j++)
        {
            var (a, b) = (_shades[i], _shades[j]);
            if (
                a == b
                || (a.R - b.R) * (a.R - b.R) + (a.G - b.G) * (a.G - b.G) + (a.B - b.B) * (a.B - b.B)
                    >= Gap * Gap
            )
                continue;
            var (keep, drop) = a.Weight + a.Count >= b.Weight + b.Count ? (a, b) : (b, a);
            double wk = keep.Weight + keep.Count,
                wd = drop.Weight + drop.Count,
                w = Math.Max(wk + wd, 1e-9);
            (keep.R, keep.G, keep.B) = (
                (keep.R * wk + drop.R * wd) / w,
                (keep.G * wk + drop.G * wd) / w,
                (keep.B * wk + drop.B * wd) / w
            );
            (keep.Weight, keep.SumR, keep.SumG, keep.SumB, keep.Count) = (
                keep.Weight + drop.Weight,
                keep.SumR + drop.SumR,
                keep.SumG + drop.SumG,
                keep.SumB + drop.SumB,
                keep.Count + drop.Count
            );
            for (int k = 0; k < _shades.Count; k++)
                if (_shades[k] == drop)
                    _shades[k] = keep;
        }
        foreach (var s in _shades.Distinct())
        {
            double old = Fade * s.Weight,
                weight = old + s.Count;
            if (s.Count > 0)
                (s.R, s.G, s.B) = (
                    (old * s.R + s.SumR) / weight,
                    (old * s.G + s.SumG) / weight,
                    (old * s.B + s.SumB) / weight
                );
            s.Weight = weight;
            (s.SumR, s.SumG, s.SumB, s.Count) = (0, 0, 0, 0);
            int mean = PixelArt.Pack((float)s.R, (float)s.G, (float)s.B);
            if (PixelArt.Distance(mean, s.Shown) > Hold)
                s.Shown = mean;
        }
    }

    /// <summary>Returns the colour to draw for the shade <paramref name="shade"/> that <see cref="Add"/> returned this frame.</summary>
    public int Colour(int shade) => _shades[shade].Shown;

    /// <summary>
    /// Returns the colour to draw for <paramref name="colour"/>, which joined <paramref name="shade"/>, on a square
    /// drawn in <paramref name="before"/> last frame. The square keeps a shade of the last frame unless the colour lies
    /// at least 4 closer to the new one, so a colour halfway between two shades does not switch every frame.
    /// </summary>
    public int Colour(int shade, int colour, int before)
    {
        var now = _shades[shade];
        if (before < 0 || before == now.Shown)
            return now.Shown;
        foreach (var s in _shades)
            if (s.Shown == before)
                return Mean(s, colour) < Mean(now, colour) + Switch ? before : now.Shown;
        return now.Shown;
    }

    static double Mean(Shade s, int colour)
    {
        double r = (colour >> 16 & 255) - s.R,
            g = (colour >> 8 & 255) - s.G,
            b = (colour & 255) - s.B;
        return Math.Sqrt(r * r + g * g + b * b);
    }
}
