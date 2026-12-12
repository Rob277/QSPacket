using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

public class DashboardTests
{
    private static readonly DateTime Start = new(2026, 12, 9, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TwoSamplesThirtySecondsApart_GiveAPerMinuteRate()
    {
        var rate = new TrafficRate();
        rate.Sample(Start, 0, 0);
        rate.Sample(Start.AddSeconds(30), 30, 60);

        Assert.Equal(60, rate.FramesInPerMinute, 3);
        Assert.Equal(120, rate.FramesOutPerMinute, 3);
    }

    [Fact]
    public void OneSample_IsNotARate()
    {
        var rate = new TrafficRate();
        rate.Sample(Start, 100, 200);

        Assert.Equal(0, rate.FramesInPerMinute);
        Assert.Equal(0, rate.FramesOutPerMinute);
    }

    [Fact]
    public void SamplesOlderThanTheWindow_RollOff()
    {
        var rate = new TrafficRate();
        rate.Sample(Start, 0, 0);
        rate.Sample(Start.AddSeconds(120), 120, 120);   // 60/min so far
        rate.Sample(Start.AddSeconds(180), 180, 180);   // only the last minute counts

        Assert.Equal(60, rate.FramesInPerMinute, 3);
    }

    [Fact]
    public void ACounterThatGoesBackwards_StartsAgain()
    {
        var rate = new TrafficRate();
        rate.Sample(Start, 500, 500);
        rate.Sample(Start.AddSeconds(30), 5, 5);
        rate.Sample(Start.AddSeconds(60), 35, 35);

        Assert.Equal(60, rate.FramesInPerMinute, 3);
    }

    [Fact]
    public void Activity_IsNewestFirst()
    {
        List<ActivityRow> rows = [.. RecentActivity.Render(
        [
            new ActivityEntry(Start, ActivityEntry.Info, "first"),
            new ActivityEntry(Start.AddMinutes(2), ActivityEntry.Warning, "third"),
            new ActivityEntry(Start.AddMinutes(1), ActivityEntry.Info, "second"),
        ])];

        Assert.Equal(["third", "second", "first"], rows.Select(r => r.Text));
    }

    /// <summary>
    /// The displayed time is HH:mm:ss, so "23:59:00" sorts above "00:00:30"
    /// as text. The list must follow the date, not that text.
    /// </summary>
    [Fact]
    public void Activity_AcrossMidnight_StaysNewestFirst()
    {
        var beforeMidnight = new DateTime(2026, 12, 9, 23, 59, 0, DateTimeKind.Utc);
        var afterMidnight = new DateTime(2026, 12, 10, 0, 0, 30, DateTimeKind.Utc);

        List<ActivityRow> rows = [.. RecentActivity.Render(
        [
            new ActivityEntry(beforeMidnight, ActivityEntry.Info, "before midnight"),
            new ActivityEntry(afterMidnight, ActivityEntry.Info, "after midnight"),
        ])];

        Assert.Equal(["after midnight", "before midnight"], rows.Select(r => r.Text));
        Assert.Equal(["00:00:30", "23:59:00"], rows.Select(r => r.Time));
    }

    [Fact]
    public void Activity_IsCapped()
    {
        IEnumerable<ActivityEntry> many = Enumerable.Range(0, 250)
            .Select(i => new ActivityEntry(Start.AddSeconds(i), ActivityEntry.Info, $"line {i}"));

        IReadOnlyList<ActivityRow> rows = RecentActivity.Render(many, cap: 200);

        Assert.Equal(200, rows.Count);
        Assert.Equal("line 249", rows[0].Text);
        Assert.Equal("line 50", rows[^1].Text);
    }

    [Fact]
    public void TheFilterKeepsOnlyWhatWasAskedFor()
    {
        List<ActivityEntry> entries =
        [
            new(Start, ActivityEntry.Info, "info"),
            new(Start.AddSeconds(1), ActivityEntry.Warning, "warn"),
            new(Start.AddSeconds(2), ActivityEntry.Error, "error"),
        ];

        Assert.Equal(3, RecentActivity.Render(entries).Count);
        Assert.Equal(["error", "warn"],
            RecentActivity.Render(entries, ActivityFilter.WarningAndWorse).Select(r => r.Text));
        Assert.Equal(["error"],
            RecentActivity.Render(entries, ActivityFilter.Errors).Select(r => r.Text));
    }

    [Fact]
    public void ARowCarriesTheWordsForItsSeverity()
    {
        List<ActivityRow> rows = [.. RecentActivity.Render(
        [
            new ActivityEntry(Start, ActivityEntry.Error, "bad"),
        ])];

        Assert.Equal("error", rows[0].Severity);
        Assert.Equal("12:00:00", rows[0].Time);
        Assert.Equal(ActivityEntry.Error, rows[0].Level);
    }

    [Fact]
    public void PortsText_NeverHidesADownPort()
    {
        Assert.Equal("11 of 12 up", Empty(up: 11, total: 12).PortsText);
        Assert.Equal("0 of 1 up", Empty(up: 0, total: 1).PortsText);
        Assert.Equal("no ports", Empty(up: 0, total: 0).PortsText);
    }

    [Fact]
    public void EmptyNumbersReadAsWords()
    {
        Assert.Equal("no stations connected", DashboardSnapshot.Empty.SessionsText);
        Assert.Equal("no mail held", DashboardSnapshot.Empty.MailText);
        Assert.Equal("nothing to fix", DashboardSnapshot.Empty.FaultsText);
        Assert.Equal("no ports", DashboardSnapshot.Empty.PortsText);
        Assert.Contains("idle", DashboardSnapshot.Empty.TrafficText);
    }

    [Fact]
    public void MailText_NamesBothSides()
    {
        Assert.Equal("3 held, 2 waiting", (DashboardSnapshot.Empty with { MailHeld = 3, MailPending = 2 }).MailText);
        Assert.Equal("4 waiting to go", (DashboardSnapshot.Empty with { MailPending = 4 }).MailText);
    }

    [Fact]
    public void RateText_SwitchesFromMinuteToSecond()
    {
        Assert.Equal("idle", DashboardSnapshot.RateText(0));
        Assert.Equal("12/min", DashboardSnapshot.RateText(12));
        Assert.Equal("3.5/s", DashboardSnapshot.RateText(210));
    }

    [Fact]
    public void IsHealthy_NeedsEveryPortUpAndNothingToFix()
    {
        Assert.True(Empty(up: 2, total: 2).IsHealthy);
        Assert.False(Empty(up: 1, total: 2).IsHealthy);
        Assert.False((Empty(up: 2, total: 2) with { Faults = 1 }).IsHealthy);
    }

    private static DashboardSnapshot Empty(int up, int total) =>
        DashboardSnapshot.Empty with { PortsUp = up, PortsTotal = total };
}
