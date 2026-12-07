using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;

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

    public NodeStateViewModel(NodeRuntime runtime, PortManager? ports = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _ports = ports;

        _runtime.StateChanged += (_, _) => RefreshFromAnyThread();
        if (_ports is not null)
            _ports.PortStateChanged += (_, _) => RefreshFromAnyThread();

        Refresh();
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
    private void RefreshFromAnyThread()
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) Refresh();
        else Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
    }

    // ------------------------------------------------------------- collections

    public ObservableCollection<PortRow> Ports { get; } = [];
    public ObservableCollection<NodeRow> Nodes { get; } = [];
    public ObservableCollection<RouteRow> Routes { get; } = [];
    public ObservableCollection<MheardRow> Mheard { get; } = [];
    public ObservableCollection<LinkRow> Links { get; } = [];
    public ObservableCollection<UserRow> Users { get; } = [];
    public ObservableCollection<DiagnosticRow> Warnings { get; } = [];
    public ObservableCollection<PreservedRow> Unmapped { get; } = [];

    // ------------------------------------------------------------------ identity

    [ObservableProperty] private string _nodeCall = "";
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

    [ObservableProperty] private long _totalFramesTx;
    [ObservableProperty] private long _totalFramesRx;
    [ObservableProperty] private string _uptime = "";

    /// <summary>
    /// A single-line summary for the status bar.
    /// <para>
    /// Omits the identity entirely when no callsign is configured, rather than
    /// printing an empty slot with dangling separators. On a first run the node
    /// genuinely has no callsign yet, and the line should say so plainly.
    /// </para>
    /// </summary>
    public string StatusLine
    {
        get
        {
            var parts = new List<string>();

            if (NodeCall.Length > 0)
            {
                parts.Add(NodeAlias.Length > 0 ? $"{NodeCall} ({NodeAlias})" : NodeCall);
            }
            else
            {
                parts.Add("Not configured");
            }

            parts.Add($"{PortsUp}/{PortsTotal} ports up");
            parts.Add($"{NodeCount} nodes");
            parts.Add($"{LinkCount} links");
            parts.Add($"{MheardCount} heard");
            parts.Add($"up {Uptime}");

            return string.Join("  ·  ", parts);
        }
    }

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

        Reconcile(Ports, _runtime.Ports.Select(PortRow.From), p => p.PortNum);
        Reconcile(Nodes, _runtime.RoutingTable.Nodes
            .OrderByDescending(n => n.Quality)
            .ThenBy(n => n.Callsign, StringComparer.OrdinalIgnoreCase)
            .Select(NodeRow.From), n => n.Callsign);
        Reconcile(Routes, _runtime.RoutingTable.AllRoutes
            .OrderByDescending(r => r.Quality)
            .ThenBy(r => r.DestinationCall, StringComparer.OrdinalIgnoreCase)
            .Select(RouteRow.From), r => $"{r.DestinationCall}|{r.NeighbourCall}|{r.Port}");
        Reconcile(Mheard, _runtime.Mheard.Entries.Select(MheardRow.From), m => $"{m.Call}|{m.Port}");
        Reconcile(Links, _runtime.Links.Select(LinkRow.From), l => $"{l.RemoteCall}|{l.Port}");
        Reconcile(Users, _runtime.Users.Select(UserRow.From), u => u.Call);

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

        OnPropertyChanged(nameof(StatusLine));
    }

    /// <summary>
    /// Loads the config-derived tables: parser diagnostics and the directives
    /// QSPacket does not model. These are what the WARNINGS and UNMAPPED
    /// commands show, and what tells a sysop their config has a problem.
    /// </summary>
    public void ApplyConfig(QspacketConfig config)
    {
        Warnings.Clear();
        foreach (var diagnostic in config.AllDiagnostics)
            Warnings.Add(DiagnosticRow.From(diagnostic));

        Unmapped.Clear();

        foreach (var line in config.PreservedLines.Where(l => !l.IsCommentOrBlank))
        {
            Unmapped.Add(new PreservedRow
            {
                LineNumber = line.LineNumber,
                Text = line.Text,
                Directive = line.Directive ?? "",
                Scope = "global",
            });
        }

        foreach (var port in config.Ports)
        {
            foreach (var line in port.PreservedLines.Where(l => !l.IsCommentOrBlank))
            {
                Unmapped.Add(new PreservedRow
                {
                    LineNumber = line.LineNumber,
                    Text = line.Text,
                    Directive = line.Directive ?? "",
                    Scope = $"port {port.PortNum}",
                });
            }
        }

        WarningCount = Warnings.Count;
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
    long FramesTx, long FramesRx, long FramesBad, long BytesTx, long BytesRx)
{
    public static PortRow From(PortStatus p) => new(
        p.PortNum, p.Id, p.Type, p.Protocol,
        p.IsActive ? "UP" : "DOWN",
        p.StatusMessage ?? "",
        p.Quality, p.FramesTx, p.FramesRx, p.FramesBad, p.BytesTx, p.BytesRx);

    public bool IsActive => State == "UP";
}

public sealed record NodeRow(string Callsign, string Alias, int Quality, int RouteCount)
{
    public static NodeRow From(NodeEntry n) => new(n.Callsign, n.Alias, n.Quality, n.Routes.Count);
}

public sealed record RouteRow(
    string DestinationCall, string DestinationAlias, string NeighbourCall,
    int Quality, int Port, string PortId, int Obsolescence, bool IsFixed, string LastHeard)
{
    public static RouteRow From(RouteEntry r) => new(
        r.DestinationCall, r.DestinationAlias, r.NeighbourCall,
        r.Quality, r.Port, r.PortId, r.ObsolescenceCount, r.IsFixed,
        r.LastHeard.LocalDateTime.ToString("HH:mm:ss"));
}

public sealed record MheardRow(
    string Call, int Port, string PortId, string LastHeard, int FrameCount, string Signal)
{
    public static MheardRow From(MheardEntry m) => new(
        m.Call, m.Port, m.PortId,
        m.LastHeard.LocalDateTime.ToString("HH:mm:ss"),
        m.FrameCount,
        // Unmeasured signal is shown as a dash, never as a number.
        m.SignalLevelDbm is { } dbm ? $"{dbm:F0} dBm" : "—");
}

public sealed record LinkRow(
    string RemoteCall, string LocalCall, int Port, string PortId,
    string State, int Quality, int Outstanding, string ConnectedAt)
{
    public static LinkRow From(LinkStatus l) => new(
        l.RemoteCall, l.LocalCall, l.Port, l.PortId, l.State, l.Quality,
        l.FramesOutstanding, l.ConnectedAt.LocalDateTime.ToString("HH:mm:ss"));
}

public sealed record UserRow(string Call, int Port, string Mode, string Role, string ConnectedAt)
{
    public static UserRow From(UserSession u) => new(
        u.Call, u.Port, u.Mode, u.Role.ToString(),
        u.ConnectedAt.LocalDateTime.ToString("HH:mm:ss"));
}

public sealed record DiagnosticRow(string Severity, string Message, string Where)
{
    public static DiagnosticRow From(ConfigDiagnostic d) => new(
        d.Severity.ToString(),
        d.Message,
        d.LineNumber > 0 ? $"line {d.LineNumber}" : "");
}

public sealed record PreservedRow
{
    public required int LineNumber { get; init; }
    public required string Text { get; init; }
    public required string Directive { get; init; }
    public required string Scope { get; init; }
}
