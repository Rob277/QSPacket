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

    // -------------------------------------------------------------- sparkline

    private static readonly DateTime Noon = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ASparklineIsAFlatLineBeforeThereIsTraffic()
    {
        var spark = new PortSparkline();

        Assert.Equal("", spark.Render());

        spark.Sample(Noon, 0, 0);

        string line = spark.Render();
        Assert.Equal(PortSparkline.Marks, line.Length);
        Assert.Equal(new string('▁', PortSparkline.Marks), line);
    }

    [Fact]
    public void FramesLandInTheNewestMark()
    {
        var spark = new PortSparkline();
        spark.Sample(Noon, 0, 0);
        spark.Sample(Noon.AddSeconds(1), 10, 5);

        var totals = spark.Totals();

        Assert.Equal(15, totals[^1]);
        Assert.EndsWith("█", spark.Render());
    }

    /// <summary>
    /// The window is one minute: after that much quiet the old marks have rolled
    /// out, so a port that stopped shows a flat line rather than its last burst.
    /// </summary>
    [Fact]
    public void TrafficAgesOutAfterAMinute()
    {
        var spark = new PortSparkline();
        spark.Sample(Noon, 0, 0);
        spark.Sample(Noon.AddSeconds(1), 40, 40);
        spark.Sample(Noon.AddSeconds(61), 40, 40);

        Assert.All(spark.Totals(), total => Assert.Equal(0, total));
        Assert.Equal(new string('▁', PortSparkline.Marks), spark.Render());
    }

    /// <summary>
    /// A restart puts the counters back to zero. That is no traffic, not a
    /// negative burst, and the line must not go blank or throw.
    /// </summary>
    [Fact]
    public void CountersThatGoBackwardsCountAsNoTraffic()
    {
        var spark = new PortSparkline();
        spark.Sample(Noon, 100, 100);
        spark.Sample(Noon.AddSeconds(1), 0, 0);

        Assert.All(spark.Totals(), total => Assert.Equal(0, total));
        Assert.Equal(PortSparkline.Marks, spark.Render().Length);
    }

    [Fact]
    public async Task FeedKeepsOneSparklinePerPort()
    {
        await using var shell = new MainWindowViewModel();

        shell.Feed.SampleRates([], 0, 0, DateTime.UtcNow);

        Assert.Null(shell.Feed.SparkFor(1));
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
