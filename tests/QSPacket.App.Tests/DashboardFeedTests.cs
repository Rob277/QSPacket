using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using QSPacket.App.ViewModels;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The two subjects split out of the window in chunk 30. These check that the
/// shell hands over and the subject does the work, so a later change cannot put
/// the rules back in the window without a test noticing.
/// </summary>
public sealed class DashboardFeedTests
{
    [Fact]
    public async Task FeedFillsTheDashboardFromOneReading()
    {
        await using var shell = new MainWindowViewModel();
        var dashboard = new DashboardViewModel();

        shell.Feed.Refresh(dashboard, shell.State, new DashboardReadings(
            Sessions: 2,
            MailHeld: 3,
            MailPending: 1,
            RmsState: "off",
            HfState: "Off",
            FaultNotes: ["no node callsign set"]));

        Assert.Equal("1 fault", dashboard.FaultsText);
        Assert.True(dashboard.HasFaults);
        Assert.Single(dashboard.Faults);
        Assert.False(dashboard.HasDownPorts);
    }

    [Fact]
    public async Task FeedKeepsOneRateSamplerPerPort()
    {
        await using var shell = new MainWindowViewModel();

        shell.Feed.SampleRates([], 0, 0, DateTime.UtcNow);

        Assert.Null(shell.Feed.RateFor(1));
    }

    [Fact]
    public async Task NoticesToggleSavesAndSaysTheState()
    {
        await using var shell = new MainWindowViewModel();
        bool before = shell.Notices.NewMailMenuText.EndsWith("on", StringComparison.Ordinal);

        shell.Notices.ToggleNewMailCommand.Execute(null);

        Assert.Equal($"New mail: {(before ? "off" : "on")}", shell.Notices.NewMailMenuText);
        Assert.NotEqual(before, shell.Layout.Notices.NewMail);
    }

    [Fact]
    public async Task DismissingANoticeLeavesTheRest()
    {
        await using var shell = new MainWindowViewModel();

        // The first reading is only a baseline, so the port must be up once
        // before going down for a notice to be raised.
        shell.Notices.Sample(
            new NoticeSample(0, "", [], [new NoticePort(2, true, "up", "PORT2")], []),
            DateTimeOffset.Now);
        shell.Notices.Sample(
            new NoticeSample(0, "", [], [new NoticePort(2, false, "no route", "PORT2")], []),
            DateTimeOffset.Now.AddSeconds(1));

        Assert.True(shell.Notices.HasNotices);
        var item = shell.Notices.Items[0];
        item.Dismiss.Execute(null);
        Assert.Empty(shell.Notices.Items);
        Assert.False(shell.Notices.HasNotices);
    }
}
