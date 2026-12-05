namespace ClaudeFm;

public sealed class CellFrame(int cols, int rows)
{
    public int Cols { get; } = cols;
    public int Rows { get; } = rows;
    public int[] Chars { get; } = new int[cols * rows];
    public int[] Fg { get; } = new int[cols * rows];
    public int[] Bg { get; } = new int[cols * rows];
}
