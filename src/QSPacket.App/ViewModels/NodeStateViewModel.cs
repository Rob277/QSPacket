using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Sessions;

namespace QSPacket.App.ViewModels;

/// <summary>
/// An observable projection of the node's live state, for binding.
/// <para>
/// The core deliberately has no UI dependency, so nothing in
/// <c>QSPacket.Core</c> raises change notifications. This class is the bridge:
/// it mirrors the core's collections into observable ones and re-reads them when
/// the core reports a change.
/// </para>
/// <para>
/// The mirroring is deliberate rather than binding straight to the core's
/// lists. The core hands out snapshots precisely so a table being enumerated
/// cannot be mutated underneath the UI thread mid-render, which is the usual
/// source of intermittent crashes in a live display.
/// </para>
/// </summary>
public sealed partial class NodeStateViewModel : ObservableObject
{
    private readonly NodeRuntime _runtime;
    private readonly PortManager? _ports;

    /// <summary>Applications from the current config, in ApplNum order.</summary>
    private IReadOnlyList<ApplicationConfig> _applications = [];

    /// <summary>The config the node is running, for the port details panel.</summary>
    private QspacketConfig _config = new();

    /// <summary>Ports whose details panel is open, so a refresh keeps it open.</summary>
    private readonly HashSet<int> _detailsOpen = [];

    // ------------------------------------------------------------ port actions

    /// <summary>
    /// Set by the window: close and reopen a port after the sysop says yes.
    /// Null while the node is not running, and then the action is disabled.
    /// </summary>
    public Func<int, Task>? RestartPortAsync { get; set; }

    /// <summary>Set by the window: open the traffic monitor filtered to a port.</summary>
    public Action<int>? ShowTrafficForPort { get; set; }

    /// <summary>
    /// Set by the window: everything it can say about a port. Supplied rather
    /// than read here, because the rates live in the window's own sampling.
    /// </summary>
    public Func<int, PortDiagnostics?>? DiagnosticsProvider { get; set; }

    /// <summary>
    /// The traffic line for a port, from the feed's one-second samples. Null
    /// until the window wires it, so a headless view model shows none rather
    /// than inventing a line.
    /// </summary>
    public Func<int, string>? SparklineProvider { get; set; }

    [RelayCommand]
    private void TogglePortDetails(int portNum)
    {
        if (!_detailsOpen.Add(portNum)) _detailsOpen.Remove(portNum);

        _portsSignature = "";
        Refresh();
    }

    [RelayCommand]
    private Task RestartPort(int portNum) =>
        RestartPortAsync?.Invoke(portNum) ?? Task.CompletedTask;

    [RelayCommand]
    private void ShowPortTraffic(int portNum) => ShowTrafficForPort?.Invoke(portNum);

    // ----------------------------------------------------------- table actions

    /// <summary>
    /// Set by the window: one licence lookup, run only when the sysop asks for
    /// it. Never used per row: a lookup can reach the network in the mode that
    /// permits it, and hovering a table must not.
    /// </summary>
    public Func<string, Task<QSPacket.Core.Licensing.LicenseRecord?>>? LookupLicenceAsync { get; set; }

    /// <summary>
    /// Set by the window: open a session to a call over the same path the
    /// console's C command takes. Never called from a test.
    /// </summary>
    public Func<string, Task>? ConnectToCallAsync { get; set; }

    /// <summary>Set by the window: the mail to and from a call, one line each.</summary>
    public Func<string, IReadOnlyList<string>>? MailForCall { get; set; }

    /// <summary>
    /// Set by the window: the licence hint for a row, from the local cache only.
    /// A hover must not start a lookup, so the answer can be "not looked up".
    /// </summary>
    public Func<string, string>? LicenceHintFor { get; set; }

    private string Hint(string call) => LicenceHintFor?.Invoke(call) ?? "";

    /// <summary>
    /// The licence class word for a call, from the cache only. Null until the
    /// window wires it, so a headless view model shows no class rather than
    /// starting a lookup.
    /// </summary>
    public Func<string, string>? LicenceWordFor { get; set; }

    // Rows are rebuilt on every refresh, so the hint follows a cache that fills
    // in later without any extra notification.
    private NodeRow Hinted(NodeRow r) => r with { LicenceHint = Hint(r.Callsign) };
    private RouteRow Hinted(RouteRow r) => r with { LicenceHint = Hint(r.DestinationCall) };
    private MheardRow Hinted(MheardRow r) => r with { LicenceHint = Hint(r.Call) };
    private LinkRow Hinted(LinkRow r) => r with { LicenceHint = Hint(r.RemoteCall) };
    private UserRow Hinted(UserRow r) => r with { LicenceHint = Hint(r.Call) };

    /// <summary>Set by the window: start a message to a call, without sending it.</summary>
    public Action<string>? ComposeMailFor { get; set; }

    /// <summary>Set by the window: put text on the clipboard.</summary>
    public Action<string>? CopyText { get; set; }

    /// <summary>Set by the window: ask for a path to write a table to.</summary>
    public Func<string, string, Task<string?>>? RequestSavePathAsync { get; set; }

    [RelayCommand]
    private void SortTable(string? column)
    {
        if (column is { Length: > 0 }) VisibleTable?.SortBy(column);
    }

    [RelayCommand]
    private void ClearTableSearch() => VisibleTable?.ClearSearch();

    [RelayCommand]
    private void CopySelectedRow()
    {
        if (VisibleTable is not { HasSelection: true } table)
        {
            TableNotice = "Select a row first.";
            return;
        }

        CopyText?.Invoke(table.SelectedText());
        TableNotice = $"Copied {table.SelectedCall}.";
    }

    [RelayCommand]
    private async Task ExportVisibleRowsAsync()
    {
        if (VisibleTable is not { } table) return;

        if (table.IsEmpty)
        {
            TableNotice = "There is nothing to export.";
            return;
        }

        if (RequestSavePathAsync is null) return;

        string? path = await RequestSavePathAsync(
            $"{table.Name.ToLowerInvariant()}-{DateTime.Now:yyyyMMdd-HHmm}.csv",
            $"{table.Name} as CSV");
        if (path is null) return;

        await File.WriteAllTextAsync(path, table.ToText());
        TableNotice = $"Saved {table.CountText} row(s) to {path}";
    }

    [RelayCommand]
    private async Task ConnectToSelectedAsync()
    {
        string call = VisibleTable?.SelectedCall ?? "";

        if (call.Length == 0)
        {
            TableNotice = "Select a station first.";
            return;
        }

        if (ConnectToCallAsync is null)
        {
            TableNotice = "No ports are running, so there is nothing to connect over.";
            return;
        }

        TableNotice = $"Connecting to {call}...";
        await ConnectToCallAsync(call);
    }

    [RelayCommand]
    private void ComposeToSelected()
    {
        string call = VisibleTable?.SelectedCall ?? "";

        if (call.Length == 0)
        {
            TableNotice = "Select a station first.";
            return;
        }

        if (ComposeMailFor is null)
        {
            TableNotice = "The mailbox window is not open, so no message can be started.";
            return;
        }

        ComposeMailFor(call);
    }

    [ObservableProperty] private StationPanelViewModel? _stationPanel;

    /// <summary>
    /// Opens the panel for a named call, without a lookup. The console uses
    /// this: a click on a line must not reach the network, so the licence line
    /// is the one the local cache already has.
    /// </summary>
    public void OpenStationFor(string call)
    {
        if (string.IsNullOrWhiteSpace(call)) return;

        string licence = LicenceHintFor?.Invoke(call) ?? "Not looked up";
        StationPanel = BuildStationPanel(call.Trim(), $"Licence: {licence}");
    }

    [RelayCommand]
    private async Task OpenStationAsync()
    {
        string call = VisibleTable?.SelectedCall ?? "";

        if (call.Length == 0)
        {
            TableNotice = "Select a station first.";
            return;
        }

        // The panel opens at once with what the node already knows, so the
        // table feels responsive; the licence line fills in when it arrives.
        StationPanel = BuildStationPanel(call, "Licence not looked up yet.");

        if (LookupLicenceAsync is null) return;

        QSPacket.Core.Licensing.LicenseRecord? record;
        try
        {
            record = await LookupLicenceAsync(call);
        }
        catch (Exception ex)
        {
            record = null;
            TableNotice = $"Licence lookup failed: {ex.Message}";
        }

        // A second station may have been chosen while the first was in flight.
        if (!string.Equals(StationPanel?.Call, call, StringComparison.OrdinalIgnoreCase)) return;

        string line = record is null
            ? $"No licence record for {call} in the local database."
            : $"Licence: {DescribeLicence(record)}";

        StationPanel = BuildStationPanel(call, line);
    }

    /// <summary>The licence in the words a sysop uses, with the class first.</summary>
    public static string DescribeLicence(QSPacket.Core.Licensing.LicenseRecord record)
    {
        var parts = new List<string>();

        if (record.Class != QSPacket.Core.Licensing.LicenseClass.Unknown)
            parts.Add(record.Class.ToString());

        if (!string.IsNullOrWhiteSpace(record.FirstName)) parts.Add(record.FirstName);

        if (record.IsClub) parts.Add("club");

        parts.Add(record.Status.ToString());

        return string.Join(", ", parts);
    }

    /// <summary>
    /// Gathers one station's story from what the node already holds. Nothing is
    /// fetched or measured here: an empty answer means it really is empty.
    /// </summary>
    private StationPanelViewModel BuildStationPanel(string call, string licenceLine)
    {
        // The lines and their empty sentences come from Core's StationViews, so
        // the panel says the same thing as a keyboard lookup would.
        IReadOnlyList<string> mail = MailForCall?.Invoke(call) ?? [];

        var view = QSPacket.Core.Tables.StationViews.Build(
            call, _runtime.Mheard.Entries, _runtime.RoutingTable.AllRoutes, mail);

        var panel = new StationPanelViewModel(call, licenceLine, view.Heard, view.Routes, view.Mail)
        {
            OnClose = () => StationPanel = null,
        };

        return panel;
    }

    public NodeStateViewModel(NodeRuntime runtime, PortManager? ports = null, StatusBarViewModel? statusBar = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _ports = ports;

        // The window passes its own bar, so the bar it draws is the one fed
        // here. A test gets a bar of its own without constructing a window.
        StatusBar = statusBar ?? new StatusBarViewModel();

        _runtime.StateChanged += (_, _) => RefreshFromAnyThread();
        if (_ports is not null)
            _ports.PortStateChanged += (_, _) => RefreshFromAnyThread();

        // One place for the empty state: whatever writes the port list, the
        // page is told when the list becomes empty or stops being empty. The
        // refresh path is not the only writer, so it cannot be the only teller.
        Ports.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasPorts));

            // Six ports are cards, seven are rows. The list can change without
            // the refresh path, and the page must follow either way.
            OnPropertyChanged(nameof(ManyPorts));
        };

        Refresh();

        // The tile strip starts at 0, so no change event ever fires for the first
        // table: point the toolbar at it here, or the window opens with no Find
        // box, no row buttons and no empty sentence until a tile is clicked.
        SetVisibleTable(SelectedTableIndex);
    }

    /// <summary>
    /// Refreshes the bound collections, on the UI thread.
    /// <para>
    /// Node state changes from background threads — a port faulting, a station
    /// connecting, NET/ROM learning a route on the receive loop — and the
    /// collections this view binds to may only be mutated on the UI thread.
    /// Marshalling here rather than at every raise site means no future caller
    /// has to remember.
    /// </para>
    /// </summary>
    private void RefreshFromAnyThread() => OnUiThread(Refresh);

    /// <summary>
    /// Runs an update on the UI thread, from any thread. Node state and runtime
    /// events both arrive from the receive loop, and a bound collection may only
    /// change on the UI thread.
    /// </summary>
    private static void OnUiThread(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    // ------------------------------------------------------------- collections

    // --------------------------------------------------------------- tables

    /// <summary>
    /// The five tables' views. Each holds the sysop's search and sort, so a
    /// refresh from the node does not undo either.
    /// </summary>
    public TableViewModel<NodeRow> NodeTable { get; } = new(
        "Nodes",
        "No nodes are known yet. NET/ROM learns them as neighbours are heard.",
        n => $"{n.Callsign} {n.Alias}",
        n => n.Callsign,
        n => n.Callsign,
        ["Call", "Alias", "Qual", "Routes"],
        n => [n.Callsign, n.Alias, n.Quality.ToString(), n.RouteCount.ToString()],
        new Dictionary<string, Func<NodeRow, IComparable?>>
        {
            ["Call"] = n => n.Callsign,
            ["Alias"] = n => n.Alias,
            ["Qual"] = n => n.Quality,
            ["Routes"] = n => n.RouteCount,
        });

    public TableViewModel<RouteRow> RouteTable { get; } = new(
        "Routes",
        "No routes are known yet. A route appears when a neighbour broadcasts one.",
        r => $"{r.DestinationCall} {r.DestinationAlias} {r.NeighbourCall} {r.PortId}",
        r => $"{r.DestinationCall}|{r.NeighbourCall}|{r.Port}",
        r => r.DestinationCall,
        ["Dest", "Via", "Qual", "Port", "Age"],
        r => [r.DestinationCall, r.NeighbourCall, r.Quality.ToString(),
              r.Port.ToString(), r.Obsolescence.ToString()],
        new Dictionary<string, Func<RouteRow, IComparable?>>
        {
            ["Dest"] = r => r.DestinationCall,
            ["Via"] = r => r.NeighbourCall,
            ["Qual"] = r => r.Quality,
            ["Age"] = r => r.Obsolescence,
        });

    public TableViewModel<LinkRow> LinkTable { get; } = new(
        "Links",
        "No stations are connected.",
        l => $"{l.RemoteCall} {l.LocalCall} {l.State} {l.PortId}",
        l => $"{l.RemoteCall}|{l.Port}",
        l => l.RemoteCall,
        ["Remote", "Port", "State", "Out"],
        l => [l.RemoteCall, l.Port.ToString(), l.State, l.Outstanding.ToString()],
        new Dictionary<string, Func<LinkRow, IComparable?>>
        {
            ["Remote"] = l => l.RemoteCall,
            ["State"] = l => l.State,
            ["Out"] = l => l.Outstanding,
        });

    /// <summary>
    /// Heard, sortable by recency, signal and age. Recency is the time first,
    /// because "who did I hear last?" is the question this table answers most.
    /// </summary>
    public TableViewModel<MheardRow> MheardTable { get; } = new(
        "Heard",
        "Nothing has been heard yet. Stations appear here as frames arrive.",
        m => $"{m.Call} {m.PortId}",
        m => $"{m.Call}|{m.Port}",
        m => m.Call,
        ["Call", "Port", "Heard", "Frames", "Signal"],
        m => [m.Call, m.Port.ToString(), m.LastHeard, m.FrameCount.ToString(), m.Signal],
        new Dictionary<string, Func<MheardRow, IComparable?>>
        {
            ["Call"] = m => m.Call,
            ["Heard"] = m => m.LastHeard,
            ["Frames"] = m => m.FrameCount,
            ["Signal"] = m => m.SignalLevelDbm,
        });

    public TableViewModel<UserRow> UserTable { get; } = new(
        "Users",
        "Nobody is using an application.",
        u => $"{u.Call} {u.Mode} {u.Role}",
        u => u.Call,
        u => u.Call,
        ["Call", "Port", "Mode", "Role", "Since"],
        u => [u.Call, u.Port.ToString(), u.Mode, u.Role, u.ConnectedAt],
        new Dictionary<string, Func<UserRow, IComparable?>>
        {
            ["Call"] = u => u.Call,
            ["Mode"] = u => u.Mode,
            ["Role"] = u => u.Role,
            ["Since"] = u => u.ConnectedAt,
        });

    /// <summary>
    /// The tile strip's chosen index. It lives beside the tables because the
    /// strip, the grid that shows the chosen table and the toolbar all follow
    /// the same choice, and the window should not keep two copies in step.
    /// </summary>
    [ObservableProperty] private int _selectedTableIndex;

    partial void OnSelectedTableIndexChanged(int value) => SetVisibleTable(value);

    /// <summary>Opens a table by index, from a tile, the palette or the console.</summary>
    public void ShowTable(int index)
    {
        if (index >= 0) SelectedTableIndex = index;
    }

    /// <summary>The tile's command: the index arrives from XAML, so it is parsed.</summary>
    [RelayCommand]
    private void SelectTable(string? index)
    {
        if (int.TryParse(index, out int table)) ShowTable(table);
    }

    private IRowTable? _visibleTable;

    /// <summary>The table under the toolbar. Set when a tile is chosen.</summary>
    public IRowTable? VisibleTable
    {
        get => _visibleTable;
        private set
        {
            if (!SetProperty(ref _visibleTable, value)) return;
            TableNotice = "";
            OnPropertyChanged(nameof(HasVisibleTable));
        }
    }

    public bool HasVisibleTable => VisibleTable is not null;

    /// <summary>
    /// Follows the tile strip. A table with no view is the traffic monitor, the
    /// warnings list or the dashboard, and the toolbar hides itself for those.
    /// </summary>
    public void SetVisibleTable(int index) => VisibleTable = index switch
    {
        0 => NodeTable,
        1 => RouteTable,
        2 => LinkTable,
        3 => MheardTable,
        4 => UserTable,
        _ => null,
    };

    [ObservableProperty] private string _tableNotice = "";

    public ObservableCollection<PortRow> Ports { get; } = [];
    public ObservableCollection<AppRow> Apps { get; } = [];
    public ObservableCollection<NodeRow> Nodes { get; } = [];
    public ObservableCollection<RouteRow> Routes { get; } = [];
    public ObservableCollection<MheardRow> Mheard { get; } = [];
    public ObservableCollection<LinkRow> Links { get; } = [];
    public ObservableCollection<UserRow> Users { get; } = [];
    public ObservableCollection<DiagnosticRow> Warnings { get; } = [];

    /// <summary>What the node did while it ran, newest first. Separate from the config warnings.</summary>
    public ObservableCollection<RuntimeEventRow> RuntimeEvents { get; } = [];

    /// <summary>
    /// Adds one runtime event to the feed, newest first. The list is capped so a
    /// long run cannot fill memory; the oldest entries go first.
    /// </summary>
    public void AddRuntimeEvent(RuntimeEvent entry) => OnUiThread(() => AddRuntimeEventNow(entry));

    /// <summary>
    /// Adds one event on the calling thread. The public method marshals first;
    /// this is the body it runs, so a test needs no dispatcher.
    /// </summary>
    internal void AddRuntimeEventNow(RuntimeEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        RuntimeEvents.Insert(0, RuntimeEventRow.From(entry));

        while (RuntimeEvents.Count > RuntimeFeedLimit)
            RuntimeEvents.RemoveAt(RuntimeEvents.Count - 1);

        RuntimeEventCount = RuntimeEvents.Count;
        RuntimeLastActive = Last(entry.At);
    }

    /// <summary>How many runtime events the view keeps. The core keeps the same number.</summary>
    public const int RuntimeFeedLimit = 200;

    /// <summary>Shows the config warnings in the Warnings view.</summary>
    [RelayCommand]
    private void ShowConfigWarnings() => ShowRuntimeEvents = false;

    /// <summary>Shows the runtime events in the Warnings view.</summary>
    [RelayCommand]
    private void ShowRuntime() => ShowRuntimeEvents = true;

    // ------------------------------------------------------------------ identity

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NodeCallText))]
    private string _nodeCall = "";

    /// <summary>
    /// The call sign as the page shows it. A node with no call sign is not an
    /// empty box: it says so in words, because an empty box reads as a fault.
    /// </summary>
    public string NodeCallText => NodeCall.Length == 0 ? "Not configured" : NodeCall;

    [ObservableProperty] private string _nodeAlias = "";
    [ObservableProperty] private string _locator = "";
    [ObservableProperty] private string _mapComment = "";

    // ------------------------------------------------------------------ counters

    [ObservableProperty] private int _portsUp;
    [ObservableProperty] private int _portsTotal;
    [ObservableProperty] private int _nodeCount;
    [ObservableProperty] private int _routeCount;
    [ObservableProperty] private int _linkCount;
    [ObservableProperty] private int _userCount;
    [ObservableProperty] private int _mheardCount;
    [ObservableProperty] private int _warningCount;
    [ObservableProperty] private int _runtimeEventCount;

    // ------------------------------------------------------- tab labels

    /// <summary>
    /// The Network tab labels carry their count, so the row says how much is
    /// behind each tab without a second tile strip. A zero is left out: a word
    /// with no number is quieter than "Nodes 0".
    /// </summary>
    public string NodesTabLabel => TabLabel("Nodes", NodeCount);

    public string RoutesTabLabel => TabLabel("Routes", RouteCount);

    public string LinksTabLabel => TabLabel("Links", LinkCount);

    public string HeardTabLabel => TabLabel("Heard", MheardCount);

    public string UsersTabLabel => TabLabel("Users", UserCount);

    public string WarningsTabLabel => TabLabel("Warnings", WarningCount);

    private static string TabLabel(string name, int count) => count > 0 ? $"{name} {count}" : name;

    private DateTimeOffset _tabLabelsAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Re-announces the tab labels at most once a second.
    /// <para>
    /// The node refreshes several times a second on a busy port. A label that
    /// changed on every tick would redraw the whole row and read as a counter
    /// that will not sit still.
    /// </para>
    /// </summary>
    public void PublishTabLabels(DateTimeOffset now)
    {
        if (now - _tabLabelsAt < TimeSpan.FromSeconds(1)) return;

        _tabLabelsAt = now;

        OnPropertyChanged(nameof(NodesTabLabel));
        OnPropertyChanged(nameof(RoutesTabLabel));
        OnPropertyChanged(nameof(LinksTabLabel));
        OnPropertyChanged(nameof(HeardTabLabel));
        OnPropertyChanged(nameof(UsersTabLabel));
        OnPropertyChanged(nameof(WarningsTabLabel));
    }

    /// <summary>True when the Warnings view is showing runtime events rather than config warnings.</summary>
    [ObservableProperty] private bool _showRuntimeEvents;

    [ObservableProperty] private long _totalFramesTx;
    [ObservableProperty] private long _totalFramesRx;
    [ObservableProperty] private string _uptime = "";

    // ------------------------------------------------------------------ recency

    /// <summary>
    /// When each table last gained something, for the summary tiles. A count on
    /// its own says how much is known, not whether it is current.
    /// </summary>
    [ObservableProperty] private string _nodesLastActive = "";
    [ObservableProperty] private string _routesLastActive = "";
    [ObservableProperty] private string _linksLastActive = "";
    [ObservableProperty] private string _heardLastActive = "";
    [ObservableProperty] private string _usersLastActive = "";
    [ObservableProperty] private string _warningsLastActive = "";
    [ObservableProperty] private string _runtimeLastActive = "";

    /// <summary>"N / M up" for the ports heading.</summary>


    // ------------------------------------------------------------------ strip

    /// <summary>The live sessions, oldest first.</summary>
    public ObservableCollection<SessionLine> Strips { get; } = [];

    [ObservableProperty] private string _sessionsText = SessionStrip.NoStations;

    /// <summary>
    /// The status bar, which this view model feeds because it already holds
    /// every count the bar needs. The bar owns its own words.
    /// </summary>
    public StatusBarViewModel StatusBar { get; }

    /// <summary>
    /// Rebuilds the strip and its durations. Called on the window's one second
    /// tick, because a duration that only changed when a frame arrived would be
    /// wrong most of the time.
    /// </summary>
    public void TickSessions(DateTimeOffset now)
    {
        var lines = SessionStrip.Build(_runtime.Users, PortIdFor, now)
            .Select(line => line with { Licence = LicenceWordFor?.Invoke(line.Call) ?? "" })
            .ToList();

        string text = SessionStrip.Summary(lines.Count);

        if (Strips.Count == lines.Count && Strips.SequenceEqual(lines))
        {
            if (SessionsText != text) SessionsText = text;
            return;
        }

        Strips.Clear();
        foreach (var line in lines) Strips.Add(line);

        SessionsText = text;
    }

    private string PortIdFor(int portNum) =>
        _config.Ports.FirstOrDefault(p => p.PortNum == portNum)?.Id ?? $"port {portNum}";

    /// <summary>True when the parsed configuration has warnings to show.</summary>
    public bool HasWarnings => WarningCount > 0;

    /// <summary>
    /// True when every table is empty. One quiet node is not six faults, so the
    /// summary shows a single sentence instead of a note on every tile.
    /// </summary>
    public bool IsNodeIdle =>
        NodeCount == 0 && RouteCount == 0 && LinkCount == 0 &&
        MheardCount == 0 && UserCount == 0 && Warnings.Count == 0;

    /// <summary>The sentence a quiet node shows in place of six empty notes.</summary>
    public string NodeIdleText => "Node idle: waiting for the first station heard.";

    /// <summary>
    /// Palette key for the warning count. Amber means there is something to
    /// read; a count of zero is an ordinary number, not an alarm.
    /// </summary>
    public string WarningCountBrush => HasWarnings ? "WarnBrush" : "TextBrush";

    partial void OnWarningCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(WarningCountBrush));
    }

    /// <summary>True when the config lists at least one application.</summary>
    public bool HasApps => Apps.Count > 0;

    /// <summary>
    /// Status word for an application alias, or null when nothing is known.
    /// Supplied by the host: only it knows whether a service behind the alias
    /// actually came up.
    /// </summary>
    public Func<string, string?>? AppStatusProvider { get; set; }

    // ------------------------------------------------------------------ refresh

    /// <summary>
    /// Re-reads the core's snapshots into the observable collections.
    /// <para>
    /// Rows are reconciled in place rather than cleared and refilled, so
    /// selection and scroll position survive a refresh. A live table that resets
    /// its scroll every time a frame arrives is unusable.
    /// </para>
    /// </summary>
    public void Refresh()
    {
        NodeCall = _runtime.Identity.NodeCall;
        NodeAlias = _runtime.Identity.NodeAlias;
        Locator = _runtime.Identity.Locator;
        MapComment = _runtime.Identity.MapComment;

        ApplyPortRows(BuildPortRows());
        PublishTabLabels(DateTimeOffset.Now);
        ApplyApps();
        Reconcile(Nodes, _runtime.RoutingTable.Nodes
            .OrderByDescending(n => n.Quality)
            .ThenBy(n => n.Callsign, StringComparer.OrdinalIgnoreCase)
            .Select(NodeRow.From).Select(Hinted), n => n.Callsign);
        Reconcile(Routes, _runtime.RoutingTable.AllRoutes
            .OrderByDescending(r => r.Quality)
            .ThenBy(r => r.DestinationCall, StringComparer.OrdinalIgnoreCase)
            .Select(RouteRow.From).Select(Hinted), r => $"{r.DestinationCall}|{r.NeighbourCall}|{r.Port}");
        Reconcile(Mheard, _runtime.Mheard.Entries.Select(MheardRow.From).Select(Hinted), m => $"{m.Call}|{m.Port}");
        Reconcile(Links, _runtime.Links.Select(LinkRow.From).Select(Hinted), l => $"{l.RemoteCall}|{l.Port}");
        Reconcile(Users, _runtime.Users.Select(UserRow.From).Select(Hinted), u => u.Call);

        // The visible rows follow the reconciled ones, keeping the sysop's
        // search and sort across the refresh.
        NodeTable.SetSource(Nodes);
        RouteTable.SetSource(Routes);
        LinkTable.SetSource(Links);
        MheardTable.SetSource(Mheard);
        UserTable.SetSource(Users);

        PortsUp = _runtime.Ports.Count(p => p.IsActive);
        PortsTotal = _runtime.Ports.Count;
        NodeCount = _runtime.RoutingTable.NodeCount;
        RouteCount = _runtime.RoutingTable.RouteCount;
        LinkCount = _runtime.Links.Count;
        UserCount = _runtime.Users.Count;
        MheardCount = _runtime.Mheard.Count;
        TotalFramesTx = _runtime.Stats.TotalFramesTx;
        TotalFramesRx = _runtime.Stats.TotalFramesRx;
        Uptime = FormatUptime(_runtime.Stats.Uptime);

        // Fed here, from the same read, so the bar and the tables cannot
        // disagree about how many ports are up.
        StatusBar.Apply(
            NodeCall,
            NodeAlias,
            PortsUp,
            PortsTotal,
            NodeCount,
            LinkCount,
            MheardCount,
            Uptime,
            _runtime.Users.Count);

        NodesLastActive = Last(Newest(_runtime.RoutingTable.Nodes
            .SelectMany(n => n.Routes)
            .Select(r => r.LastHeard)));
        RoutesLastActive = Last(Newest(_runtime.RoutingTable.AllRoutes.Select(r => r.LastHeard)));
        LinksLastActive = Last(Newest(_runtime.Links.Select(l => l.ConnectedAt)));
        HeardLastActive = Last(Newest(_runtime.Mheard.Entries.Select(m => m.LastHeard)));
        UsersLastActive = Last(Newest(_runtime.Users.Select(u => u.ConnectedAt)));

        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(IsNodeIdle));
    }

    // ---------------------------------------------------------------- port rows

    private Avalonia.Threading.DispatcherTimer? _activityTimer;
    private string _portsSignature = "";

    /// <summary>
    /// Builds the port rows, including who is connected on each port and
    /// whether a frame is passing right now.
    /// </summary>
    private IReadOnlyList<PortRow> BuildPortRows()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;

        // Who is connected, grouped by port, so the dashboard can show the
        // stations under the port they arrived on rather than only in the
        // Links table.
        var stationsByPort = _runtime.Links
            .GroupBy(l => l.Port)
            .ToDictionary(
                g => g.Key,
                g => (IReadOnlyList<string>)g
                    .Select(StationLabel)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(c => c, StringComparer.OrdinalIgnoreCase)
                    .ToList());

        // Configuration order: the port numbers are what the sysop typed, and a
        // list that reorders itself as ports come and go is a list to re-read
        // each time.
        return _runtime.Ports
            .OrderBy(p => p.PortNum)
            .Select(p =>
            {
                var config = _config.Ports.FirstOrDefault(c => c.PortNum == p.PortNum);
                bool canRestart = RestartPortAsync is not null && config is not null;

                return PortRow.From(
                    p,
                    stationsByPort.TryGetValue(p.PortNum, out var stations) ? stations : [],
                    now)
                with
                {
                    Diagnostics = DiagnosticsProvider?.Invoke(p.PortNum),
                    Spark = SparklineProvider?.Invoke(p.PortNum) ?? "",
                    IsDetailsOpen = _detailsOpen.Contains(p.PortNum),
                    CanRestart = canRestart,
                    RestartHint = canRestart
                        ? "Close and reopen this port. A station on it is dropped for a moment."
                        : "The node is not running, or this port has no configuration to restart.",
                };
            })
            .ToList();
    }

    /// <summary>
    /// Writes the port rows, skipping the write when nothing visible changed.
    /// The activity timer runs several times a second, and an idle node must not
    /// rebuild its ports card on every tick.
    /// </summary>
    private void ApplyPortRows(IReadOnlyList<PortRow> rows)
    {
        string signature = string.Join('\u001F', rows.Select(r =>
            $"{r.PortNum}|{r.Id}|{r.State}|{r.StatusMessage}|{r.Quality}|"
            + $"{r.FramesTx}|{r.FramesRx}|{r.FramesBad}|{r.IsTransmitting}|{r.IsReceiving}|{r.StationLine}|{r.Spark}|"
            + $"{r.LastFrameLine}|{r.AudioLine}|"
            + $"{r.IsDetailsOpen}|{r.CanRestart}|{string.Join('~', r.Diagnostics?.Lines.Select(l => $"{l.Label}={l.Value}") ?? [])}"));

        if (signature == _portsSignature) return;

        _portsSignature = signature;
        Reconcile(Ports, rows, p => p.PortNum);

        OnPropertyChanged(nameof(HasPorts));
        OnPropertyChanged(nameof(ManyPorts));
    }

    /// <summary>False when the node has no radio path at all, for the empty state.</summary>
    public bool HasPorts => Ports.Count > 0;

    /// <summary>
    /// Seven ports is a column, not a wall of cards. Past six the Dashboard uses
    /// one line per port instead of a card, so eight ports still fit on a page
    /// without scrolling to find the last one.
    /// </summary>
    public bool ManyPorts => UsesCompactRows(Ports.Count);

    /// <summary>The rule, so a test can read it without six ports to open.</summary>
    public static bool UsesCompactRows(int ports) => ports > 6;

    /// <summary>
    /// Starts the short tick that lets the TX and RX lamps go dark again.
    /// <para>
    /// The core raises no event for "a frame just moved": traffic counters are
    /// bumped on the receive loop, and raising a full state change per frame
    /// would rebuild every table on the UI thread for each one. Reading two
    /// timestamps on a timer is far cheaper, and only the ports card is touched.
    /// </para>
    /// </summary>
    public void StartActivityTimer()
    {
        if (_activityTimer is not null) return;

        _activityTimer = new Avalonia.Threading.DispatcherTimer(
            TimeSpan.FromMilliseconds(250),
            Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => ApplyPortRows(BuildPortRows()));

        _activityTimer.Start();
    }

    /// <summary>Stops the activity tick. Safe to call more than once.</summary>
    public void StopActivityTimer()
    {
        _activityTimer?.Stop();
        _activityTimer = null;
    }

    /// <summary>
    /// Loads the config-derived table: the parser's diagnostics, which are what
    /// tell a sysop their config has a problem. The WARNINGS and UNMAPPED
    /// console commands read the same config directly.
    /// </summary>
    public void ApplyConfig(QspacketConfig config)
    {
        Warnings.Clear();
        foreach (var diagnostic in config.AllDiagnostics)
            Warnings.Add(DiagnosticRow.From(diagnostic));

        _config = config;
        _applications = config.Applications.OrderBy(a => a.ApplNum).ToList();
        ApplyApps();

        WarningCount = Warnings.Count;
        WarningsLastActive = Last(DateTimeOffset.Now);
        OnPropertyChanged(nameof(IsNodeIdle));
    }

    /// <summary>
    /// How a connected station appears in the port list. A link that is not
    /// fully established says so, because a call on its own would suggest a
    /// usable connection that is not there yet.
    /// </summary>
    private static string StationLabel(LinkStatus link)
    {
        if (link.RemoteCall.Length == 0) return "";

        return string.Equals(link.State, "Connected", StringComparison.OrdinalIgnoreCase)
               || link.State.Length == 0
            ? link.RemoteCall
            : $"{link.RemoteCall} ({link.State})";
    }

    /// <summary>
    /// Opens one port's details, for a notice's button. It opens rather than
    /// toggles, so a suggestion can never close the panel it points at.
    /// </summary>
    public void ShowPortDetails(int portNum)
    {
        _detailsOpen.Add(portNum);
        ApplyPortRows(BuildPortRows());
    }

    /// <summary>The newest of a set of timestamps, or null when there are none.</summary>
    private static DateTimeOffset? Newest(IEnumerable<DateTimeOffset> moments)
    {
        DateTimeOffset? newest = null;

        foreach (var moment in moments)
            if (newest is null || moment > newest) newest = moment;

        return newest;
    }

    /// <summary>
    /// How a timestamp reads on a summary tile. The clock time is shown rather
    /// than an age, because the display only refreshes when node state changes:
    /// "4m ago" would quietly become a lie, whereas "last 14:32:05" stays true.
    /// </summary>
    private static string Last(DateTimeOffset? at) =>
        at is { } moment ? $"last {moment.LocalDateTime:HH:mm:ss}" : "nothing yet";

    /// <summary>
    /// Rebuilds the application boxes: one per APPLICATION line in the config,
    /// so the panel grows and shrinks with the node's own configuration rather
    /// than with a list baked into the UI.
    /// </summary>
    private void ApplyApps()
    {
        Reconcile(
            Apps,
            // Only the applications the sysop asked to see get a button; the
            // rest still answer on air and at the prompt.
            _applications.Where(a => a.ShowsOnMainScreen).Select(a => new AppRow(
                a.ApplNum,
                a.Alias,
                // A command-only slot has no address to show.
                a.AnswersOnSsid ? a.Callsign : "",
                AppStatusProvider?.Invoke(a.Alias) ?? "",
                _runtime.Users.Count(u =>
                    string.Equals(u.Mode, a.Alias, StringComparison.OrdinalIgnoreCase)))),
            a => a.ApplNum);

        OnPropertyChanged(nameof(HasApps));
    }

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1) return $"{(int)uptime.TotalDays}d {uptime.Hours}h";
        if (uptime.TotalHours >= 1) return $"{(int)uptime.TotalHours}h {uptime.Minutes}m";
        if (uptime.TotalMinutes >= 1) return $"{(int)uptime.TotalMinutes}m {uptime.Seconds}s";
        return $"{(int)uptime.TotalSeconds}s";
    }

    /// <summary>
    /// Updates a collection in place to match a new sequence, keyed by
    /// <paramref name="keySelector"/>. Existing rows are updated, new rows are
    /// inserted, and rows that are gone are removed.
    /// </summary>
    private static void Reconcile<T, TKey>(
        ObservableCollection<T> target,
        IEnumerable<T> source,
        Func<T, TKey> keySelector)
        where TKey : notnull
    {
        var incoming = source.ToList();

        // Remove anything no longer present, walking backwards so indices hold.
        var incomingKeys = incoming.Select(keySelector).ToHashSet();

        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!incomingKeys.Contains(keySelector(target[i])))
                target.RemoveAt(i);
        }

        // Add or update, preserving order.
        for (int i = 0; i < incoming.Count; i++)
        {
            var item = incoming[i];
            var key = keySelector(item);

            int existingIndex = -1;
            for (int j = 0; j < target.Count; j++)
            {
                if (EqualityComparer<TKey>.Default.Equals(keySelector(target[j]), key))
                {
                    existingIndex = j;
                    break;
                }
            }

            if (existingIndex < 0)
            {
                target.Insert(Math.Min(i, target.Count), item);
            }
            else
            {
                // Replace the row so its displayed values are current, but keep
                // it at the position the table expects.
                target[existingIndex] = item;
            }
        }
    }
}

// ---------------------------------------------------------------- row types
//
// Plain immutable rows. Binding to these rather than to the core's mutable
// models means a refresh swaps a row rather than mutating one the UI is
// mid-way through rendering.

public sealed record PortRow(
    int PortNum, string Id, string Type, string Protocol,
    string State, string StatusMessage, int Quality,
    long FramesTx, long FramesRx, long FramesBad, long BytesTx, long BytesRx,
    IReadOnlyList<string> Stations)
{
    /// <summary>
    /// How long a lamp stays lit after the last frame in that direction. Long
    /// enough to be seen when the display only redraws a few times a second,
    /// short enough that a lamp means "now" rather than "recently".
    /// </summary>
    private static readonly TimeSpan ActivityWindow = TimeSpan.FromMilliseconds(900);

    public static PortRow From(PortStatus p, IReadOnlyList<string> stations, DateTimeOffset now) =>
        new(p.PortNum, p.Id, p.Type, p.Protocol,
            p.IsActive ? "UP" : "DOWN",
            p.StatusMessage ?? "",
            p.Quality, p.FramesTx, p.FramesRx, p.FramesBad, p.BytesTx, p.BytesRx,
            stations)
        {
            IsTransmitting = IsRecent(p.LastTx, now),
            IsReceiving = IsRecent(p.LastRx, now),
            LastFrameLine = LastFrameText(p, now),
        };

    /// <summary>
    /// How long since the last frame in either direction. A rate of zero and a
    /// dead port look the same; an age says which. Empty on a down port, where
    /// the fault line already has the answer.
    /// </summary>
    private static string LastFrameText(PortStatus p, DateTimeOffset now)
    {
        if (!p.IsActive) return "";

        DateTimeOffset? last = p.LastRx ?? p.LastTx ?? p.LastActivity;
        if (last is not { } at) return "no frame yet";

        TimeSpan age = now - at;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        // §5.2: seconds under a minute, minutes under an hour, then the time
        // itself. The minute and second readings change at most once a second,
        // because the card is redrawn on the one-second tick.
        return age.TotalSeconds < 60 ? $"last frame {(int)age.TotalSeconds} s ago"
            : age.TotalMinutes < 60 ? $"last frame {(int)age.TotalMinutes} min ago"
            : $"last frame {at.LocalDateTime:HH:mm:ss}";
    }

    public bool IsActive => State == "UP";

    /// <summary>
    /// True when the port was expected and is not there. The compact card offers
    /// Try again only in this case: a working port has nothing to retry, and a
    /// port that was never started is not a failure.
    /// </summary>
    public bool IsFault => Lamp == LampState.Fault;

    /// <summary>
    /// The port's state in one word a new sysop can read. A port that was never
    /// started is not a fault, and a port that failed says so, so absence of a
    /// start is never shown as a failure.
    /// </summary>
    public string StateWord =>
        IsActive ? "Online"
        : StatusMessage switch
        {
            "" => "Off",
            "Inactive" or "Not started" => "Not started",
            _ => "Fault",
        };

    /// <summary>
    /// What the lamp says. A port that is down because it failed keeps red;
    /// a port that was never started, or is simply inactive, is grey. The
    /// runtime writes a reason when a start fails, so the distinction is known
    /// here rather than guessed in the view.
    /// </summary>
    public LampState Lamp =>
        IsActive ? LampState.Up
        : StatusMessage is "" or "Inactive" or "Not started" ? LampState.Off
        : LampState.Fault;

    /// <summary>True while this port is sending, for the TX lamp.</summary>
    public bool IsTransmitting { get; init; }

    /// <summary>True while this port is receiving, for the RX lamp.</summary>
    public bool IsReceiving { get; init; }

    private static bool IsRecent(DateTimeOffset? at, DateTimeOffset now) =>
        at is { } moment && now - moment < ActivityWindow;

    /// <summary>True when at least one station is connected on this port.</summary>
    public bool HasStations => Stations.Count > 0;

    /// <summary>The connected stations, on one wrapping line under the port.</summary>
    public string StationLine =>
        Stations.Count == 0 ? "" : "\u21B3 " + string.Join(", ", Stations);

    /// <summary>
    /// The last minute of traffic as block marks, or empty before the first
    /// sample. A port with no traffic is a flat line, not an empty box.
    /// </summary>
    public string Spark { get; init; } = "";

    public bool HasSpark => Spark.Length > 0;

    /// <summary>
    /// Dire Wolf's own audio level, when this is a soundcard port and the
    /// program has reported one. Empty otherwise, so no port invents a level.
    /// </summary>
    public string AudioLine => Diagnostics?.AudioLevelText ?? "";

    public bool HasAudioLine => AudioLine.Length > 0;

    /// <summary>Age of the last frame, e.g. "last frame 2 min ago". Empty while down.</summary>
    public string LastFrameLine { get; init; } = "";

    public bool HasLastFrame => LastFrameLine.Length > 0;

    /// <summary>What the details panel shows, or null when the window has none.</summary>
    public PortDiagnostics? Diagnostics { get; init; }

    /// <summary>
    /// The chain a down port's traffic follows, in one line, with the failed
    /// link named when the open attempt knew which one it was. Empty for a port
    /// that is up: a working port needs no fault to read.
    /// </summary>
    public string FaultChainLine => IsActive ? "" : Diagnostics?.Chain?.LinkLine ?? "";

    public bool HasFaultChain => FaultChainLine.Length > 0;

    /// <summary>The failed link's reason, or the plain reason when none was named.</summary>
    public string FaultChainReason =>
        IsActive ? ""
        : Diagnostics?.Chain?.FailedLink?.Detail
          ?? (StatusMessage.Length > 0 ? StatusMessage : "");

    public bool HasFaultChainReason => FaultChainReason.Length > 0;

    /// <summary>
    /// What to check first, in one line, when a link failed. Empty for a port
    /// that is up, and empty when no link was recorded as failed.
    /// </summary>
    public string FaultAdvice => IsActive ? "" : Diagnostics?.Chain?.FailedAdvice ?? "";

    public bool HasFaultAdvice => FaultAdvice.Length > 0;

    public bool HasDiagnostics => Diagnostics is not null;

    public string SummaryText => Diagnostics?.Summary ?? StatusMessage;

    /// <summary>Open because the sysop opened it; kept across refreshes.</summary>
    public bool IsDetailsOpen { get; init; }

    /// <summary>False when there is nothing to restart, with the reason on hover.</summary>
    public bool CanRestart { get; init; }

    public string RestartHint { get; init; } = "";
}

public sealed record NodeRow(string Callsign, string Alias, int Quality, int RouteCount)
{
    public static NodeRow From(NodeEntry n) => new(n.Callsign, n.Alias, n.Quality, n.Routes.Count);

    /// <summary>The licence line for the row hint, from the local cache only.</summary>
    public string LicenceHint { get; init; } = "";
}

public sealed record RouteRow(
    string DestinationCall, string DestinationAlias, string NeighbourCall,
    int Quality, int Port, string PortId, int Obsolescence, bool IsFixed, string LastHeard)
{
    public static RouteRow From(RouteEntry r) => new(
        r.DestinationCall, r.DestinationAlias, r.NeighbourCall,
        r.Quality, r.Port, r.PortId, r.ObsolescenceCount, r.IsFixed,
        r.LastHeard.LocalDateTime.ToString("HH:mm:ss"));

    /// <summary>The licence line for the row hint, from the local cache only.</summary>
    public string LicenceHint { get; init; } = "";
}

public sealed record AppRow(int ApplNum, string Alias, string Callsign, string Status, int Users)
{
    public bool HasUsers => Users > 0;

    /// <summary>
    /// Whether the application is actually being served, for the indicator lamp.
    /// A lamp rather than a word, because the word was long enough to be clipped
    /// and said less than a colour does at a glance.
    /// </summary>
    public bool IsLive => Status is "running" or "node command" ||
                          Status.StartsWith("answers ", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What the lamp says. An application that was never configured is off and
    /// grey; one that was asked for and did not come up is a fault and red.
    /// </summary>
    public LampState Lamp =>
        IsLive ? LampState.Up
        : Status.StartsWith("failed", StringComparison.OrdinalIgnoreCase)
          || Status.StartsWith("offline", StringComparison.OrdinalIgnoreCase)
            ? LampState.Fault
        : LampState.Off;

    public string UsersText => Users == 1 ? "1 user" : $"{Users} users";

    /// <summary>
    /// The one line under the callsign. An application that is off says so
    /// once, rather than printing "0 users" as if a running service were
    /// standing idle. A red lamp says the application was expected and did not
    /// come up, so that line carries the reason ("offline") instead of "off".
    /// </summary>
    public string DetailText =>
        IsLive ? UsersText
        : Lamp == LampState.Fault && Status.Length > 0 ? Status
        : "off";
}

/// <summary>One runtime event as the Warnings view shows it.</summary>
public sealed record RuntimeEventRow(string Time, string Severity, string Category, string Message)
{
    public static RuntimeEventRow From(RuntimeEvent e) =>
        new(e.Time, e.SeverityText, e.Category, e.Message);
}

public sealed record MheardRow(
    string Call, int Port, string PortId, string LastHeard, int FrameCount, string Signal)
{
    public static MheardRow From(MheardEntry m) => new(
        m.Call, m.Port, m.PortId,
        m.LastHeard.LocalDateTime.ToString("HH:mm:ss"),
        m.FrameCount,
        // Unmeasured signal is shown as a dash, never as a number.
        m.SignalLevelDbm is { } dbm ? $"{dbm:F0} dBm" : "—")
    {
        SignalLevelDbm = m.SignalLevelDbm,
    };

    /// <summary>The measured level, for sorting. Null when nothing measured it.</summary>
    public double? SignalLevelDbm { get; init; }

    /// <summary>The licence line for the row hint, from the local cache only.</summary>
    public string LicenceHint { get; init; } = "";
}

public sealed record LinkRow(
    string RemoteCall, string LocalCall, int Port, string PortId,
    string State, int Quality, int Outstanding, string ConnectedAt)
{
    public static LinkRow From(LinkStatus l) => new(
        l.RemoteCall, l.LocalCall, l.Port, l.PortId, l.State, l.Quality,
        l.FramesOutstanding, l.ConnectedAt.LocalDateTime.ToString("HH:mm:ss"));

    /// <summary>The licence line for the row hint, from the local cache only.</summary>
    public string LicenceHint { get; init; } = "";
}

public sealed record UserRow(string Call, int Port, string Mode, string Role, string ConnectedAt)
{
    public static UserRow From(UserSession u) => new(
        u.Call, u.Port, u.Mode, u.Role.ToString(),
        u.ConnectedAt.LocalDateTime.ToString("HH:mm:ss"));

    /// <summary>The licence line for the row hint, from the local cache only.</summary>
    public string LicenceHint { get; init; } = "";
}

public sealed record DiagnosticRow(string Severity, string Message, string Where)
{
    public static DiagnosticRow From(ConfigDiagnostic d) => new(
        d.Severity.ToString(),
        d.Message,
        d.LineNumber > 0 ? $"line {d.LineNumber}" : "");
}

