using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The daily statistics: the record, the rollover, the retention and the panel
/// sums. No node and no clock: every day here is a fixed date, so a test can
/// say "tomorrow" and mean it.
/// </summary>
public sealed class StatisticsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qspacket-stats-" + Guid.NewGuid().ToString("N"));

    public StatisticsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string StorePath => Path.Combine(_dir, "stats.json");

    private static DateTimeOffset At(int day, int hour = 12) =>
        new(2026, 12, day, hour, 0, 0, TimeSpan.Zero);

    private StatisticsStore NewStore(int retention = 90) => new(StorePath, retention);

    // ------------------------------------------------------------------ records

    [Fact]
    public void ANewDayIsCreatedOnceAndCounted()
    {
        var store = NewStore();

        store.RecordFrames(1, 10, 4, 1, At(9));
        store.RecordFrames(1, 5, 2, 0, At(9));

        var day = store.For(At(9));

        Assert.Equal("2026-12-09", day.Date);
        Assert.Equal(15, day.Ports[1].Tx);
        Assert.Equal(6, day.Ports[1].Rx);
        Assert.Equal(1, day.Ports[1].Bad);
        Assert.Single(store.Days);
    }

    [Fact]
    public void MidnightStartsANewDay()
    {
        var store = NewStore();

        store.RecordFrames(1, 10, 0, 0, At(9, 23));
        store.RecordFrames(1, 3, 0, 0, new DateTimeOffset(2026, 12, 10, 0, 0, 1, TimeSpan.Zero));

        Assert.Equal(2, store.Days.Count);
        Assert.Equal("2026-12-10", store.Days[0].Date);
        Assert.Equal(3, store.Days[0].Ports[1].Tx);
    }

    [Fact]
    public void ANegativeDeltaIsARestartNotMinusTraffic()
    {
        var store = NewStore();

        store.RecordFrames(2, 100, 50, 0, At(9));
        store.RecordFrames(2, -100, -50, -2, At(9));

        Assert.Equal(100, store.For(At(9)).Ports[2].Tx);
        Assert.Equal(50, store.For(At(9)).Ports[2].Rx);
    }

    [Fact]
    public void AStationCountsOnceADayAndAgainTheNextDay()
    {
        var store = NewStore();

        Assert.True(store.RecordStation("gb7abc", At(9)));
        Assert.True(store.RecordStation("GB7ABC-1".Substring(0, 6), At(9)));
        Assert.True(store.RecordStation("M0ABC", At(9)));
        Assert.True(store.RecordStation("GB7ABC", At(10)));

        Assert.Equal(2, store.For(At(9)).StationsSeen);
        Assert.Equal(1, store.For(At(10)).StationsSeen);
    }

    [Fact]
    public void TheStationCapCountsTheRestWithoutNamingThem()
    {
        var store = NewStore();

        for (int i = 0; i <= StatisticsLimits.MaxStationsPerDay + 4; i++)
        {
            store.RecordStation($"G{i}ABC", At(9));
        }

        var day = store.For(At(9));
        Assert.Equal(StatisticsLimits.MaxStationsPerDay, day.Stations.Count);
        Assert.Equal(5, day.StationsOmitted);
        Assert.Equal(StatisticsLimits.MaxStationsPerDay + 5, day.StationsSeen);
    }

    [Fact]
    public void ConnectsAreCountedAndRefusalsGroupedByTheirFirstWord()
    {
        var store = NewStore();

        store.RecordConnect(true, "admitted", At(9));
        store.RecordConnect(false, "Licence not in the database.", At(9));
        store.RecordConnect(false, "Licence missing for M0XYZ.", At(9));
        store.RecordConnect(false, "Blocked by the sysop.", At(9));

        var day = store.For(At(9));

        Assert.Equal(1, day.ConnectsAccepted);
        Assert.Equal(3, day.ConnectsRefused);
        Assert.Equal(2, day.RefusalReasons["licence"]);
        Assert.Equal(1, day.RefusalReasons["blocked"]);
    }

    [Fact]
    public void MessagesAndForwardsLandInTheirOwnCounters()
    {
        var store = NewStore();

        store.RecordMessage(left: true, At(9));
        store.RecordMessage(left: false, At(9));
        store.RecordForward(ok: true, At(9));
        store.RecordForward(ok: false, At(9));

        var day = store.For(At(9));

        Assert.Equal(1, day.MessagesLeft);
        Assert.Equal(1, day.MessagesSent);
        Assert.Equal(1, day.ForwardsOk);
        Assert.Equal(1, day.ForwardsFailed);
    }

    [Fact]
    public void UptimeIsThePartOfTheDayTheNodeRan()
    {
        var store = NewStore();

        // Started at noon, sampled at 14:00: two hours, not fourteen.
        store.RecordUptime(At(9, 12), At(9, 14));

        Assert.Equal(7200, store.For(At(9)).UptimeSeconds);

        // A later sample with an earlier reading does not shrink the day.
        store.RecordUptime(At(9, 13), At(9, 13));
        Assert.Equal(7200, store.For(At(9)).UptimeSeconds);
    }

    // ---------------------------------------------------------------- retention

    [Fact]
    public void RetentionDropsTheOldestDay()
    {
        var store = NewStore(retention: 3);

        for (int day = 1; day <= 6; day++) store.RecordFrames(1, 1, 0, 0, At(day));

        store.ApplyRetention(At(6));

        Assert.Equal(3, store.Days.Count);
        Assert.Equal(["2026-12-06", "2026-12-05", "2026-12-04"], store.Days.Select(d => d.Date).ToArray());
    }

    [Fact]
    public void RetentionZeroKeepsTodayOnly()
    {
        var store = NewStore(retention: 0);

        store.RecordFrames(1, 1, 0, 0, At(8));
        store.RecordFrames(1, 1, 0, 0, At(9));

        store.ApplyRetention(At(9));

        Assert.Single(store.Days);
        Assert.Equal("2026-12-09", store.Days[0].Date);
    }

    [Fact]
    public void RetentionIsClampedBothWays()
    {
        Assert.Equal(0, StatisticsLimits.ClampRetention(-5));
        Assert.Equal(StatisticsLimits.MaxRetentionDays, StatisticsLimits.ClampRetention(99_999));
        Assert.Equal(StatisticsLimits.DefaultRetentionDays,
            StatisticsLimits.ClampRetention(StatisticsLimits.DefaultRetentionDays));
    }

    [Fact]
    public void AFutureDayIsDroppedAsAClockThatMoved()
    {
        var store = NewStore(retention: 5);

        store.RecordFrames(1, 1, 0, 0, At(20));
        store.ApplyRetention(At(9));

        Assert.Empty(store.Days);
    }

    // --------------------------------------------------------------------- file

    [Fact]
    public void TheFileRoundTripsWithoutATemporaryFileLeftBehind()
    {
        var store = NewStore();

        store.RecordFrames(1, 10, 5, 0, At(9));
        store.RecordStation("GB7ABC", At(9));
        store.RecordConnect(false, "Busy.", At(9));
        store.Save();

        Assert.True(File.Exists(StorePath));
        Assert.False(File.Exists(StorePath + ".tmp"));

        var reloaded = StatisticsStore.Load(StorePath, 90);

        Assert.Equal(10, reloaded.Days[0].Ports[1].Tx);
        Assert.Equal("GB7ABC", reloaded.Days[0].Stations[0]);
        Assert.Equal(1, reloaded.Days[0].RefusalReasons["busy"]);
    }

    [Fact]
    public void ABrokenFileReadsAsEmpty()
    {
        File.WriteAllText(StorePath, "{ this is not json");

        var store = StatisticsStore.Load(StorePath, 90);

        Assert.Empty(store.Days);
    }

    [Fact]
    public void ARetentionBelowWhatTheFileHoldsIsAppliedOnLoad()
    {
        var store = NewStore(retention: 30);
        for (int day = 1; day <= 12; day++) store.RecordFrames(1, 1, 0, 0, At(day));
        store.Save();

        var reloaded = StatisticsStore.Load(StorePath, 5);
        reloaded.ApplyRetention(At(12));

        Assert.Equal(5, reloaded.Days.Count);
    }

    // ------------------------------------------------------------------- totals

    [Fact]
    public void TotalsAddUpTheKeptDays()
    {
        var store = NewStore();

        store.RecordFrames(1, 10, 10, 0, At(9));
        store.RecordFrames(1, 30, 0, 0, At(10));
        store.RecordConnect(true, "admitted", At(9));
        store.RecordMessage(left: true, At(9));
        store.RecordForward(ok: true, At(9));
        store.RecordStation("M0ABC", At(9));

        var totals = store.Totals();

        Assert.Equal(40, totals.FramesTx);
        Assert.Equal(10, totals.FramesRx);
        Assert.Equal(1, totals.ConnectsAccepted);
        Assert.Equal(1, totals.MessagesLeft);
        Assert.Equal(1, totals.ForwardsOk);
        Assert.Equal(1, totals.StationsSeen);
        Assert.Equal("2026-12-10", totals.BusiestDay);
        Assert.Equal(30, totals.BusiestDayFrames);
    }

    // -------------------------------------------------------------------- chart

    [Fact]
    public void BarsScaleToTheLargestDay()
    {
        var heights = StatisticsChart.BarHeights([10, 20, 0], 100);

        Assert.Equal(50, heights[0]);
        Assert.Equal(100, heights[1]);
        Assert.Equal(0, heights[2]);
    }

    [Fact]
    public void AQuietDayStillHasABar()
    {
        var heights = StatisticsChart.BarHeights([1000, 1], 100);

        Assert.True(heights[1] >= 1);
    }

    [Fact]
    public void NoDaysMeansNoBars() => Assert.Empty(StatisticsChart.BarHeights([], 100));

    // ------------------------------------------------------------------- report

    [Fact]
    public void TheReportReadsDaysNewestFirstAndTheChartOldestFirst()
    {
        var store = NewStore();

        store.RecordFrames(1, 10, 0, 0, At(8));
        store.RecordFrames(1, 30, 0, 0, At(9));

        var report = StatisticsReportBuilder.Build(store, At(9));

        Assert.Equal(2, report.Rows.Count);
        Assert.Equal("2026-12-09", report.Rows[0].Date);
        Assert.Equal("2026-12-08", report.Rows[1].Date);
        Assert.True(report.Bars[0] < report.Bars[1]);
        Assert.True(report.HasDays);
    }

    [Fact]
    public void TheReportSaysWhatRetentionMeans()
    {
        var store = NewStore(retention: 0);
        store.RecordFrames(1, 1, 0, 0, At(9));

        var report = StatisticsReportBuilder.Build(store, At(9));

        Assert.Contains("only today", report.RetentionLine);
        Assert.Contains("stats.json", report.FileLine);
    }

    [Fact]
    public void AnEmptyFileSaysSoInWords()
    {
        var report = StatisticsReportBuilder.Build(NewStore(), At(9));

        Assert.False(report.HasDays);
        Assert.Contains("Nothing has been counted yet", report.EmptyLine);
    }

    [Fact]
    public void ADayLabelAndDurationReadForAPerson()
    {
        Assert.Equal("Wed 9 Dec", StatisticsReportBuilder.Label("2026-12-09"));
        Assert.Equal("2 h 05 m", StatisticsReportBuilder.Duration(7500));
        Assert.Equal("24 h", StatisticsReportBuilder.Duration(86400));
        Assert.Equal("—", StatisticsReportBuilder.Duration(0));
    }

    // ---------------------------------------------------------------- collector

    [Fact]
    public void TheFirstSampleSetsTheBaselineAndTheNextCountsTheDelta()
    {
        var store = NewStore();
        var collector = new StatisticsCollector(store);

        collector.Sample(At(9), [new StatisticsPortSample(1, 100, 40, 2)], []);
        Assert.Equal(0, store.For(At(9)).Ports.GetValueOrDefault(1)?.Tx ?? 0);

        collector.Sample(At(9), [new StatisticsPortSample(1, 160, 45, 3)], ["GB7ABC"]);

        Assert.Equal(60, store.For(At(9)).Ports[1].Tx);
        Assert.Equal(5, store.For(At(9)).Ports[1].Rx);
        Assert.Equal(1, store.For(At(9)).Ports[1].Bad);
        Assert.Equal(["GB7ABC"], store.For(At(9)).Stations);
    }

    [Fact]
    public void TheCollectorWritesAtMostOnceAMinute()
    {
        var store = NewStore();
        var collector = new StatisticsCollector(store);

        collector.Sample(At(9), [new StatisticsPortSample(1, 0, 0, 0)], []);
        Assert.True(File.Exists(StorePath));

        var written = File.GetLastWriteTimeUtc(StorePath);
        collector.Sample(At(9).AddSeconds(5), [new StatisticsPortSample(1, 1, 0, 0)], []);
        Assert.Equal(written, File.GetLastWriteTimeUtc(StorePath));

        collector.Sample(At(9).AddSeconds(90), [new StatisticsPortSample(1, 2, 0, 0)], []);
        Assert.True(File.GetLastWriteTimeUtc(StorePath) >= written);
    }

    // -------------------------------------------------------------------- config

    [Fact]
    public void TheConfigReadsWritesAndDefaultsTheRetention()
    {
        var parser = new ConfigParser();

        var config = parser.Parse("NODECALL=GB7TST-7\nSTATSRETENTION=30\n");

        Assert.Equal(30, config.StatisticsRetentionDays);
        Assert.Contains("STATSRETENTION=30", parser.Serialize(config));

        Assert.Equal(90, parser.Parse("NODECALL=GB7TST-7\n").StatisticsRetentionDays);

        var bad = parser.Parse("NODECALL=GB7TST-7\nSTATSRETENTION=soon\n");

        Assert.Equal(90, bad.StatisticsRetentionDays);
        Assert.Contains(bad.Diagnostics, d => d.Message.Contains("STATSRETENTION"));
    }
}
