namespace ClaudeFm;

public sealed record FrameSpec(int Cols, int Rows, int ImageCols, int ImageRows, int OffsetX, int OffsetY)
{
    /// <summary>
    /// Layout for a picture of the given aspect ratio in <paramref name="cols"/> x <paramref name="rows"/>
    /// cells: as large as it fits undistorted, centred, the rest left to <see cref="EdgeFill"/>.
    /// </summary>
    public static FrameSpec Fit(int cols, int rows, double cellRatio, double aspect)
    {
        int w = cols, h = (int)Math.Round(cols / aspect / cellRatio);
        if (h > rows)
        {
            h = rows;
            w = (int)Math.Round(rows * aspect * cellRatio);
        }
        w = Math.Clamp(w, 1, cols);
        h = Math.Clamp(h, 1, rows);
        return new FrameSpec(cols, rows, w, h, (cols - w) / 2, (rows - h) / 2);
    }
}
