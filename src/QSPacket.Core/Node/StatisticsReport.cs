using System.Globalization;

namespace QSPacket.Core.Node;

/// <summary>One line of the statistics table.</summary>
public sealed record StatisticsDayRow(
    string Date,
    string DayLabel,
    long FramesTx,
    long FramesRx,
    long Frames,
    int Stations,
    int ConnectsAccepted,
    int ConnectsRefused,
    int Messages,
    int ForwardsOk,
    int ForwardsFailed,
    string Uptime)
{
    /// <summary>Frames both ways, as a person reads it.</summary>
    public string FramesText => Frames.ToString("N0", CultureInfo.InvariantCulture);

    public string ConnectsText => ConnectsRefused > 0
        ? $"{ConnectsAccepted} ({ConnectsRefused} refused)"
        : ConnectsAccepted.ToString(CultureInfo.InvariantCulture);

    public string ForwardsText => ForwardsOk + ForwardsFailed == 0
        ? "—"
        : $"{ForwardsOk}/{ForwardsOk + ForwardsFailed}";
}

/// <summary>Everything the statistics window draws, worked out where it can be tested.</summary>
public sealed record StatisticsReport(
    IReadOnlyList<StatisticsDayRow> Rows,
    IReadOnlyList<double> Bars,
    string SummaryLine,
    string TotalsLine,
    string RetentionLine,
    string FileLine,
    string EmptyLine,
    bool HasDays);

public static class StatisticsReportBuilder
{
    /// <summary>Rows shown at once. A year of days is an archive, not a table.</summary>
    public const int MaxRows = 120;

    public static StatisticsReport Build(StatisticsStore store, DateTimeOffset now, double chartHeight = 120)
    {
        var days = store.Days.Take(MaxRows)
            .Select(d => new StatisticsDayRow(
                d.Date,
                Label(d.Date),
                d.FramesTx,
                d.FramesRx,
                d.Frames,
                d.StationsSeen,
                d.ConnectsAccepted,
                d.ConnectsRefused,
                d.MessagesLeft + d.MessagesSent,
                d.ForwardsOk,
                d.ForwardsFailed,
                Duration(d.UptimeSeconds)))
            .ToList();

        var totals = store.Totals();

        // Oldest first for the chart: time reads left to right.
        var ordered = store.Days.Take(MaxRows).Reverse().ToList();
        var bars = StatisticsChart.BarHeights(ordered.Select(d => d.Frames).ToList(), chartHeight);

        int kept = store.Days.Count;
        int retention = StatisticsLimits.ClampRetention(store.RetentionDays);

        string retentionLine = retention == 0
            ? $"Retention is 0 days, so only today is kept. Set STATSRETENTION to keep more."
            : $"Retention is {retention} days, so {kept} of them {(kept == 1 ? "is" : "are")} kept. " +
              $"Set STATSRETENTION={retention} in the configuration to change it.";

        string summary = kept == 0
            ? "No days recorded yet."
            : $"Kept {kept} {(kept == 1 ? "day" : "days")}, " +
              $"{totals.FramesRx + totals.FramesTx:N0} frames, " +
              $"{totals.ConnectsAccepted} connects accepted, {totals.ConnectsRefused} refused.";

        string totalsLine = totals.BusiestDay.Length == 0
            ? "Totals: nothing to add up yet."
            : $"Totals: {totals.FramesRx + totals.FramesTx:N0} frames, {totals.StationsSeen:N0} station visits, " +
              $"{totals.MessagesLeft + totals.MessagesSent:N0} messages, " +
              $"{totals.ForwardsOk} of {totals.ForwardsOk + totals.ForwardsFailed} forwards good, " +
              $"busiest {Label(totals.BusiestDay)} at {totals.BusiestDayFrames:N0} frames.";

        return new StatisticsReport(
            days,
            bars,
            summary,
            totalsLine,
            retentionLine,
            $"File: {store.Path}",
            "Nothing has been counted yet. The file fills as the node runs, one record a day.",
            kept > 0);
    }

    /// <summary>"2026-12-09" as "Wed 9 Dec".</summary>
    public static string Label(string date)
    {
        if (!DateTime.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var day))
        {
            return date;
        }

        return day.ToString("ddd d MMM", CultureInfo.InvariantCulture);
    }

    /// <summary>A day's uptime as hours and minutes; a whole day says so.</summary>
    public static string Duration(long seconds)
    {
        if (seconds <= 0) return "—";
        if (seconds >= 86340) return "24 h";

        long hours = seconds / 3600;
        long minutes = seconds % 3600 / 60;

        return hours > 0 ? $"{hours} h {minutes:00} m" : $"{minutes} m";
    }
}
