namespace QSPacket.Core.Node;

/// <summary>NET/ROM route quality is a 0-255 value; 255 is best.</summary>
public static class QualityLimits
{
    public const int Min = 0;
    public const int Max = 255;
    public const int Default = 200;

    public static int Clamp(int value) => Math.Clamp(value, Min, Max);
}

/// <summary>
/// A single route to a destination, via one neighbour on one port.
/// Mirrors the NET/ROM routing table entry a sysop sees in the ROUTES table.
/// </summary>
public sealed class RouteEntry
{
    /// <summary>The destination node's callsign.</summary>
    public string DestinationCall { get; set; } = "";

    /// <summary>The destination node's alias, when known.</summary>
    public string DestinationAlias { get; set; } = "";

    /// <summary>Route quality, 0-255.</summary>
    public int Quality { get; set; }

    /// <summary>Port this route is reachable on.</summary>
    public int Port { get; set; }

    /// <summary>Port name, for display.</summary>
    public string PortId { get; set; } = "";

    /// <summary>
    /// How many broadcast intervals have passed without hearing this route.
    /// A route is dropped once this exceeds the obsolescence limit.
    /// </summary>
    public int ObsolescenceCount { get; set; }

    /// <summary>True when the sysop configured this route by hand.</summary>
    public bool IsFixed { get; set; }

    /// <summary>True when keepalives are suppressed for this route.</summary>
    public bool NoKeepalives { get; set; }

    /// <summary>The neighbour this route goes through.</summary>
    public string NeighbourCall { get; set; } = "";

    public DateTimeOffset LastHeard { get; set; } = DateTimeOffset.UtcNow;

    public override string ToString() =>
        $"{DestinationCall} via {NeighbourCall} q={Quality} port={Port}";
}

/// <summary>A destination node and every route known to reach it.</summary>
public sealed class NodeEntry
{
    public string Callsign { get; set; } = "";
    public string Alias { get; set; } = "";

    /// <summary>The best quality among all routes to this node.</summary>
    public int Quality { get; set; }

    public List<RouteEntry> Routes { get; set; } = [];

    public override string ToString() => $"{Callsign} ({Alias}) q={Quality}";
}

/// <summary>
/// The NET/ROM routing table: destinations, the routes to each, and the
/// quality-based selection between them.
/// </summary>
public sealed class RoutingTable
{
    private readonly Dictionary<string, NodeEntry> _nodes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Read-only view of every known destination.</summary>
    public IReadOnlyCollection<NodeEntry> Nodes => _nodes.Values;

    public int NodeCount => _nodes.Count;

    public int RouteCount => _nodes.Values.Sum(n => n.Routes.Count);

    /// <summary>Every route, flattened. This is what the ROUTES table shows.</summary>
    public IEnumerable<RouteEntry> AllRoutes => _nodes.Values.SelectMany(n => n.Routes);

    public NodeEntry? FindNode(string callsign) =>
        _nodes.TryGetValue(callsign, out var node) ? node : null;

    /// <summary>
    /// Adds or updates a route. Returns true when this changed the table.
    /// </summary>
    public bool AddOrUpdateRoute(RouteEntry route)
    {
        if (route.DestinationCall.Length == 0) return false;

        if (!_nodes.TryGetValue(route.DestinationCall, out var node))
        {
            node = new NodeEntry { Callsign = route.DestinationCall };
            _nodes[route.DestinationCall] = node;
        }

        if (route.DestinationAlias.Length > 0) node.Alias = route.DestinationAlias;

        var existing = node.Routes.FirstOrDefault(r =>
            string.Equals(r.NeighbourCall, route.NeighbourCall, StringComparison.OrdinalIgnoreCase) &&
            r.Port == route.Port);

        bool changed;
        if (existing is null)
        {
            node.Routes.Add(route);
            changed = true;
        }
        else
        {
            changed = existing.Quality != route.Quality;
            existing.Quality = route.Quality;
            existing.ObsolescenceCount = 0;
            existing.LastHeard = route.LastHeard;
            existing.DestinationAlias = route.DestinationAlias;
        }

        RecomputeBestQuality(node);
        return changed;
    }

    /// <summary>
    /// The best route to a destination: highest quality, breaking ties by
    /// fewest hops (approximated by fewest routes known) then by port.
    /// </summary>
    public RouteEntry? FindBestRoute(string destinationCall)
    {
        if (!_nodes.TryGetValue(destinationCall, out var node) || node.Routes.Count == 0)
            return null;

        return node.Routes
            .OrderByDescending(r => r.Quality)
            .ThenBy(r => r.ObsolescenceCount)
            .First();
    }

    public bool RemoveRoute(string destinationCall, string neighbourCall, int port)
    {
        if (!_nodes.TryGetValue(destinationCall, out var node)) return false;

        int removed = node.Routes.RemoveAll(r =>
            string.Equals(r.NeighbourCall, neighbourCall, StringComparison.OrdinalIgnoreCase) &&
            r.Port == port);

        if (node.Routes.Count == 0)
            _nodes.Remove(destinationCall);
        else
            RecomputeBestQuality(node);

        return removed > 0;
    }

    public bool RemoveNode(string callsign) => _nodes.Remove(callsign);

    /// <summary>
    /// Ages every route by one broadcast interval and drops those that have
    /// gone stale. Fixed routes are kept regardless.
    /// </summary>
    public int AgeRoutes(int obsolescenceLimit)
    {
        int dropped = 0;

        foreach (var node in _nodes.Values.ToList())
        {
            node.Routes.RemoveAll(r =>
            {
                if (r.IsFixed) return false;
                r.ObsolescenceCount++;
                if (r.ObsolescenceCount > obsolescenceLimit) { dropped++; return true; }
                return false;
            });

            if (node.Routes.Count == 0)
                _nodes.Remove(node.Callsign);
            else
                RecomputeBestQuality(node);
        }

        return dropped;
    }

    public void Clear() => _nodes.Clear();

    /// <summary>Replaces the table contents, e.g. after a config reload.</summary>
    public void ReplaceAll(IEnumerable<RouteEntry> routes)
    {
        Clear();
        foreach (var route in routes) AddOrUpdateRoute(route);
    }

    private static void RecomputeBestQuality(NodeEntry node) =>
        node.Quality = node.Routes.Count == 0 ? 0 : node.Routes.Max(r => r.Quality);
}

/// <summary>
/// Which link in a port's chain failed, when that is known.
/// <para>
/// Set where the failure happened rather than worked out from the message
/// afterwards, because a guessed fault is worse than an unnamed one.
/// </para>
/// </summary>
public enum PortFailureStage
{
    /// <summary>Not known: the port is down for a reason outside its chain.</summary>
    None,

    /// <summary>The link to the modem program, the TNC or the peer.</summary>
    Transport,

    /// <summary>The COM port or the soundcard the link sits on.</summary>
    Device,
}

/// <summary>
/// Live status of one port. This is what the PORTS table displays, and what the
/// node reports over RF when a user asks.
/// </summary>
public sealed class PortStatus
{
    public int PortNum { get; set; }
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Protocol { get; set; } = "";

    /// <summary>
    /// True when the port is open and able to carry traffic. Never set true
    /// speculatively: a port with no hardware reports false.
    /// </summary>
    public bool IsActive { get; set; }

    /// <summary>Quality advertised for this port in NODES broadcasts.</summary>
    public int Quality { get; set; }

    public long FramesTx { get; set; }
    public long FramesRx { get; set; }
    public long BytesTx { get; set; }
    public long BytesRx { get; set; }

    /// <summary>Frames that failed to decode, a useful RF health indicator.</summary>
    public long FramesBad { get; set; }

    /// <summary>
    /// Why the port is not active. Populated whenever <see cref="IsActive"/> is
    /// false so the UI can explain the problem rather than just showing "down".
    /// </summary>
    public string? StatusMessage { get; set; }

    /// <summary>
    /// Which link failed, when the open attempt knew. Cleared when the port
    /// comes up, so an old fault cannot be shown on a working port.
    /// </summary>
    public PortFailureStage FailedStage { get; set; } = PortFailureStage.None;

    public DateTimeOffset? LastActivity { get; set; }

    /// <summary>
    /// When this port last transmitted a frame. Null means never, which is
    /// different from "a while ago": the UI lights a TX lamp only for a moment
    /// after a frame passes, so an idle port must not read as busy.
    /// </summary>
    public DateTimeOffset? LastTx { get; set; }

    /// <summary>When this port last received a frame. Null means never.</summary>
    public DateTimeOffset? LastRx { get; set; }

    /// <summary>NET/ROM quality contribution from this port's config.</summary>
    public int ConfiguredBand { get; set; }

    public override string ToString() =>
        $"{PortNum} {Id} {(IsActive ? "UP" : "DOWN")} tx={FramesTx} rx={FramesRx}";
}

/// <summary>An established link to another station.</summary>
public sealed class LinkStatus
{
    public string RemoteCall { get; set; } = "";
    public string LocalCall { get; set; } = "";
    public int Port { get; set; }
    public string PortId { get; set; } = "";

    /// <summary>Link state: Connected, Connecting, Disconnecting, etc.</summary>
    public string State { get; set; } = "";

    public int Quality { get; set; }

    /// <summary>Frames sent but not yet acknowledged.</summary>
    public int FramesOutstanding { get; set; }

    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Circuit number, as shown by the LINKS command.</summary>
    public int Circuit { get; set; }

    public override string ToString() =>
        $"{RemoteCall} on {Port} ({State}) outstanding={FramesOutstanding}";
}

/// <summary>A station recently heard on a port. The MHEARD table.</summary>
public sealed class MheardEntry
{
    public string Call { get; set; } = "";
    public int Port { get; set; }
    public string PortId { get; set; } = "";
    public DateTimeOffset LastHeard { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>Number of frames heard from this station.</summary>
    public int FrameCount { get; set; }

    /// <summary>
    /// Received signal level in dBm, when the modem can report it. Null means
    /// "not measured" rather than zero, so the UI can show nothing instead of
    /// inventing a number.
    /// </summary>
    public double? SignalLevelDbm { get; set; }

    /// <summary>
    /// Decoding quality, 0.0-1.0, when available. Same null semantics as
    /// <see cref="SignalLevelDbm"/>.
    /// </summary>
    public double? Quality { get; set; }

    public override string ToString() => $"{Call} on {Port} x{FrameCount}";
}

/// <summary>Bounded most-recently-heard list.</summary>
public sealed class MheardList
{
    private readonly LinkedList<MheardEntry> _entries = new();
    private readonly object _gate = new();

    /// <summary>Maximum entries retained, matching MAXNODES-style limits.</summary>
    public int Capacity { get; set; } = 400;

    public IReadOnlyList<MheardEntry> Entries
    {
        get { lock (_gate) return _entries.ToList(); }
    }

    public int Count { get { lock (_gate) return _entries.Count; } }

    /// <summary>
    /// Records hearing a station. Updates the existing entry when one is
    /// present and moves it to the front, so the list stays in recency order.
    /// </summary>
    public void Record(MheardEntry heard)
    {
        lock (_gate)
        {
            var existing = _entries.FirstOrDefault(e =>
                string.Equals(e.Call, heard.Call, StringComparison.OrdinalIgnoreCase) &&
                e.Port == heard.Port);

            if (existing is not null)
            {
                existing.LastHeard = heard.LastHeard;
                existing.FrameCount += Math.Max(1, heard.FrameCount);
                existing.SignalLevelDbm = heard.SignalLevelDbm ?? existing.SignalLevelDbm;
                existing.Quality = heard.Quality ?? existing.Quality;
                _entries.Remove(existing);
                _entries.AddFirst(existing);
                return;
            }

            if (heard.FrameCount == 0) heard.FrameCount = 1;
            _entries.AddFirst(heard);

            while (_entries.Count > Capacity)
                _entries.RemoveLast();
        }
    }

    public IEnumerable<MheardEntry> ForPort(int port)
    {
        lock (_gate) return _entries.Where(e => e.Port == port).ToList();
    }

    public IEnumerable<MheardEntry> Search(string prefix)
    {
        lock (_gate)
            return _entries
                .Where(e => e.Call.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                .ToList();
    }

    public void Clear() { lock (_gate) _entries.Clear(); }
}

/// <summary>A user currently connected to the node.</summary>
public sealed class UserSession
{
    public string Call { get; set; } = "";
    public int Port { get; set; }
    public string PortId { get; set; } = "";
    public DateTimeOffset ConnectedAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>What the user is doing: Node, BBS, Chat, Sysop.</summary>
    public string Mode { get; set; } = "Node";

    /// <summary>
    /// The user's privilege level. Only ever raised by the core after a
    /// successful sysop password check; the LLM assistant has no path to
    /// change this.
    /// </summary>
    public UserRole Role { get; set; } = UserRole.User;

    /// <summary>Circuit number for this session.</summary>
    public int Circuit { get; set; }

    public override string ToString() => $"{Call} on {Port} ({Mode}, {Role})";
}

/// <summary>Privilege level for a connected user.</summary>
public enum UserRole
{
    /// <summary>An ordinary user. No configuration or control access.</summary>
    User = 0,

    /// <summary>A sysop, authenticated with the node password.</summary>
    Sysop = 1,
}

/// <summary>Node-wide counters, as reported by the STATS command.</summary>
public sealed class SystemStats
{
    public int FreeBuffers { get; set; }
    public int TotalBuffers { get; set; }
    public int ActiveCircuits { get; set; }
    public int MaxCircuits { get; set; } = 64;
    public long TotalFramesTx { get; set; }
    public long TotalFramesRx { get; set; }
    public long TotalBytesTx { get; set; }
    public long TotalBytesRx { get; set; }

    /// <summary>When the node last started.</summary>
    public DateTimeOffset StartedAt { get; set; } = DateTimeOffset.UtcNow;

    public TimeSpan Uptime => DateTimeOffset.UtcNow - StartedAt;
}

/// <summary>The node's own identity, as it announces itself.</summary>
public sealed class NodeIdentity
{
    public string NodeCall { get; set; } = "";
    public string NodeAlias { get; set; } = "";
    public string Locator { get; set; } = "";
    public string MapComment { get; set; } = "";

    /// <summary>Transmitter power in watts, for the INFO display.</summary>
    public int TxPowerWatts { get; set; }

    /// <summary>
    /// Callsigns of the licensed operators responsible for this station.
    /// Under 47 CFR 97.105 a station must have a designated control operator.
    /// </summary>
    public List<string> ControlOperators { get; set; } = [];

    public override string ToString() =>
        NodeAlias.Length > 0 ? $"{NodeCall} ({NodeAlias})" : NodeCall;
}
