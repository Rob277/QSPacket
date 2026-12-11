using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The port card's "last frame" line: a flat sparkline cannot say whether a
/// port is quiet or dead, so the card says how long it has been.
/// </summary>
public class PortRowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_up_port_with_no_frames_says_so()
    {
        var row = Row(new PortStatus { PortNum = 1, Id = "vhf", IsActive = true });

        Assert.Equal("no frame yet", row.LastFrameLine);
        Assert.True(row.HasLastFrame);
    }

    [Fact]
    public void Seconds_and_minutes_and_hours_are_written_in_words()
    {
        var seconds = Row(Up(lastRx: Now - TimeSpan.FromSeconds(12)));
        var minutes = Row(Up(lastRx: Now - TimeSpan.FromMinutes(4)));
        var hours = Row(Up(lastRx: Now - TimeSpan.FromHours(3)));

        Assert.Equal("last frame 12s ago", seconds.LastFrameLine);
        Assert.Equal("last frame 4 min ago", minutes.LastFrameLine);
        Assert.Equal("last frame 3 h ago", hours.LastFrameLine);
    }

    [Fact]
    public void The_most_recent_direction_wins()
    {
        var row = Row(Up(lastTx: Now - TimeSpan.FromMinutes(9), lastRx: Now - TimeSpan.FromSeconds(5)));

        Assert.Equal("last frame 5s ago", row.LastFrameLine);
    }

    [Fact]
    public void A_down_port_shows_no_age_because_the_fault_line_says_more()
    {
        var row = Row(new PortStatus
        {
            PortNum = 1, Id = "vhf", IsActive = false,
            StatusMessage = "COM254 failed", LastRx = Now - TimeSpan.FromHours(1),
        });

        Assert.Equal("", row.LastFrameLine);
        Assert.False(row.HasLastFrame);
    }

    private static PortStatus Up(DateTimeOffset? lastRx = null, DateTimeOffset? lastTx = null) => new()
    {
        PortNum = 1, Id = "vhf", IsActive = true, LastRx = lastRx, LastTx = lastTx,
    };

    private static PortRow Row(PortStatus status) => PortRow.From(status, [], Now);
}
