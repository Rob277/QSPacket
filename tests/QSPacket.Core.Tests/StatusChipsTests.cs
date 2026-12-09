using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

public class StatusChipsTests
{
    [Fact]
    public void AllPortsUpIsNotAWarning()
    {
        var chip = StatusChips.Ports(12, 12);

        Assert.Equal("12 ports up", chip.Text);
        Assert.False(chip.IsWarning);
    }

    [Fact]
    public void TwoPortsDownSaysHowManyAndIsAWarning()
    {
        var chip = StatusChips.Ports(10, 12);

        Assert.Equal("2 of 12 down", chip.Text);
        Assert.True(chip.IsWarning);
    }

    [Fact]
    public void NoPortsAtAllIsAWarning()
    {
        Assert.True(StatusChips.Ports(0, 0).IsWarning);
    }

    [Fact]
    public void NoStationsReadsAsWords()
    {
        Assert.Equal("no stations", StatusChips.Sessions(0).Text);
        Assert.Equal("1 station", StatusChips.Sessions(1).Text);
        Assert.Equal("3 stations", StatusChips.Sessions(3).Text);
    }

    [Fact]
    public void NoMailWaitingReadsAsWords()
    {
        Assert.Equal("no mail waiting", StatusChips.Forwards(0).Text);
        Assert.Equal("1 message waiting", StatusChips.Forwards(1).Text);
        Assert.Equal("4 messages waiting", StatusChips.Forwards(4).Text);
    }

    [Fact]
    public void TheChipsComeInReadingOrder()
    {
        var chips = StatusChips.Build(up: 1, total: 2, sessions: 1, pending: 0);

        Assert.Equal(3, chips.Count);
        Assert.Equal("1 of 2 down", chips[0].Text);
        Assert.Equal("1 station", chips[1].Text);
        Assert.Equal("no mail waiting", chips[2].Text);
    }
}
