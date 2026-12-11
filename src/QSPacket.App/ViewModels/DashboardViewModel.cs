using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The Dashboard: one reading of the whole node, filled from a
/// <see cref="DashboardSnapshot"/> plus the log.
/// <para>
/// The view model never reads the node itself. Everything arrives in one call,
/// so a test can hand it a fixed picture and a refresh cannot catch the node
/// half-changed between two counters.
/// </para>
/// </summary>
public sealed partial class DashboardViewModel : ObservableObject
{
    private readonly Action? _showWarnings;
    private DashboardSnapshot _snapshot = DashboardSnapshot.Empty;
    private IReadOnlyList<ActivityEntry> _entries = [];
    private IReadOnlyList<ActivityRow> _faults = [];

    public DashboardViewModel(Action? showWarnings = null)
    {
        _showWarnings = showWarnings;
        FilterChoices = ["All", "Warning and worse", "Errors"];
        SelectedFilter = FilterChoices[0];
        ShowWarningsCommand = new RelayCommand(() => _showWarnings?.Invoke());
    }

    public IReadOnlyList<string> FilterChoices { get; }

    /// <summary>Opens the Warnings table, where the detail behind a fault lives.</summary>
    public RelayCommand ShowWarningsCommand { get; }

    public ObservableCollection<ActivityRow> Activity { get; } = [];

    public ObservableCollection<ActivityRow> Faults { get; } = [];

    [ObservableProperty]
    private string _selectedFilter = "All";

    partial void OnSelectedFilterChanged(string value) => RebuildActivity();

    /// <summary>Ports that are not up, with the reason when the port gives one.</summary>
    public IReadOnlyList<string> DownPorts { get; private set; } = [];

    // -- the tiles. Each reads the snapshot, so the sentence and the number come
    //    from the same test-covered place.

    public string PortsText => _snapshot.PortsText;

    public string SessionsText => _snapshot.SessionsText;

    public string NodesText => _snapshot.NodesText;

    public string RoutesText => _snapshot.RoutesText;

    public string MailText => _snapshot.MailText;

    public string TrafficText => _snapshot.TrafficText;

    public string RmsText => _snapshot.RmsState;

    public string HfText => _snapshot.HfState;

    /// <summary>
    /// The count of the rows the panel shows, not a number the node keeps
    /// somewhere else: a tile that says "2 faults" over one row is worse than
    /// no tile.
    /// </summary>
    public string FaultsText => DashboardSnapshot.FaultsWord(Faults.Count);

    public string DownText => DownPorts.Count == 0
        ? ""
        : "Down: " + string.Join(", ", DownPorts);

    public bool HasDownPorts => DownPorts.Count > 0;

    public bool HasFaults => Faults.Count > 0;

    public bool HasActivity => Activity.Count > 0;

    /// <summary>The empty sentence, for the case where the one list is empty.</summary>
    public string FaultsEmptyText => "No outstanding faults.";

    public string ActivityEmptyText => "Nothing has happened yet.";

    /// <summary>
    /// One reading: the numbers, the log, the faults and the ports that are down.
    /// Replace, never append: the lists describe now, so a refresh that appended
    /// would show the same event twice and grow for as long as the node runs.
    /// </summary>
    public void Refresh(
        DashboardSnapshot snapshot,
        IReadOnlyList<ActivityEntry> entries,
        IReadOnlyList<ActivityRow>? faults = null,
        IReadOnlyList<string>? downPorts = null)
    {
        _snapshot = snapshot;
        _entries = entries;
        _faults = faults ?? [];
        DownPorts = downPorts ?? [];

        RebuildFaults();
        RebuildActivity();

        OnPropertyChanged(nameof(PortsText));
        OnPropertyChanged(nameof(SessionsText));
        OnPropertyChanged(nameof(NodesText));
        OnPropertyChanged(nameof(RoutesText));
        OnPropertyChanged(nameof(MailText));
        OnPropertyChanged(nameof(TrafficText));
        OnPropertyChanged(nameof(RmsText));
        OnPropertyChanged(nameof(HfText));
        OnPropertyChanged(nameof(DownText));
        OnPropertyChanged(nameof(HasDownPorts));
    }

    /// <summary>
    /// One list, and the empty sentence comes from it too.
    /// <para>
    /// A down port is a fault whether or not the node wrote a note about it, so
    /// it joins the same rows. The panel used to draw "nothing to fix" from the
    /// fault list and the down ports from a second line, which let the two
    /// disagree on one screen.
    /// </para>
    /// </summary>
    private void RebuildFaults()
    {
        Faults.Clear();

        foreach (var row in _faults.Take(RecentActivity.DefaultCap))
        {
            Faults.Add(row);
        }

        foreach (string port in DownPorts)
        {
            // The list names the port and, in brackets, why it is down. A fault
            // note already written about it is the same fact in another shape.
            string name = port.Split('(')[0].Trim();
            if (Faults.Any(row => row.Text.Contains(name, StringComparison.OrdinalIgnoreCase)))
                continue;

            Faults.Add(new ActivityRow("", "error", $"Port is down: {port}", ActivityEntry.Error));
        }

        OnPropertyChanged(nameof(FaultsText));
        OnPropertyChanged(nameof(HasFaults));
        OnPropertyChanged(nameof(FaultsEmptyText));
    }

    private void RebuildActivity()
    {
        Activity.Clear();
        foreach (var row in RecentActivity.Render(_entries, ChosenFilter()))
        {
            Activity.Add(row);
        }

        OnPropertyChanged(nameof(HasActivity));
    }

    private ActivityFilter ChosenFilter() => SelectedFilter switch
    {
        "Errors" => ActivityFilter.Errors,
        "Warning and worse" => ActivityFilter.WarningAndWorse,
        _ => ActivityFilter.All,
    };
}
