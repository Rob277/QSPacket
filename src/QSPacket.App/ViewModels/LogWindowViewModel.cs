using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Logs;

namespace QSPacket.App.ViewModels;

/// <summary>One line as the log window draws it.</summary>
public sealed record LogLineItem(string Time, string Severity, string Text, string Category)
{
    public bool IsError => Severity.Equals("ERROR", StringComparison.OrdinalIgnoreCase);

    public bool IsWarning => Severity.Equals("WARNING", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The log window: the node's own file, read as it is.
/// <para>
/// The file is read on open, on Refresh, and on a tick while Follow is on. It is
/// never changed, and a fault reading it is shown in the window rather than in
/// the console, because a sysop opened this window to look at the log.
/// </para>
/// </summary>
public sealed partial class LogWindowViewModel : ObservableObject
{
    private const int MaximumShown = LogRead.DefaultMaxLines;

    private LogSnapshot _snapshot = LogSnapshot.None("");

    public LogWindowViewModel(string configPath)
    {
        LogPath = Path.Combine(Path.GetDirectoryName(configPath) ?? ".", "qspacket.log");

        Refresh();
    }

    public string LogPath { get; }

    public ObservableCollection<LogLineItem> Lines { get; } = [];

    public ObservableCollection<string> Categories { get; } = [LogFilter.AnyCategory];

    public IReadOnlyList<string> Severities => LogFilter.Severities;

    [ObservableProperty] private string _selectedSeverity = LogFilter.AnySeverity;

    [ObservableProperty] private string _selectedCategory = LogFilter.AnyCategory;

    [ObservableProperty] private string _search = "";

    /// <summary>Reads the file again on every tick. Off by default: a log that
    /// moves while it is being read is harder to read than one that does not.</summary>
    [ObservableProperty] private bool _follow;

    [ObservableProperty] private string _status = "";

    /// <summary>
    /// True when this machine has something that can open a folder. The window
    /// works it out when it opens; the button is hidden while it is false, so
    /// a button that cannot do anything is not offered at all.
    /// </summary>
    [ObservableProperty] private bool _canOpenFolder;

    partial void OnSelectedSeverityChanged(string value) => Apply();

    partial void OnSelectedCategoryChanged(string value) => Apply();

    partial void OnSearchChanged(string value) => Apply();

    /// <summary>Reads the file and applies the filter. Safe to call from a test.</summary>
    public void Refresh()
    {
        _snapshot = LogRead.Read(LogPath, MaximumShown);

        var categories = LogCategories.From(_snapshot.Lines);

        // Keep the box usable: the chosen category must survive a refresh and
        // disappear only when no line in the file has it any more.
        var wanted = new List<string> { LogFilter.AnyCategory };
        wanted.AddRange(categories);

        if (SelectedCategory.Length > 0
            && !wanted.Contains(SelectedCategory, StringComparer.OrdinalIgnoreCase))
            wanted.Add(SelectedCategory);

        if (!Categories.SequenceEqual(wanted, StringComparer.Ordinal))
        {
            Categories.Clear();
            foreach (var item in wanted) Categories.Add(item);
        }

        Apply();
    }

    private void Apply()
    {
        Lines.Clear();

        if (_snapshot.Problem is { } problem)
        {
            Status = problem;
            return;
        }

        var filter = new LogFilter(SelectedSeverity, SelectedCategory, Search);
        var shown = filter.Apply(_snapshot.Lines);

        foreach (var line in shown)
            Lines.Add(new LogLineItem(line.Time, line.Severity, line.Text, line.Category));

        Status = Describe(shown.Count, _snapshot);
    }

    private static string Describe(int shown, LogSnapshot snapshot)
    {
        string count = shown == snapshot.Lines.Count
            ? $"{shown} of {snapshot.Total} line(s)"
            : $"showing {shown} of {snapshot.Total} line(s)";

        if (snapshot.Truncated)
            count += $"; only the last {snapshot.Lines.Count} are held, older lines are not shown";

        return count + ".";
    }

    [RelayCommand]
    private void ClearFilter()
    {
        SelectedSeverity = LogFilter.AnySeverity;
        SelectedCategory = LogFilter.AnyCategory;
        Search = "";
    }
}
