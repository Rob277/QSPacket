using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The status bar is its own subject now. These tests pin the words it says, so
/// a later move of the bar cannot change what a sysop reads at the bottom of
/// the window.
/// </summary>
public sealed class StatusBarViewModelTests
{
    [Fact]
    public void ANodeWithNoCallSignSaysSoRatherThanLeavingAGap()
    {
        string line = StatusBarViewModel.Describe("", "", 0, 0, 0, "0:00");

        Assert.StartsWith("Not configured", line);
        Assert.DoesNotContain("()", line);
    }

    [Fact]
    public void TheBarsSentenceCarriesTheAliasWhenThereIsOne()
    {
        string line = StatusBarViewModel.Describe("W1ABC-7", "BLU", 2, 1, 3, "1:02");

        Assert.StartsWith("W1ABC-7 (BLU)", line);
        Assert.Contains("2 nodes", line);
        Assert.Contains("up 1:02", line);

        // The port count lives in the chip, so the sentence must not repeat it.
        Assert.DoesNotContain("ports up", line);
    }

    [Fact]
    public void TheChipsFollowTheFactsHandedIn()
    {
        var bar = new StatusBarViewModel();

        bar.Apply("W1ABC-7", "BLU", 1, 2, 0, 0, 0, "0:10", 0);

        Assert.Equal("1 of 2 down", bar.PortsChip);
        Assert.True(bar.PortsChipWarning);
        Assert.Equal("no stations", bar.SessionsChip);
        Assert.Equal("no mail waiting", bar.MailChip);
    }

    [Fact]
    public void TheMailChipFollowsThePendingCountWithoutANewApply()
    {
        var bar = new StatusBarViewModel();

        bar.PendingMail = 4;

        Assert.Equal("4 messages waiting", bar.MailChip);
    }
}
