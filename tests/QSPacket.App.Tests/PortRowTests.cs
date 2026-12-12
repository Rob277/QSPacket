using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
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
    public void Seconds_and_minutes_are_written_in_words_and_older_frames_as_a_time()
    {
        var seconds = Row(Up(lastRx: Now - TimeSpan.FromSeconds(12)));
        var minutes = Row(Up(lastRx: Now - TimeSpan.FromMinutes(4)));
        var old = Row(Up(lastRx: Now - TimeSpan.FromHours(3)));

        Assert.Equal("last frame 12 s ago", seconds.LastFrameLine);
        Assert.Equal("last frame 4 min ago", minutes.LastFrameLine);

        // §5.2: over an hour old is the time it happened, not an age in hours.
        Assert.Equal(
            $"last frame {Now.AddHours(-3).LocalDateTime:HH:mm:ss}", old.LastFrameLine);
    }

    /// <summary>
    /// The boundaries of §5.2: the seconds reading ends at 60 s, the minutes
    /// reading at 60 min, and past that the time is shown.
    /// </summary>
    [Theory]
    [InlineData(59, "last frame 59 s ago")]
    [InlineData(60, "last frame 1 min ago")]
    [InlineData(59 * 60, "last frame 59 min ago")]
    public void The_boundaries_follow_the_spec(int ageSeconds, string expected)
    {
        var row = Row(Up(lastRx: Now - TimeSpan.FromSeconds(ageSeconds)));

        Assert.Equal(expected, row.LastFrameLine);
    }

    /// <summary>At exactly 60 min the age becomes the time of the frame.</summary>
    [Fact]
    public void An_hour_old_frame_shows_its_time()
    {
        var at = Now - TimeSpan.FromMinutes(60);
        var row = Row(Up(lastRx: at));

        Assert.Equal($"last frame {at.LocalDateTime:HH:mm:ss}", row.LastFrameLine);
    }

    /// <summary>
    /// The line is redrawn on the one-second tick, so a fraction of a second
    /// does not change it and a second does.
    /// </summary>
    [Fact]
    public void The_line_changes_at_most_once_a_second()
    {
        var status = Up(lastRx: Now - TimeSpan.FromSeconds(12));

        Assert.Equal("last frame 12 s ago", PortRow.From(status, [], Now).LastFrameLine);
        Assert.Equal("last frame 12 s ago", PortRow.From(status, [], Now.AddMilliseconds(999)).LastFrameLine);
        Assert.Equal("last frame 13 s ago", PortRow.From(status, [], Now.AddSeconds(1)).LastFrameLine);
    }

    [Fact]
    public void The_most_recent_direction_wins()
    {
        var row = Row(Up(lastTx: Now - TimeSpan.FromMinutes(9), lastRx: Now - TimeSpan.FromSeconds(5)));

        Assert.Equal("last frame 5 s ago", row.LastFrameLine);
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

    /// <summary>
    /// A down port with real diagnostics shows the reason once: in the card's
    /// summary. The chain line names the links, and its own line says what the
    /// failed link is; the full chain waits in Details.
    /// </summary>
    [Fact]
    public void A_down_port_with_diagnostics_shows_its_reason_once()
    {
        var status = new PortStatus
        {
            PortNum = 1,
            Id = "hf",
            IsActive = false,
            StatusMessage = "COM254 could not be opened: the device is in use by another program",
            FailedStage = PortFailureStage.Device,
        };

        var config = new PortConfig
        {
            PortNum = 1, Id = "hf", Type = "KISS", ComPort = "COM254", BaudRate = 9600,
        };

        var row = new PortRow(
            1, "hf", "KISS", "AX.25", "DOWN", status.StatusMessage,
            0, 0, 0, 0, 0, 0, [])
        {
            Diagnostics = PortDiagnostics.Build(status, config, [], 0, 0),
        };

        int shown = new[] { row.SummaryText, row.FaultChainLine, row.FaultChainReason, row.FaultAdvice }
            .Count(text => text.Contains("could not be opened", StringComparison.Ordinal));

        Assert.Equal(1, shown);
        Assert.Contains("Port hf down", row.FaultChainLine);
    }

    private static PortStatus Up(DateTimeOffset? lastRx = null, DateTimeOffset? lastTx = null) => new()
    {
        PortNum = 1, Id = "vhf", IsActive = true, LastRx = lastRx, LastTx = lastTx,
    };

    private static PortRow Row(PortStatus status) => PortRow.From(status, [], Now);
}
