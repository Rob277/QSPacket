using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A quiet node shows an ordinary zero. Amber is kept for a count that has
/// something behind it, so the colour keeps its meaning.
/// </summary>
public class WarningTileTests
{
    [Fact]
    public void A_count_of_zero_uses_the_ordinary_text_colour()
    {
        var state = new NodeStateViewModel(new NodeRuntime());

        Assert.Equal(0, state.WarningCount);
        Assert.Equal("TextBrush", state.WarningCountBrush);
    }

    [Fact]
    public void A_count_above_zero_uses_the_warning_colour()
    {
        var state = new NodeStateViewModel(new NodeRuntime());

        state.WarningCount = 2;

        Assert.Equal("WarnBrush", state.WarningCountBrush);
        Assert.True(state.HasWarnings);
    }

    [Fact]
    public void The_brush_follows_the_count_back_to_zero()
    {
        var state = new NodeStateViewModel(new NodeRuntime());
        state.WarningCount = 1;

        state.WarningCount = 0;

        Assert.Equal("TextBrush", state.WarningCountBrush);
        Assert.False(state.HasWarnings);
    }
}
