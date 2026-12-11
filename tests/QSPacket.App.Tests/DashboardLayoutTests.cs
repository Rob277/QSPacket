using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The two layout rules the Dashboard follows when there is too much or too
/// little room: the Attention card stacks below 900, and seven ports or more
/// use one line each.
/// </summary>
public class DashboardLayoutTests
{
    [Fact]
    public void BeforeTheWindowIsMeasuredTheLayoutIsNotNarrow()
    {
        var main = new MainWindowViewModel();

        Assert.Equal(0, main.WindowWidth);
        Assert.False(main.IsNarrowDashboard);
    }

    [Theory]
    [InlineData(760, true)]
    [InlineData(899, true)]
    [InlineData(900, false)]
    [InlineData(1440, false)]
    public void BelowNineHundredTheAttentionCardGoesUnderTheNode(double width, bool narrow)
    {
        var main = new MainWindowViewModel { WindowWidth = width };

        Assert.Equal(narrow, main.IsNarrowDashboard);
    }

    [Theory]
    [InlineData(0, false)]
    [InlineData(6, false)]
    [InlineData(7, true)]
    [InlineData(8, true)]
    public void SixPortsAreCardsAndSevenAreLines(int ports, bool compact)
    {
        Assert.Equal(compact, NodeStateViewModel.UsesCompactRows(ports));
    }
}
