using ToDooo.Helpers;
using Xunit;

namespace ToDooo.Tests;

public sealed class StickyCaretTests
{
    [Theory]
    [InlineData(0, 0, 42, 5)]
    [InlineData(0, 12, 49, 6)]
    [InlineData(0, 150, 50, 7)]
    [InlineData(5, 150, 50, 7)]
    [InlineData(0, 130, 26, 4)]
    [InlineData(6, 35, 9, 3)]
    [InlineData(0, 0, 92, 7)]
    public void CorrectsWrongRowIncludingWrappedAndBlankLines(int caret, int horizontal, int vertical, int expected)
    {
        Assert.Equal(expected, StickyCaret.FindCorrection("甲乙丙\r\r丁戊", caret, horizontal, vertical, Measure));
    }

    [Fact]
    public void LeavesValidNativeCaretUntouched()
    {
        Assert.Null(StickyCaret.FindCorrection("甲乙丙\r\r丁戊", 6, 12, 48, Measure));
        Assert.Null(StickyCaret.FindCorrection("甲乙丙\r\r丁戊", 7, 12, 90, Measure));
        Assert.Null(StickyCaret.FindCorrection("", 0, 0, 0, Measure));
    }

    [Theory]
    [InlineData("甲乙丙\r", 4)]
    [InlineData("甲乙丙\r\n", 5)]
    public void CanEnterTrailingEmptyLine(string text, int expected)
    {
        Assert.Equal(expected, StickyCaret.FindCorrection(text, 1, 45, 29, Measure));
    }

    [Fact]
    public void CorrectsSoftWrapWithoutSplittingEmoji()
    {
        var result = StickyCaret.FindCorrection("甲乙丙丁😀戊", 1, 9, 49, Measure);
        Assert.Equal(6, result);
    }

    private static StickyCaret.Edge Measure(int index, bool trailing)
    {
        int[] columns = [0, 1, 2, 3, 0, 0, 1];
        int[] rows = [0, 0, 0, 0, 1, 2, 2];
        return new StickyCaret.Edge((columns[index] + (trailing ? 1 : 0)) * 12, rows[index] * 20, 20);
    }
}
