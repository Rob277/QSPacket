using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The statistics window: one row per kept day, a bar for every day, and the
/// totals.
/// <para>
/// The provider is passed in, so the window can be tested with a fixed report
/// and no node, and the file is read on the caller's thread.
/// </para>
/// </summary>
public sealed partial class StatisticsWindowViewModel : ObservableObject
{
    private readonly Func<StatisticsReport> _provider;

    public StatisticsWindowViewModel(Func<StatisticsReport> provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));
        Refresh();
    }

    public ObservableCollection<StatisticsDayRow> Days { get; } = [];

    public ObservableCollection<StatisticsBar> Bars { get; } = [];

    [ObservableProperty] private string _summaryLine = "";

    [ObservableProperty] private string _totalsLine = "";

    [ObservableProperty] private string _retentionLine = "";

    [ObservableProperty] private string _fileLine = "";

    [ObservableProperty] private string _emptyLine = "";

    [ObservableProperty] private bool _hasDays;

    [ObservableProperty] private bool _isEmpty = true;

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
            Bars.Clear();
            return;
        }

        Days.Clear();
        foreach (var row in report.Rows) Days.Add(row);

        Bars.Clear();
        var ordered = report.Rows.Reverse().ToList();
        for (int i = 0; i < report.Bars.Count && i < ordered.Count; i++)
        {
            Bars.Add(new StatisticsBar(ordered[i].DayLabel, report.Bars[i], ordered[i].FramesText));
        }

        SummaryLine = report.SummaryLine;
        TotalsLine = report.TotalsLine;
        RetentionLine = report.RetentionLine;
        FileLine = report.FileLine;
        EmptyLine = report.EmptyLine;
        HasDays = report.HasDays;
        IsEmpty = !report.HasDays;
    }
}

/// <summary>One bar: how tall, and what it means when pointed at.</summary>
public sealed record StatisticsBar(string Label, double Height, string FramesText);
