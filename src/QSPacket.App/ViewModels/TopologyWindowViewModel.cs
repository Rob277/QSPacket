using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>One choice in the port filter. A null number means every port.</summary>
public sealed record TopologyPortChoice(int? Number, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One step in the minimum-quality filter.</summary>
public sealed record TopologyQualityChoice(int MinQuality, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// The topology window: a reading of the route table with the filters the
/// sysop chose.
/// <para>
/// The provider is passed in rather than reached for, so the window can be
/// tested with a fixed reading and no node, and so the reading always happens
/// on the caller's thread.
/// </para>
/// </summary>
public sealed partial class TopologyWindowViewModel : ObservableObject
{
    private readonly Func<TopologyFilter, TopologyReport> _provider;

    public TopologyWindowViewModel(Func<TopologyFilter, TopologyReport> provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));

        Ports.Add(AllPorts);
        Qualities.Add(AnyQuality);
        Qualities.Add(new TopologyQualityChoice(128, "128 or better"));
        Qualities.Add(new TopologyQualityChoice(192, "192 or better"));

        SelectedPort = AllPorts;
        SelectedQuality = AnyQuality;

        Refresh();
    }

    public static TopologyPortChoice AllPorts { get; } = new(null, "All ports");

    public static TopologyQualityChoice AnyQuality { get; } = new(0, "Any quality");

    public ObservableCollection<TopologyPortChoice> Ports { get; } = [];

    public ObservableCollection<TopologyQualityChoice> Qualities { get; } = [];

    public ObservableCollection<TopologyNeighbourRow> Neighbours { get; } = [];

    public ObservableCollection<TopologyRouteRow> Routes { get; } = [];

    public ObservableCollection<TopologyChangeRow> Changes { get; } = [];

    [ObservableProperty] private TopologyPortChoice? _selectedPort;

    [ObservableProperty] private TopologyQualityChoice? _selectedQuality;

    [ObservableProperty] private string _search = "";

    [ObservableProperty] private string _localLine = "";

    [ObservableProperty] private string _summaryLine = "";

    [ObservableProperty] private string _summarySecondLine = "";

    [ObservableProperty] private string _routeCountLine = "";

    [ObservableProperty] private string _neighboursEmpty = "";

    [ObservableProperty] private string _routesEmpty = "";

    [ObservableProperty] private string _changesEmpty = "";

    [ObservableProperty] private string _updatedAt = "";

    [ObservableProperty] private bool _anyRoutes;

    [ObservableProperty] private bool _anyNeighbours;

    [ObservableProperty] private bool _anyChanges;

    // A filter change re-reads the table, so the count line always describes
    // what is on screen rather than what was there when the window opened.
    partial void OnSelectedPortChanged(TopologyPortChoice? value) => Refresh();

    partial void OnSelectedQualityChanged(TopologyQualityChoice? value) => Refresh();

    partial void OnSearchChanged(string value) => Refresh();

    [RelayCommand]
    private void Refresh()
    {
        var filter = new TopologyFilter(
            SelectedPort?.Number,
            SelectedQuality?.MinQuality ?? 0,
            Search ?? "");

        TopologyReport report = _provider(filter);

        LocalLine = report.LocalLine;
        SummaryLine = report.SummaryLine;
        SummarySecondLine = report.SummarySecondLine;
        RouteCountLine = report.RouteCountLine;
        NeighboursEmpty = report.NeighboursEmpty;
        RoutesEmpty = report.RoutesEmpty;
        ChangesEmpty = report.ChangesEmpty;
        UpdatedAt = DateTimeOffset.Now.ToString("HH:mm:ss");

        Replace(Neighbours, report.Neighbours);
        Replace(Routes, report.Routes);
        Replace(Changes, report.Changes);

        AnyNeighbours = Neighbours.Count > 0;
        AnyRoutes = Routes.Count > 0;
        AnyChanges = Changes.Count > 0;

        FillPorts(report.Ports);
    }

    /// <summary>
    /// The port list follows the table, but the chosen port is kept even when it
    /// has no routes left, so a filter cannot silently reset itself.
    /// </summary>
    private void FillPorts(IReadOnlyList<int> ports)
    {
        foreach (int port in ports)
        {
            if (Ports.Any(p => p.Number == port)) continue;
            Ports.Add(new TopologyPortChoice(port, $"Port {port}"));
        }
    }

    [RelayCommand]
    private void ClearFilter()
    {
        Search = "";
        SelectedPort = AllPorts;
        SelectedQuality = AnyQuality;
    }

    private static void Replace<T>(ObservableCollection<T> target, IReadOnlyList<T> source)
    {
        target.Clear();
        foreach (T item in source) target.Add(item);
    }
}
