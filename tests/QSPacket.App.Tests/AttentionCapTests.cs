using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Attention shows three rows: faults first, then warnings, and within one
/// severity the order the feed gave. What is left over is counted and linked,
/// never dropped.
/// </summary>
public class AttentionCapTests
{
    private static ActivityRow Row(string text, int level, string severity) =>
        new("", severity, text, level);

    private static DashboardViewModel Filled(params ActivityRow[] rows)
    {
        var dashboard = new DashboardViewModel();
        dashboard.Refresh(DashboardSnapshot.Empty, [], rows);
        return dashboard;
    }

    [Fact]
    public void AtMostThreeRowsAreShown()
    {
        DashboardViewModel dashboard = Filled(
            Row("w1", ActivityEntry.Warning, "warning"),
            Row("w2", ActivityEntry.Warning, "warning"),
            Row("w3", ActivityEntry.Warning, "warning"),
            Row("w4", ActivityEntry.Warning, "warning"),
            Row("w5", ActivityEntry.Warning, "warning"));

        Assert.Equal(3, dashboard.Faults.Count);
        Assert.Equal(2, dashboard.MoreFaults);
        Assert.True(dashboard.HasMoreFaults);
        Assert.Equal("and 2 more", dashboard.MoreFaultsText);

        // The count is the whole list, not the three on screen.
        Assert.Equal("5 faults", dashboard.FaultsText);
    }

    [Fact]
    public void AFaultOutranksAWarning()
    {
        DashboardViewModel dashboard = Filled(
            Row("warning first in the feed", ActivityEntry.Warning, "warning"),
            Row("fault second in the feed", ActivityEntry.Error, "error"));

        Assert.Equal("fault second in the feed", dashboard.Faults[0].Text);
        Assert.Equal("warning first in the feed", dashboard.Faults[1].Text);
    }

    [Fact]
    public void WithinOneSeverityTheFeedOrderIsKept()
    {
        // The feed builds its rows newest first where it has a time, so keeping
        // its order is keeping recency.
        DashboardViewModel dashboard = Filled(
            Row("newest", ActivityEntry.Error, "error"),
            Row("middle", ActivityEntry.Error, "error"),
            Row("oldest", ActivityEntry.Error, "error"));

        Assert.Equal(
            ["newest", "middle", "oldest"],
            dashboard.Faults.Select(row => row.Text));
        Assert.False(dashboard.HasMoreFaults);
    }

    [Fact]
    public void ThreeRowsWithOneLeftOverCountOneMore()
    {
        DashboardViewModel dashboard = Filled(
            Row("a", ActivityEntry.Error, "error"),
            Row("b", ActivityEntry.Error, "error"),
            Row("c", ActivityEntry.Error, "error"),
            Row("d", ActivityEntry.Warning, "warning"));

        Assert.Equal(3, dashboard.Faults.Count);
        Assert.Equal(1, dashboard.MoreFaults);
        Assert.Equal("and 1 more", dashboard.MoreFaultsText);
    }

    /// <summary>
    /// The hidden rows are warnings, so each one is a row in the Warnings
    /// table: the overflow line opens that table.
    /// </summary>
    [Fact]
    public void HiddenWarningsLinkToTheWarningsTable()
    {
        int warnings = 0, log = 0;
        var dashboard = new DashboardViewModel(() => warnings++, () => log++);

        dashboard.Refresh(
            DashboardSnapshot.Empty,
            [],
            [
                Row("w1", ActivityEntry.Warning, "warning"),
                Row("w2", ActivityEntry.Warning, "warning"),
                Row("w3", ActivityEntry.Warning, "warning"),
                Row("w4", ActivityEntry.Warning, "warning"),
            ]);

        Assert.True(dashboard.MoreFaultsAreWarnings);
        Assert.Contains("Warnings", dashboard.MoreFaultsTarget);

        dashboard.ShowMoreCommand.Execute(null);

        Assert.Equal(1, warnings);
        Assert.Equal(0, log);
    }

    /// <summary>
    /// A runtime fault is not a row in the Warnings table, so a remainder with
    /// one in it is read in the log instead.
    /// </summary>
    [Fact]
    public void HiddenFaultsLinkToTheLog()
    {
        int warnings = 0, log = 0;
        var dashboard = new DashboardViewModel(() => warnings++, () => log++);

        dashboard.Refresh(
            DashboardSnapshot.Empty,
            [],
            [
                Row("f1", ActivityEntry.Error, "error"),
                Row("f2", ActivityEntry.Error, "error"),
                Row("f3", ActivityEntry.Error, "error"),
                Row("f4", ActivityEntry.Error, "error"),
                Row("f5", ActivityEntry.Warning, "warning"),
            ]);

        Assert.False(dashboard.MoreFaultsAreWarnings);
        Assert.Equal("log", dashboard.MoreFaultsTarget);

        dashboard.ShowMoreCommand.Execute(null);

        Assert.Equal(0, warnings);
        Assert.Equal(1, log);
    }

    [Fact]
    public void EveryRowCarriesAtMostOneAction()
    {
        var withAction = new ActivityRow(
            "", "error", "Failed: ARDOPCALL is empty.", ActivityEntry.Error,
            "Open Setup", "setup:Network");

        DashboardViewModel dashboard = Filled(withAction);

        ActivityRow shown = Assert.Single(dashboard.Faults);

        Assert.True(shown.HasAction);
        Assert.Equal("Open Setup", shown.ActionLabel);
        Assert.Equal("setup:Network", shown.ActionKey);
    }

    /// <summary>
    /// The grouped configuration-warning row is a warning, so a fault still
    /// comes first: six exposure notes cannot push a fault off the list.
    /// </summary>
    [Fact]
    public void TheGroupedWarningRowNeverDisplacesAFault()
    {
        ActivityRow review = ReviewWarnings.Row(
            [new ConfigNote("no-model", NoteSeverity.Warning, "the model is missing")])!;

        DashboardViewModel dashboard = Filled(
            review,
            Row("a fault", ActivityEntry.Error, "error"),
            Row("w1", ActivityEntry.Warning, "warning"),
            Row("w2", ActivityEntry.Warning, "warning"));

        Assert.Equal("a fault", dashboard.Faults[0].Text);
        Assert.Contains(dashboard.Faults, row => row.Text == review.Text);
        Assert.Equal(3, dashboard.Faults.Count);
    }

    [Fact]
    public void ADownPortWithNoNoteJoinsTheListOnce()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(
            DashboardSnapshot.Empty,
            [],
            [Row("Port is down: VHF (audio device not found)", ActivityEntry.Error, "error")],
            ["VHF (audio device not found)"]);

        Assert.Single(dashboard.Faults);
    }
}
