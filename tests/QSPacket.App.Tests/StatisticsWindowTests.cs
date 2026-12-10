using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The statistics window only draws what Core works out, so these tests check
/// the drawing: rows replaced rather than appended, bars in time order, and an
/// empty file reading as words.
/// </summary>
public sealed class StatisticsWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);

    private static StatisticsReport Report(params int[] framesPerDay)
    {
        var store = new StatisticsStore(
            Path.Combine(Path.GetTempPath(), "qspacket-stats-window-tests", StatisticsStore.FileName), 90);

        for (int i = 0; i < framesPerDay.Length; i++)
        {
            store.RecordFrames(1, framesPerDay[i], 0, 0, Now.AddDays(i - framesPerDay.Length + 1));
        }

        return StatisticsReportBuilder.Build(store, Now);
    }

    [Fact]
    public void TheWindowFillsFromTheReport()
    {
        var vm = new StatisticsWindowViewModel(() => Report(10, 20));

        Assert.Equal(2, vm.Days.Count);
        Assert.False(vm.IsEmpty);
        Assert.True(vm.HasDays);
        Assert.Equal(2, vm.Bars.Count);
        Assert.Contains("frames", vm.SummaryLine);
    }

    [Fact]
    public void TheBarsRunOldestToNewest()
    {
        var vm = new StatisticsWindowViewModel(() => Report(10, 20));

        // 10 frames on the older day, 20 on the newer: the newer bar is taller.
        Assert.True(vm.Bars[1].Height > vm.Bars[0].Height);
    }

    [Fact]
    public void AnEmptyFileReadsAsWords()
    {
        var vm = new StatisticsWindowViewModel(() => Report());

        Assert.Empty(vm.Days);
        Assert.Empty(vm.Bars);
        Assert.True(vm.IsEmpty);
        Assert.Contains("Nothing has been counted yet", vm.EmptyLine);
    }

    [Fact]
    public void ARefreshReplacesTheRowsAndDoesNotAppend()
    {
        var report = Report(10, 20);
        var vm = new StatisticsWindowViewModel(() => report);

        vm.Refresh();
        vm.Refresh();

        Assert.Equal(2, vm.Days.Count);
        Assert.Equal(2, vm.Bars.Count);
    }

    [Fact]
    public void TheMetricAndRangeChangeWhatIsDrawn()
    {
        var vm = new StatisticsWindowViewModel(() => Report(10, 20));

        vm.SelectedMetric = "Messages";

        Assert.Contains("Messages", vm.ChartCaption);
        Assert.Equal(2, vm.Bars.Count);

        vm.SelectedRange = "7 days";

        Assert.Equal(2, vm.Bars.Count);

        // No messages in the test data, so the scale still has a top of 1.
        Assert.Equal("1", vm.AxisTop);
    }

    [Fact]
    public void TheCsvHasAHeaderAndOneLinePerRow()
    {
        StatisticsReport report = Report(10, 20);

        string[] lines = StatisticsWindowViewModel.Csv(report.Rows)
            .TrimEnd()
            .Split(Environment.NewLine);

        Assert.Equal("Day,Frames,Out,In,Stations,Connects,Messages,Forwards,Uptime", lines[0]);
        Assert.Equal(3, lines.Length);
    }

    [Fact]
    public void TheRetentionAndTheFileAreNamed()
    {
        var vm = new StatisticsWindowViewModel(() => Report(5));

        Assert.Contains("Retention", vm.RetentionLine);
        Assert.Contains("stats.json", vm.FileLine);
    }
}
