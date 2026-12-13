namespace ClaudeFm;

static class CellGrid
{
    /// <summary>
    /// Moves the values of a grid <paramref name="cols"/> points wide, <paramref name="per"/> values a point, within
    /// <paramref name="rect"/>: each point there takes the values of the point <paramref name="dx"/> columns right of
    /// and <paramref name="dy"/> rows below it. Points whose source lies outside <paramref name="rect"/> take
    /// <paramref name="fresh"/>; points outside it keep their values.
    /// </summary>
    public static void Shift<T>(
        T[] grid,
        int cols,
        int per,
        (int X, int Y, int W, int H) rect,
        int dx,
        int dy,
        T fresh
    )
    {
        if (dx == 0 && dy == 0)
            return;
        var old = (T[])grid.Clone();
        int start = Math.Max(rect.X, rect.X - dx),
            end = Math.Min(rect.X + rect.W, rect.X + rect.W - dx);
        for (int y = rect.Y; y < rect.Y + rect.H; y++)
        {
            int row = y * cols,
                from = y + dy;
            if (from < rect.Y || from >= rect.Y + rect.H || end <= start)
            {
                Array.Fill(grid, fresh, (row + rect.X) * per, rect.W * per);
                continue;
            }
            Array.Copy(
                old,
                (from * cols + start + dx) * per,
                grid,
                (row + start) * per,
                (end - start) * per
            );
            Array.Fill(grid, fresh, (row + rect.X) * per, (start - rect.X) * per);
            Array.Fill(grid, fresh, (row + end) * per, (rect.X + rect.W - end) * per);
        }
    }
}
