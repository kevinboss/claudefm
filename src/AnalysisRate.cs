namespace ClaudeFm;

sealed class AnalysisRate(double fps)
{
    static readonly double[] Shares = [1, 2 / 3.0, 1 / 2.0, 1 / 3.0];
    const double Smoothing = 0.15;
    const double SlowerAt = 1.1;
    const double SlowerBehindAt = 0.85;
    const double LowLead = 0.3;
    const double FasterAt = 0.75;
    const double FasterAheadAt = 0.9;
    const double HighLead = 1.0;
    const double HoldSeconds = 2;
    const double WarmupSeconds = 3;

    int _level;
    double _smoothed;
    double _changed = double.NaN;

    /// <summary>Frames per second to analyse now: the drawn rate, two thirds, a half or a third of it.</summary>
    public double Fps => fps * Shares[_level];

    /// <summary>
    /// Adds the wall time one frame's analysis took, <paramref name="ms"/>, and how many seconds before it is due the
    /// frame was ready, <paramref name="lead"/>, at <paramref name="now"/> seconds. The rate steps down when the
    /// smoothed time passes 1.1 times the current frame interval, or 0.85 of it while frames are ready less than 0.3
    /// seconds before they are due. It steps up when the time would stay under 0.75 of the next faster interval, or
    /// under 0.9 of it while frames are ready more than a second early. Steps are at least 2 seconds apart, and the
    /// first comes no sooner than 3 seconds after the first frame.
    /// </summary>
    public void Add(double ms, double lead, double now)
    {
        _smoothed = _smoothed == 0 ? ms : _smoothed + Smoothing * (ms - _smoothed);
        if (double.IsNaN(_changed))
            _changed = now + WarmupSeconds - HoldSeconds;
        if (now - _changed < HoldSeconds)
            return;
        double slower = (lead < LowLead ? SlowerBehindAt : SlowerAt) * Interval(_level);
        double faster =
            _level > 0 ? (lead > HighLead ? FasterAheadAt : FasterAt) * Interval(_level - 1) : 0;
        int level = _level;
        if (level + 1 < Shares.Length && _smoothed > slower)
            level++;
        else if (_smoothed < faster)
            level--;
        if (level == _level)
            return;
        (_level, _changed) = (level, now);
        Stats.Event("rate", Fps, _smoothed);
    }

    double Interval(int level) => 1000 / (fps * Shares[level]);
}
