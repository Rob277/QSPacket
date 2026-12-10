using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The statistics window: one row per kept day, a chart for the chosen measure
/// and range, and the totals.
/// <para>
/// The provider is passed in, so the window can be tested with a fixed report
/// and no node, and the file is read on the caller's thread. The chart is built
/// here from the same day records the table shows, so the two cannot disagree.
/// </para>
/// </summary>
public sealed partial class StatisticsWindowViewModel : ObservableObject
{
    /// <summary>Tallest bar, in pixels. The width comes from the pane.</summary>
    public const double ChartHeight = 140;

    private readonly Func<StatisticsReport> _provider;
    private readonly List<StatisticsDayRow> _days = [];

    public StatisticsWindowViewModel(Func<StatisticsReport> provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));

        foreach (string metric in Metrics) MetricChoices.Add(metric);
        foreach (string range in Ranges) RangeChoices.Add(range);

        _selectedMetric = Metrics[0];
        _selectedRange = Ranges[1];

        Refresh();
    }

    private static readonly string[] Metrics = ["Frames", "Stations", "Connects", "Messages", "Forwards"];

    private static readonly string[] Ranges = ["7 days", "30 days", "90 days", "All"];

    public ObservableCollection<StatisticsDayRow> Days { get; } = [];

    public ObservableCollection<StatisticsBar> Bars { get; } = [];

    public ObservableCollection<string> MetricChoices { get; } = [];

    public ObservableCollection<string> RangeChoices { get; } = [];

    [ObservableProperty] private string _selectedMetric;

    [ObservableProperty] private string _selectedRange;

    [ObservableProperty] private string _chartCaption = "";

    [ObservableProperty] private string _axisTop = "";

    [ObservableProperty] private string _axisMiddle = "";

    [ObservableProperty] private string _summaryLine = "";

    [ObservableProperty] private string _totalsLine = "";

    [ObservableProperty] private string _retentionLine = "";

    [ObservableProperty] private string _fileLine = "";

    [ObservableProperty] private string _emptyLine = "";

    [ObservableProperty] private string _exportMessage = "";

    [ObservableProperty] private bool _hasDays;

    [ObservableProperty] private bool _isEmpty = true;

    /// <summary>Set by the window: asks where to write the export.</summary>
    public Func<string, string, Task<string?>>? RequestSavePathAsync { get; set; }

    partial void OnSelectedMetricChanged(string value) => BuildChart();

    partial void OnSelectedRangeChanged(string value) => BuildChart();

    /// <summary>
    /// Reads the file again. Rows are replaced, not appended: the window shows
    /// the file as it is, so a day that retention dropped disappears instead of
    /// lingering.
    /// </summary>
    [RelayCommand]
    public void Refresh()
    {
        StatisticsReport report;

        try
        {
            report = _provider();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SummaryLine = $"The statistics file could not be read: {ex.Message}";
            TotalsLine = "";
            HasDays = false;
            IsEmpty = true;
            Days.Clear();
            _days.Clear();
            Bars.Clear();
            return;
        }

        Days.Clear();
        foreach (var row in report.Rows) Days.Add(row);

        _days.Clear();
        _days.AddRange(report.Rows);

        SummaryLine = report.SummaryLine;
        TotalsLine = report.TotalsLine;
        RetentionLine = report.RetentionLine;
        FileLine = report.FileLine;
        EmptyLine = report.EmptyLine;
        HasDays = report.HasDays;
        IsEmpty = !report.HasDays;

        BuildChart();
    }

    /// <summary>The days in the chosen range, oldest first so time runs left to right.</summary>
    private List<StatisticsDayRow> RangeDays()
    {
        int take = SelectedRange switch
        {
            "7 days" => 7,
            "30 days" => 30,
            "90 days" => 90,
            _ => int.MaxValue,
        };

        return _days.Take(take).Reverse().ToList();
    }

    /// <summary>The measure one day contributes, as the chart counts it.</summary>
    private long ValueOf(StatisticsDayRow day) => SelectedMetric switch
    {
        "Stations" => day.Stations,
        "Connects" => day.ConnectsAccepted,
        "Messages" => day.Messages,
        "Forwards" => day.ForwardsOk,
        _ => day.Frames,
    };

    private void BuildChart()
    {
        Bars.Clear();

        List<StatisticsDayRow> days = RangeDays();
        if (days.Count == 0)
        {
            ChartCaption = "";
            AxisTop = AxisMiddle = "";
            return;
        }

        long max = Math.Max(1, days.Max(ValueOf));
        long middle = max / 2;

        AxisTop = max.ToString("N0", CultureInfo.InvariantCulture);
        AxisMiddle = middle.ToString("N0", CultureInfo.InvariantCulture);

        ChartCaption = $"{SelectedMetric}, {days.Count} {(days.Count == 1 ? "day" : "days")}";

        // Week marks, spread so twelve labels at most share the width.
        int every = Math.Max(1, (int)Math.Ceiling(days.Count / 84.0));

        for (int i = 0; i < days.Count; i++)
        {
            StatisticsDayRow day = days[i];
            long value = ValueOf(day);

            Bars.Add(new StatisticsBar(
                Label(day),
                value == 0 ? 0 : Math.Max(2, ChartHeight * value / max),
                $"{Label(day)}: {value.ToString("N0", CultureInfo.InvariantCulture)} {SelectedMetric.ToLowerInvariant()}",
                i % (7 * every) == 0));
        }
    }

    /// <summary>"10 Nov" from the row's date, or the row's own word if it will not parse.</summary>
    private static string Label(StatisticsDayRow day) =>
        DateTime.TryParse(day.Date, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
            ? date.ToString("dd MMM", CultureInfo.InvariantCulture)
            : day.DayLabel;

    /// <summary>
    /// Writes the rows on screen as CSV, header first. The rows are the same
    /// ones the table holds, in the same order.
    /// </summary>
    [RelayCommand]
    private async Task ExportCsvAsync()
    {
        if (Days.Count == 0)
        {
            ExportMessage = "There is nothing to export.";
            return;
        }

        if (RequestSavePathAsync is null) return;

        string? path = await RequestSavePathAsync(
            $"statistics-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            "Statistics as CSV");

        if (path is null) return;

        await File.WriteAllTextAsync(path, Csv(Days));
        ExportMessage = $"Saved {Days.Count} row(s) to {path}";
    }

    /// <summary>The table as CSV, with the same headings the grid shows.</summary>
    public static string Csv(IEnumerable<StatisticsDayRow> rows)
    {
        var text = new System.Text.StringBuilder();

        text.AppendLine("Day,Frames,Out,In,Stations,Connects,Messages,Forwards,Uptime");

        foreach (StatisticsDayRow row in rows)
        {
            text.AppendLine(string.Join(",",
                row.DayLabel,
                row.FramesText,
                row.FramesTx.ToString(CultureInfo.InvariantCulture),
                row.FramesRx.ToString(CultureInfo.InvariantCulture),
                row.Stations.ToString(CultureInfo.InvariantCulture),
                row.ConnectsText,
                row.Messages.ToString(CultureInfo.InvariantCulture),
                row.ForwardsText,
                row.Uptime));
        }

        return text.ToString();
    }
}

/// <summary>One bar: how tall, what it means, and whether it carries a date mark.</summary>
public sealed record StatisticsBar(string Label, double Height, string Text, bool ShowLabel);
