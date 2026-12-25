using ToDooo.Helpers;
using Xunit;

namespace ToDooo.Tests;

public sealed class WindowDragAnchorTests
{
    [Fact]
    public void TouchIgnoresTapJitterBeforeDraggingButNotSmallAdjustmentsAfterwards()
    {
        var anchor = new WindowDragAnchor(100, 50, 180, 85, 192, touch: true);
        Assert.False(anchor.Update(183, 89));
        Assert.False(anchor.Moved);
        Assert.Equal((100, 50), anchor.Position(192));
        Assert.True(anchor.Update(186, 86));
        Assert.True(anchor.Moved);
        Assert.True(anchor.Update(185, 86));
        Assert.Equal((105, 51), anchor.Position(192));
        Assert.False(anchor.Update(185, 86));
    }

    [Fact]
    public void AbsolutePositionDoesNotAccumulateEarlierWindowMoves()
    {
        var anchor = new WindowDragAnchor(-1400, 40, -1260, 55, 96, touch: true);
        anchor.Update(-1000, 155);
        anchor.Update(-920, 140);
        Assert.Equal((-1060, 125), anchor.Position(96));
        anchor.Update(-1260, 55);
        Assert.Equal((-1400, 40), anchor.Position(96));
    }

    [Fact]
    public void PreservesLogicalGrabPointAcrossDpiChanges()
    {
        var anchor = new WindowDragAnchor(0, 0, 150, 30, 144, touch: false);
        Assert.True(anchor.Update(151, 30));
        Assert.Equal((1, 0), anchor.Position(144));
        anchor.Update(2100, 120);
        Assert.Equal((1900, 80), anchor.Position(192));
        Assert.Equal((2000, 100), anchor.Position(96));
        Assert.Equal((1950, 90), anchor.Position(144));
    }
}
