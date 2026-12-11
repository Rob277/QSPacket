using QSPacket.Core.Config;

namespace QSPacket.Core.Node;

/// <summary>
/// The live state of the node: what ports exist and whether they are up, which
/// routes are known, who is connected, and what has been heard.
/// <para>
/// This is deliberately free of any UI dependency. The Avalonia views bind to
/// it, and a future web host can serve the same object without either knowing
/// about the other.
/// </para>
/// <para>
/// Nothing here invents state. A port that has no hardware behind it reports
/// inactive with a reason; a route that has not been heard is aged out rather
/// than shown as if it were live.
/// </para>
/// </summary>
public sealed class NodeRuntime
{
    private readonly object _gate = new();

    public NodeIdentity Identity { get; } = new();
    public RoutingTable RoutingTable { get; } = new();
    public MheardList Mheard { get; } = new();
    public SystemStats Stats { get; } = new();

    private readonly List<PortStatus> _ports = [];
    private readonly List<LinkStatus> _links = [];
    private readonly List<UserSession> _users = [];

    /// <summary>How many failed connects are remembered for the suggestion rules.</summary>
    public const int ConnectFailureMemory = 20;

    private readonly List<DateTimeOffset> _connectFailures = [];

    /// <summary>Snapshot of port statuses, safe to enumerate while ports change.</summary>
    public IReadOnlyList<PortStatus> Ports
    {
        get { lock (_gate) return _ports.ToList(); }
    }

    public IReadOnlyList<LinkStatus> Links
    {
        get { lock (_gate) return _links.ToList(); }
    }

    public IReadOnlyList<UserSession> Users
    {
        get { lock (_gate) return _users.ToList(); }
    }

    /// <summary>
    /// The times of the last <see cref="ConnectFailureMemory"/> outbound connects
    /// that failed, newest last, in UTC.
    /// <para>
    /// Only failed attempts asked for by an operator are recorded, so a rule can
    /// say "five calls could not connect" without guessing. The list is small and
    /// trims itself: it is there to answer "is this happening now", not to be a
    /// log.
    /// </para>
    /// </summary>
    public IReadOnlyList<DateTimeOffset> RecentConnectFailures
    {
        get { lock (_gate) return _connectFailures.ToList(); }
    }

    /// <summary>Records one failed outbound connect. No state change is raised.</summary>
    public void NoteConnectFailure()
    {
        lock (_gate)
        {
            _connectFailures.Add(DateTimeOffset.UtcNow);

            if (_connectFailures.Count > ConnectFailureMemory)
                _connectFailures.RemoveRange(0, _connectFailures.Count - ConnectFailureMemory);
        }
    }

    /// <summary>Raised whenever node state changes, so views can refresh.</summary>
    public event EventHandler? StateChanged;

    private void RaiseStateChanged() => StateChanged?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Replaces the routing table's contents and tells views about it.
    /// <para>
    /// NET/ROM writes the whole table at once, from the routing engine's own
    /// snapshot. Going through the runtime rather than writing to
    /// <see cref="RoutingTable"/> directly is what makes the Nodes and Routes
    /// displays update: the table itself has no way to announce a change, so a
    /// direct write would leave the UI showing a stale, empty list.
    /// </para>
    /// </summary>
    public void PublishRoutes(IEnumerable<RouteEntry> routes)
    {
        lock (_gate) RoutingTable.ReplaceAll(routes);
        RaiseStateChanged();
    }

    // -------------------------------------------------------------------- ports

    /// <summary>
    /// Replaces the port list from configuration. Existing ports keep their
    /// counters, so a config reload does not reset statistics.
    /// </summary>
    public void ApplyPortConfig(IEnumerable<PortConfig> ports)
    {
        lock (_gate)
        {
            var previous = _ports.ToDictionary(p => p.PortNum);
            _ports.Clear();

            foreach (var config in ports.OrderBy(p => p.PortNum))
            {
                if (previous.TryGetValue(config.PortNum, out var existing))
                {
                    // Preserve counters and liveness across a reload.
                    existing.Id = config.Id;
                    existing.Type = config.Type;
                    existing.Protocol = config.Protocol;
                    existing.Quality = config.Quality ?? QualityLimits.Default;
                    _ports.Add(existing);
                }
                else
                {
                    _ports.Add(new PortStatus
                    {
                        PortNum = config.PortNum,
                        Id = config.Id,
                        Type = config.Type,
                        Protocol = config.Protocol,
                        Quality = config.Quality ?? QualityLimits.Default,
                        IsActive = false,
                        StatusMessage = "Not started",
                    });
                }
            }
        }

        RaiseStateChanged();
    }

    public PortStatus? FindPort(int portNum)
    {
        lock (_gate) return _ports.FirstOrDefault(p => p.PortNum == portNum);
    }

    /// <summary>
    /// Marks a port active or inactive, with a reason when inactive. The reason
    /// is required when going down, so the UI never shows a bare failure.
    /// </summary>
    public void SetPortState(int portNum, bool active, string? reason = null)
    {
        lock (_gate)
        {
            var port = _ports.FirstOrDefault(p => p.PortNum == portNum);
            if (port is null) return;

            port.IsActive = active;
            port.StatusMessage = active ? null : reason ?? "Inactive";

            // A working port has no failed link, and a reason set from outside
            // the open path carries no stage: both are cleared here.
            if (active) port.FailedStage = PortFailureStage.None;
        }

        RaiseStateChanged();
    }

    /// <summary>
    /// Replaces a running port's line of detail without changing whether it is
    /// up. Used by a port that has more to say than "up": a VARA channel that
    /// is listening, or busy with a named station.
    /// </summary>
    public void SetPortMessage(int portNum, string? message)
    {
        lock (_gate)
        {
            var port = _ports.FirstOrDefault(p => p.PortNum == portNum);
            if (port is null) return;

            port.StatusMessage = string.IsNullOrWhiteSpace(message) ? null : message;
        }

        RaiseStateChanged();
    }

    /// <summary>Records traffic on a port.</summary>
    public void RecordPortTraffic(int portNum, bool transmitted, int bytes, bool bad = false)
    {
        lock (_gate)
        {
            var port = _ports.FirstOrDefault(p => p.PortNum == portNum);
            if (port is null) return;

            DateTimeOffset now = DateTimeOffset.UtcNow;

            if (transmitted)
            {
                port.FramesTx++;
                port.BytesTx += bytes;
                port.LastTx = now;
                Stats.TotalFramesTx++;
                Stats.TotalBytesTx += bytes;
            }
            else
            {
                port.FramesRx++;
                port.BytesRx += bytes;
                port.LastRx = now;
                Stats.TotalFramesRx++;
                Stats.TotalBytesRx += bytes;
                if (bad) port.FramesBad++;
            }

            port.LastActivity = now;
        }
    }

    // ------------------------------------------------------------------- links

    public void AddOrUpdateLink(LinkStatus link)
    {
        lock (_gate)
        {
            var existing = _links.FirstOrDefault(l =>
                string.Equals(l.RemoteCall, link.RemoteCall, StringComparison.OrdinalIgnoreCase) &&
                l.Port == link.Port);

            if (existing is not null)
            {
                existing.State = link.State;
                existing.Quality = link.Quality;
                existing.FramesOutstanding = link.FramesOutstanding;
            }
            else
            {
                _links.Add(link);
            }

            Stats.ActiveCircuits = _links.Count;
        }

        RaiseStateChanged();
    }

    public void RemoveLink(string remoteCall, int port)
    {
        lock (_gate)
        {
            _links.RemoveAll(l =>
                string.Equals(l.RemoteCall, remoteCall, StringComparison.OrdinalIgnoreCase) &&
                l.Port == port);
            Stats.ActiveCircuits = _links.Count;
        }

        RaiseStateChanged();
    }

    // ------------------------------------------------------------------- users

    public void AddUser(UserSession user)
    {
        lock (_gate) _users.Add(user);
        RaiseStateChanged();
    }

    public void RemoveUser(int port, string call)
    {
        lock (_gate)
        {
            _users.RemoveAll(u =>
                u.Port == port &&
                string.Equals(u.Call, call, StringComparison.OrdinalIgnoreCase));
        }
        RaiseStateChanged();
    }

    /// <summary>
    /// Raises a user's privilege after a successful sysop authentication. The
    /// only path to Sysop; nothing else in the node may promote a user.
    /// </summary>
    public void GrantSysop(int port, string call)
    {
        lock (_gate)
        {
            foreach (var user in _users.Where(u =>
                          u.Port == port &&
                          string.Equals(u.Call, call, StringComparison.OrdinalIgnoreCase)))
            {
                user.Role = UserRole.Sysop;
            }
        }
        RaiseStateChanged();
    }

    // ------------------------------------------------------------------ display

    /// <summary>
    /// Fills the runtime from a parsed configuration. Called on startup and on
    /// every config reload.
    /// </summary>
    public void ApplyConfig(QspacketConfig config)
    {
        Identity.NodeCall = config.NodeCall;
        Identity.NodeAlias = config.NodeAlias;
        Identity.Locator = config.Locator;
        Identity.MapComment = config.MapComment;

        ApplyPortConfig(config.Ports);
        RaiseStateChanged();
    }

    /// <summary>
    /// A one-line summary for the status bar. Reports real numbers only.
    /// </summary>
    public string Summary()
    {
        lock (_gate)
        {
            int up = _ports.Count(p => p.IsActive);
            return $"{Identity.NodeCall} | {up}/{_ports.Count} ports up | " +
                   $"{RoutingTable.NodeCount} nodes | {_links.Count} links";
        }
    }
}
