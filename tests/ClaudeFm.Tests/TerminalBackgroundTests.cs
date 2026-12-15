namespace ClaudeFm.Tests;

public class TerminalBackgroundTests
{
    [Theory]
    [InlineData("\x1b]11;rgb:0c0c/0c0c/0c0c\x1b\\", 0x0C0C0C)]
    [InlineData("\x1b]11;rgb:1e1e/1f1f/2020\a", 0x1E1F20)]
    [InlineData("\x1b]11;rgb:ff/80/00\a", 0xFF8000)]
    [InlineData("\x1b]11;rgb:f/8/0\a", 0xFF8800)]
    public void ReadsTheColourOfAnAnswer(string reply, int colour) =>
        Assert.Equal(colour, TerminalRenderer.ParseColour(reply));

    [Theory]
    [InlineData("")]
    [InlineData("\x1b]11;?\a")]
    public void ReadsNoColourWithoutOne(string reply) =>
        Assert.Null(TerminalRenderer.ParseColour(reply));
}
