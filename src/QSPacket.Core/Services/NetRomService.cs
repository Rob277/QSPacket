using System.Collections.Concurrent;
using System.Text;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Core;
using Packet.NetRom;
using Packet.NetRom.Routing;
using Packet.NetRom.Transport;
using Packet.NetRom.Wire;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Sessions;

namespace QSPacket.Core.Services;

/// <summary>
/// NET/ROM level-3 routing: hears other nodes' NODES broadcasts, maintains the
/// routing table, and broadcasts our own.
/// <para>
/// The routing engine itself lives in <c>Packet.NetRom</c> — quality
/// arithmetic, obsolescence sweeps, route capping and the wire codec are all
/// there and tested. This class is the host that connects that engine to the
/// node: it decides which frames are NODES broadcasts, feeds them in, mirrors
/// the resulting table into the display model, and originates our own
/// broadcasts.
/// </para>
/// <para>
/// <b>Nothing here transmits on its own initiative except the scheduled
/// broadcast.</b> Ingest is pure table maintenance. The broadcast is the one
/// transmission NET/ROM requires of a node, and it is gated on the port's band
/// so that an HF port does not start emitting periodic traffic the sysop never
/// asked for.
/// </para>
/// </summary>
public sealed class NetRomService : IAsyncDisposable
{
    private readonly NodeRuntime _runtime;
    private readonly PortManager _ports;
    private readonly Func<QspacketConfig> _config;

    /// <summary>
    /// The library's routing engine. This is the authoritative table; the
    /// runtime's <see cref="RoutingTable"/> is a display mirror of it.
    /// </summary>
    private NetRomRoutingTable _table;

    private readonly object _gate = new();
    private readonly ConcurrentDictionary<string, Lazy<Task<Ax25Session>>> _interlinks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, NetRomCircuit> _circuits = new(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? _cts;
    private Task? _broadcastLoop;
    private Task? _rifLoop;
    private SessionManager? _sessions;
    private CircuitManager? _circuitManager;
    private Callsign? _localCall;

    /// <summary>
    /// INP3 probing and time-based route preference, when the sysop has turned
    /// it on. Null means the node routes on quality alone, exactly as before.
    /// </summary>
    private Inp3Engine? _inp3;

    /// <summary>How often to advertise INP3 routing information.</summary>
    private TimeSpan _rifInterval = NetRomInp3Options.Default.RifInterval;

    /// <summary>
    /// Neighbours that have shown they speak INP3, either by sending routing
    /// information or by answering a probe. Guarded by <see cref="_gate"/>.
    /// <para>
    /// A classic NET/ROM node such as TheNET must never be sent RIFs: it has
    /// no concept of them, so the traffic would buy nothing and open an
    /// interlink every round. It still hears our normal NODES broadcast.
    /// </para>
    /// </summary>
    private readonly HashSet<Callsign> _inp3Peers = [];

    /// <summary>How long a station's alias is on the wire, for the display.</summary>
    private const int AliasLength = 6;

    /// <param name="inp3Options">
    /// Overrides INP3's pacing and limits. Intended for tests and diagnostics:
    /// production callers leave it null and take the library's defaults.
    /// </param>
    public NetRomService(
        NodeRuntime runtime,
        PortManager ports,
        Func<QspacketConfig> config,
        Func<NetRomInp3Options>? inp3Options = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _config = config ?? throw new ArgumentNullException(nameof(config));

        _table = new NetRomRoutingTable(BuildOptions(config()), TimeProvider.System);

        if (Callsign.TryParse(config().NodeCall, out var localCall))
        {
            _localCall = localCall;
            _circuitManager = new CircuitManager(
                localCall,
                NetRomCircuitOptions.Default,
                TimeProvider.System,
                TimeSpan.FromSeconds(1));
            _circuitManager.SendPacket = _ =>
                Log("CircuitManager sent a packet with no per-circuit AX.25 binding.");
            _circuitManager.IncomingCircuit += OnIncomingCircuit;

            if (config().Inp3Enabled) StartInp3(localCall, inp3Options);
        }
    }

    /// <summary>True when INP3 probing is running.</summary>
    internal bool Inp3Enabled => _inp3 is not null;

    /// <summary>
    /// The smoothed round-trip time INP3 has measured to a neighbour, or null
    /// when none has been measured yet.
    /// </summary>
    internal uint? NeighbourTimeMs(string neighbour) =>
        _inp3 is not null && Callsign.TryParse(neighbour, out var call) ? _inp3.SnttMs(call) : null;

    /// <summary>
    /// The INP3 metric on the route this node would use for a destination, or
    /// null when the route was learned by quality alone.
    /// </summary>
    internal Inp3RouteMetric? Inp3MetricTo(string destination)
    {
        NetRomRoutingSnapshot snapshot;
        lock (_gate) snapshot = _table.Snapshot();

        var resolved = snapshot.ResolveDestination(destination);
        return resolved is null
            ? null
            : Inp3RouteSelector.SelectActiveRoute(resolved, preferInp3Routes: true)?.Inp3;
    }

    /// <summary>Raised when routing or interlink state is worth showing the sysop.</summary>
    public event EventHandler<NetRomLogEventArgs>? Logged;

    /// <summary>Raised when an inbound or outbound L4 circuit is ready for a user.</summary>
    public event EventHandler<NetRomCircuitOpenedEventArgs>? CircuitOpened;

    /// <summary>
    /// Gives the service access to the session layer, so it can establish AX.25
    /// interlinks to NET/ROM neighbours and receive L3 datagrams.
    /// </summary>
    public void AttachSessions(SessionManager sessions)
    {
        if (_sessions is not null) _sessions.Layer3DataReceived -= OnLayer3DataReceived;
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _sessions.Layer3DataReceived += OnLayer3DataReceived;
    }

    /// <summary>Snapshot of live NET/ROM L4 circuits.</summary>
    public IReadOnlyList<NetRomCircuit> Circuits => _circuitManager?.Circuits ?? [];

    /// <summary>NODES broadcasts heard since startup.</summary>
    public long BroadcastsHeard { get; private set; }

    /// <summary>NODES broadcasts we have transmitted since startup.</summary>
    public long BroadcastsSent { get; private set; }

    /// <summary>Frames that looked like a broadcast but did not parse.</summary>
    public long MalformedBroadcasts { get; private set; }

    /// <summary>When our last broadcast went out, if any.</summary>
    public DateTimeOffset? LastBroadcastAt { get; private set; }

    /// <summary>Destinations learned, from the engine's own view.</summary>
    public int DestinationCount
    {
        get { lock (_gate) return _table.Snapshot().DestinationCount; }
    }

    /// <summary>True once the service is running.</summary>
    public bool IsRunning => _broadcastLoop is { IsCompleted: false };

    // ------------------------------------------------------------- lifecycle

    /// <summary>
    /// Starts listening for NODES broadcasts and, when the interval elapses,
    /// originating our own.
    /// </summary>
    public void Start()
    {
        if (IsRunning) return;

        _ports.FrameReceived += OnFrameReceived;

        _cts = new CancellationTokenSource();
        _broadcastLoop = Task.Run(() => BroadcastLoopAsync(_cts.Token));

        // INP3 information goes out on its own loop: a neighbour that will not
        // connect must never hold up the NODES broadcast.
        if (_inp3 is not null) _rifLoop = Task.Run(() => RifLoopAsync(_cts.Token));
    }

    /// <summary>
    /// Stops listening and broadcasting. The routing table is kept, so a
    /// restart does not blank the display.
    /// </summary>
    public async Task StopAsync()
    {
        _ports.FrameReceived -= OnFrameReceived;

        if (_cts is not null)
        {
            await _cts.CancelAsync().ConfigureAwait(false);

            await StopLoopAsync(_broadcastLoop).ConfigureAwait(false);
            await StopLoopAsync(_rifLoop).ConfigureAwait(false);

            if (_sessions is not null) _sessions.Layer3DataReceived -= OnLayer3DataReceived;
            _circuitManager?.Dispose();
            _circuitManager = null;

            _cts.Dispose();
            _cts = null;
            _broadcastLoop = null;
            _rifLoop = null;
        }

        // The engine exists from construction, so it is released even when the
        // service was never started.
        if (_inp3 is not null)
        {
            _inp3.NeighbourDown -= OnInp3NeighbourDown;
            _inp3.Dispose();
            _inp3 = null;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    /// <summary>Waits for a loop to finish after cancellation, without surfacing it.</summary>
    private static async Task StopLoopAsync(Task? loop)
    {
        if (loop is null) return;

        try { await loop.ConfigureAwait(false); }
        catch (OperationCanceledException) { }
    }

    /// <summary>
    /// Rebuilds the engine's options from the current config, keeping the
    /// routes already learned.
    /// <para>
    /// The engine's options are fixed at construction, so a config change means
    /// a new table. The learned routes are carried across rather than dropped:
    /// a sysop raising MINQUAL should see routes fall away because they no
    /// longer qualify, not because the table was emptied.
    /// </para>
    /// </summary>
    public void ApplyOptions()
    {
        var options = BuildOptions(_config());

        lock (_gate)
        {
            var carried = _table.Snapshot();

            var replacement = new NetRomRoutingTable(options, TimeProvider.System);
            replacement.Restore(carried, obsolescenceDecay: 0);

            _table = replacement;
        }

        PublishSnapshot();
    }

    // ---------------------------------------------------------------- ingest

    /// <summary>
    /// Handles every frame the port layer delivers, looking for NODES
    /// broadcasts.
    /// <para>
    /// This is called for <i>all</i> received frames, not just those addressed
    /// to us, because a NODES broadcast is addressed to the literal callsign
    /// NODES and is meant to be read by any node that hears it. That
    /// promiscuous read is the whole point of the protocol.
    /// </para>
    /// </summary>
    private void OnFrameReceived(object? sender, PortFrameEventArgs e)
    {
        try
        {
            IngestFrame(e.PortNum, e.Frame);
        }
        catch (Exception ex)
        {
            // A malformed frame from the air must never take the node down.
            // RF is an untrusted input and will eventually deliver rubbish.
            Log($"Discarded a frame on port {e.PortNum}: {ex.Message}");
        }
    }

    /// <summary>
    /// Ingests one received frame if it is a NODES broadcast. Returns true when
    /// it was one and was handled.
    /// <para>
    /// Exposed for tests, which need to feed frames without a live port.
    /// </para>
    /// </summary>
    public bool IngestFrame(int portNum, ReadOnlyMemory<byte> frame)
    {
        if (!Ax25Frame.TryParse(frame.Span, Ax25ParseOptions.Strict, out var parsed))
            return false;

        if (!IsNodesBroadcast(parsed)) return false;

        string portId = PortIdFor(portNum);

        if (!NodesBroadcast.TryParse(parsed.Info.Span, out var broadcast))
        {
            // Older implementations do not always build a strictly conforming
            // NODES body. The lenient profile still validates the frame, it
            // just does not reject the whole broadcast over a cosmetic
            // deviation, so a classic neighbour is not silently invisible.
            if (!NodesBroadcast.TryParse(parsed.Info.Span, NetRomParseOptions.Lenient, out broadcast))
            {
                MalformedBroadcasts++;
                Log($"Malformed NODES broadcast from {parsed.Source.Callsign} on {portId}");
                return true;
            }

            Log($"Accepted a NODES broadcast from {parsed.Source.Callsign} that only the " +
                "lenient parser understood.");
        }

        IngestBroadcast(parsed.Source.Callsign, portId, broadcast, portNum);
        return true;
    }

    /// <summary>
    /// Ingests an already-parsed broadcast. Separated from the frame handling
    /// so the quality and self-guard logic can be tested directly.
    /// </summary>
    public void IngestBroadcast(Callsign originator, string portId, NodesBroadcast broadcast, int portNum)
    {
        var config = _config();

        if (!Callsign.TryParse(config.NodeCall, out var myCall))
        {
            // Without our own callsign the engine cannot apply its loop guard,
            // and a bad loop guard means advertising routes back to the node
            // that taught us them. Better to learn nothing than to do that.
            Log("Ignoring a NODES broadcast: this node has no valid NODECALL to guard loops with.");
            return;
        }

        // A broadcast claiming to come from us is never learned from.
        //
        // The engine guards against learning a route to ourselves through an
        // advertised *entry*, but the originator of a broadcast is separately
        // learned as a direct neighbour — so hearing our own transmission back
        // (through a repeater, a loopback, or a spoofed callsign) would create
        // a route to ourselves through ourselves. Every neighbour that heard us
        // advertise it would read that as a loop.
        if (originator.Equals(myCall))
        {
            Log($"Ignored a NODES broadcast on {portId} claiming to come from us ({myCall}).");
            return;
        }

        int neighbourQuality = PathQualityFor(portNum, config);

        lock (_gate)
        {
            _table.Ingest(originator, myCall, portId, broadcast, neighbourQuality, config.NetRomMinQuality);
        }

        // Hearing a node broadcast makes it a neighbour worth measuring; INP3
        // probes it from the next tick rather than waiting for a circuit.
        _inp3?.ObserveNeighbour(originator);

        BroadcastsHeard++;

        // The engine owns the table; the runtime's copy exists for the UI and
        // the NODES/ROUTES commands, so it is refreshed from the engine rather
        // than maintained in parallel.
        PublishSnapshot();
    }

    /// <summary>
    /// The path quality to assume for a neighbour heard on this port.
    /// <para>
    /// A sysop who configured a QUALITY on the port means it; otherwise the
    /// engine's own default applies, which is the canonical NET/ROM value for a
    /// directly-heard neighbour.
    /// </para>
    /// </summary>
    private int PathQualityFor(int portNum, QspacketConfig config)
    {
        var port = config.Ports.FirstOrDefault(p => p.PortNum == portNum);
        return port?.Quality ?? NetRomRoutingOptions.Default.DefaultNeighbourQuality;
    }

    /// <summary>
    /// True when a frame is a NET/ROM NODES broadcast: a UI frame, with the
    /// NET/ROM PID, addressed to the literal callsign NODES.
    /// <para>
    /// All three conditions matter. NET/ROM is carried in UI frames with PID
    /// 0xCF, and the destination being NODES is what distinguishes a routing
    /// broadcast from ordinary NET/ROM traffic addressed to a node.
    /// </para>
    /// </summary>
    private static bool IsNodesBroadcast(Ax25Frame frame) =>
        frame.IsUi
        && frame.Pid == Ax25Pid.NetRom
        && string.Equals(frame.Destination.Callsign.ToString(), NodesBroadcast.NodesDestination,
                         StringComparison.OrdinalIgnoreCase);

    // --------------------------------------------------------------- display

    /// <summary>
    /// Mirrors the engine's table into the runtime's display model.
    /// <para>
    /// The display table is replaced wholesale rather than merged, because the
    /// engine is the only writer and a merge would let a route the engine has
    /// purged linger in the UI.
    /// </para>
    /// </summary>
    public void PublishSnapshot()
    {
        NetRomRoutingSnapshot snapshot;
        lock (_gate) snapshot = _table.Snapshot();

        var routes = new List<RouteEntry>();

        foreach (var destination in snapshot.Destinations)
        {
            foreach (var route in destination.Routes)
            {
                routes.Add(new RouteEntry
                {
                    DestinationCall = destination.Destination.ToString(),
                    DestinationAlias = destination.Alias,
                    NeighbourCall = route.Neighbour.ToString(),
                    PortId = route.PortId,
                    Port = PortNumberFor(route.PortId),
                    Quality = route.Quality,
                    ObsolescenceCount = route.Obsolescence,
                    IsFixed = false,
                    NoKeepalives = false,
                });
            }
        }

        _runtime.PublishRoutes(routes);
    }

    /// <summary>
    /// Routes and their next hops, for the topology view.
    /// <para>
    /// This is a reading with nothing filtered out and nothing invented: the
    /// INP3 metric is taken from the route it was measured for, so a classic
    /// broadcast route shows "not measured" instead of borrowing its
    /// neighbour's time. The caller adds the local identity, the interval and
    /// the log, because those come from the config and the runtime log.
    /// </para>
    /// </summary>
    public (IReadOnlyList<TopologyRouteInput> Routes, IReadOnlyList<TopologyNeighbourInput> Neighbours)
        ReadTopology()
    {
        NetRomRoutingSnapshot snapshot;
        lock (_gate) snapshot = _table.Snapshot();

        var routes = new List<TopologyRouteInput>();

        foreach (var destination in snapshot.Destinations)
        {
            foreach (var route in destination.Routes)
            {
                Inp3RouteMetric? metric = route.Inp3;

                routes.Add(new TopologyRouteInput(
                    destination.Destination.ToString(),
                    destination.Alias,
                    route.Neighbour.ToString(),
                    PortNumberFor(route.PortId),
                    route.PortId,
                    route.Quality,
                    route.Obsolescence,
                    metric is { } m ? (uint)Math.Max(0, m.TargetTimeMs) : null,
                    metric?.HopCount));
            }
        }

        // A neighbour is a call the table routes through. The heard list is the
        // only place with a port and a time for it, and a neighbour that is not
        // in it is real and must read as "not heard", not as "now".
        var heard = _runtime.Mheard.Entries;

        var neighbours = routes
            .GroupBy(r => (r.Neighbour, r.PortId))
            .Select(group =>
            {
                var first = group.First();
                var entry = heard.FirstOrDefault(m =>
                    string.Equals(m.Call, first.Neighbour, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(m.PortId, first.PortId, StringComparison.OrdinalIgnoreCase));

                return new TopologyNeighbourInput(
                    first.Neighbour,
                    first.Port,
                    first.PortId,
                    group.Max(r => r.Quality),
                    NeighbourTimeMs(first.Neighbour),
                    entry?.LastHeard);
            })
            .ToList();

        return (routes, neighbours);
    }

    /// <summary>
    /// Maps a port id back to its number, for display. Returns 0 when the port
    /// is no longer configured, which the UI shows as an unattached route
    /// rather than a wrong port number.
    /// </summary>
    private int PortNumberFor(string portId) =>
        _config().Ports.FirstOrDefault(p =>
            string.Equals(p.Id, portId, StringComparison.OrdinalIgnoreCase))?.PortNum ?? 0;

    private string PortIdFor(int portNum) =>
        _config().Ports.FirstOrDefault(p => p.PortNum == portNum)?.Id ?? portNum.ToString();

    // ------------------------------------------------------------ L4 circuits

    /// <summary>Default timeout for outbound NET/ROM connects, in seconds.</summary>
    public int ConnectTimeoutSeconds { get; set; } = 30;

    /// <summary>
    /// True when a route to this destination is known. Used before a console
    /// connect decides whether NET/ROM can carry it at all.
    /// </summary>
    public bool HasRoute(string destinationAliasOrCallsign)
    {
        lock (_gate)
        {
            var snapshot = _table.Snapshot();
            return snapshot.ResolveDestination(destinationAliasOrCallsign)?.BestRoute is not null;
        }
    }

    /// <summary>
    /// Opens a NET/ROM L4 circuit to a routed destination. An AX.25 session is
    /// opened to the selected next-hop neighbour first; then the library's
    /// circuit manager originates a real Connect Request. Completes when the
    /// far end accepts, refuses, or the caller cancels.
    /// </summary>
    public async Task<NetRomCircuit> ConnectAsync(
        string destinationAliasOrCallsign,
        string originatingUser,
        CancellationToken cancellationToken = default)
    {
        if (_circuitManager is null || _localCall is null)
            throw new InvalidOperationException("NET/ROM cannot connect until NODECALL is valid.");
        if (_sessions is null)
            throw new InvalidOperationException("NET/ROM interlinks are not attached to the session manager.");

        NetRomRoutingSnapshot snapshot;
        lock (_gate) snapshot = _table.Snapshot();

        var destination = snapshot.ResolveDestination(destinationAliasOrCallsign);
        if (destination is null)
            throw new InvalidOperationException($"No NET/ROM route is known to '{destinationAliasOrCallsign}'.");

        // With INP3 running, the active route is the one with the better
        // measured time; without it, the engine's quality ordering stands.
        var route = _inp3 is null
            ? destination.BestRoute
            : Inp3RouteSelector.SelectActiveRoute(destination, preferInp3Routes: true);

        if (route is null)
            throw new InvalidOperationException($"No NET/ROM route is known to '{destinationAliasOrCallsign}'.");
        var port = _config().Ports.FirstOrDefault(p =>
            string.Equals(p.Id, route.PortId, StringComparison.OrdinalIgnoreCase));
        if (port is null)
            throw new InvalidOperationException($"Route to {destination.Destination} names missing port '{route.PortId}'.");
        if (port.Band == PortBand.Hf && !_config().NetRomOnHfEnabled)
            throw new InvalidOperationException(
                $"Route to {destination.Destination} uses HF port '{port.Id}', but NETROMONHF is off.");

        var interlink = await EnsureInterlinkAsync(route.Neighbour, port, cancellationToken).ConfigureAwait(false);

        var circuit = _circuitManager.OpenCircuit(destination.Destination);
        circuit.SendPacket = packet =>
        {
            if (!_sessions.SendLayer3(port.PortNum, interlink, packet.ToBytes(), Ax25Pid.NetRom))
                Log($"Could not send NET/ROM circuit packet to {route.Neighbour} on {port.Id}.");
        };

        var connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<NetRomCircuitCloseReason>(TaskCreationOptions.RunContinuationsAsynchronously);

        circuit.Connected += () => connected.TrySetResult();
        circuit.Closed += reason => closed.TrySetResult(reason);

        try { circuit.Connect(Callsign.Parse(originatingUser)); }
        catch { circuit.Disconnect(); throw; }

        // Apply a connect timeout so a silent peer does not hang the caller.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(ConnectTimeoutSeconds));

        var cancelled = Task.Delay(Timeout.Infinite, timeoutCts.Token);
        var completed = await Task.WhenAny(connected.Task, closed.Task, cancelled).ConfigureAwait(false);

        if (completed == connected.Task)
        {
            RegisterCircuit(circuit);
            CircuitOpened?.Invoke(this, new NetRomCircuitOpenedEventArgs
            {
                Circuit = circuit,
                PortNum = port.PortNum,
                PortId = port.Id,
                OriginatingUser = originatingUser,
                IsInbound = false,
            });
            return circuit;
        }

        if (completed == closed.Task)
            throw new IOException($"NET/ROM connect to {destination.Destination} failed: {closed.Task.Result}.");

        // The timeout or caller cancellation fired.
        circuit.Disconnect();
        timeoutCts.Token.ThrowIfCancellationRequested();
        throw new TimeoutException($"NET/ROM connect to {destination.Destination} did not complete within {ConnectTimeoutSeconds}s.");
    }

    /// <summary>Sends bytes over a connected NET/ROM L4 circuit.</summary>
    public bool SendCircuitData(NetRomCircuit circuit, ReadOnlyMemory<byte> data)
    {
        if (circuit.State != NetRomCircuitState.Connected) return false;
        circuit.Send(data);
        return true;
    }

    /// <summary>Disconnects a NET/ROM L4 circuit.</summary>
    public void CloseCircuit(NetRomCircuit circuit) => circuit.Disconnect();

    private async Task<Ax25Session> EnsureInterlinkAsync(
        Callsign neighbour, PortConfig port, CancellationToken cancellationToken)
    {
        if (_sessions is null)
            throw new InvalidOperationException("No session manager is attached.");

        string key = $"{port.PortNum}|{neighbour}";
        var lazy = _interlinks.GetOrAdd(key, _ => new Lazy<Task<Ax25Session>>(
            () => _sessions.ConnectAsync(port.PortNum, neighbour.ToString(), cancellationToken),
            LazyThreadSafetyMode.ExecutionAndPublication));

        try
        {
            var session = await lazy.Value.WaitAsync(cancellationToken).ConfigureAwait(false);

            // A live interlink is the strongest evidence that a neighbour is
            // reachable, so INP3 starts measuring it straight away.
            _inp3?.ObserveNeighbour(neighbour);
            return session;
        }
        catch
        {
            _interlinks.TryRemove(new KeyValuePair<string, Lazy<Task<Ax25Session>>>(key, lazy));
            throw;
        }
    }

    private void RegisterCircuit(NetRomCircuit circuit)
    {
        string key = $"{circuit.LocalIndex}/{circuit.LocalId}";
        _circuits[key] = circuit;
        circuit.Closed += _ => _circuits.TryRemove(key, out var _);
    }

    private void OnLayer3DataReceived(object? sender, SessionLayer3DataEventArgs e)
    {
        if (e.Pid != Ax25Pid.NetRom) return;
        if (!NetRomPacket.TryParse(e.Info.Span, out var packet))
        {
            Log($"Dropped malformed NET/ROM datagram from {e.Callsign} on port {e.PortNum}.");
            return;
        }

        // INP3 control traffic is addressed to the node rather than to a
        // circuit, so it is consumed here before the circuit manager sees it.
        if (_inp3 is not null)
        {
            var from = Callsign.Parse(e.Callsign);

            if (Inp3L3RttFrame.IsL3Rtt(packet))
            {
                // Answering or sending a probe is INP3's own discovery step.
                RememberInp3Peer(from);
                if (_inp3.OnL3Rtt(from, packet)) return;
            }

            if (_localCall is not null && Inp3Rif.TryParse(packet.Payload.Span, out var rif))
            {
                RememberInp3Peer(from);
                uint sntt = (uint)Math.Max(0, _inp3.SnttMs(from) ?? 0);

                lock (_gate)
                {
                    _table.IngestRif(from, PortIdFor(e.PortNum), _localCall.Value, sntt, rif,
                                     NetRomInp3Options.Default.HopLimit);
                }

                PublishSnapshot();
                return;
            }
        }

        if (_localCall is null || _circuitManager is null || _sessions is null) return;

        // Capture the ingress AX.25 session for synchronous IncomingCircuit.
        var ingress = new IngressContext(e.PortNum, e.Callsign, e.Session);

        if (packet.Network.Destination.Equals(_localCall))
        {
            // Locally-addressed: feed the circuit manager, which raises
            // IncomingCircuit or delivers to an existing circuit.
            var prior = _currentIngress.Value;
            _currentIngress.Value = ingress;
            try { _circuitManager.OnPacket(packet); }
            finally { _currentIngress.Value = prior; }
            return;
        }

        // Transit: forward using the routing table.
        NetRomRoutingSnapshot snapshot;
        lock (_gate) snapshot = _table.Snapshot();

        var decision = NetRomForwarding.Decide(
            packet,
            Callsign.Parse(e.Callsign),
            _localCall.Value,
            snapshot,
            NetRomNetworkHeader.DefaultTimeToLive,
            NetRomForwardMode.BestRoute,
            preferInp3Routes: _inp3 is not null);

        if (!decision.ShouldForward)
        {
            if (decision.Outcome != NetRomForwarding.ForwardOutcome.DropNoRoute)
                Log($"Dropped NET/ROM transit datagram from {e.Callsign}: {decision.Outcome}.");
            return;
        }

        var nextPort = _config().Ports.FirstOrDefault(p =>
            string.Equals(p.Id, decision.NextHopPortId, StringComparison.OrdinalIgnoreCase));
        if (nextPort is null) return;
        if (nextPort.Band == PortBand.Hf && !_config().NetRomOnHfEnabled) return;

        _ = ForwardAsync(decision, nextPort);
    }

    private async Task ForwardAsync(NetRomForwarding.ForwardDecision decision, PortConfig port)
    {
        try
        {
            var session = await EnsureInterlinkAsync(decision.NextHop, port, CancellationToken.None).ConfigureAwait(false);
            _sessions?.SendLayer3(port.PortNum, session, decision.Packet.ToBytes(), Ax25Pid.NetRom);
        }
        catch (Exception ex)
        {
            Log($"Could not forward NET/ROM datagram to {decision.NextHop}: {ex.Message}");
        }
    }

    private void OnIncomingCircuit(object? sender, IncomingCircuitEventArgs e)
    {
        if (_circuitManager is null || _currentIngress.Value is not { } ingress || _sessions is null)
        {
            if (_circuitManager is not null) _circuitManager.RefuseIncoming(e);
            return;
        }

        var port = _config().Ports.FirstOrDefault(p => p.PortNum == ingress.PortNum);
        if (port is null || (port.Band == PortBand.Hf && !_config().NetRomOnHfEnabled))
        {
            _circuitManager.RefuseIncoming(e);
            return;
        }

        // Bind the circuit's packet output to the AX.25 session it arrived on.
        e.Circuit.SendPacket = packet =>
        {
            if (!_sessions.SendLayer3(ingress.PortNum, ingress.Session, packet.ToBytes(), Ax25Pid.NetRom))
                Log($"Could not send NET/ROM circuit reply to {ingress.RemoteCall} on {port.Id}.");
        };

        CircuitManager.AcceptIncoming(e);
        RegisterCircuit(e.Circuit);

        CircuitOpened?.Invoke(this, new NetRomCircuitOpenedEventArgs
        {
            Circuit = e.Circuit,
            PortNum = ingress.PortNum,
            PortId = port.Id,
            OriginatingUser = e.OriginatingUser.ToString(),
            IsInbound = true,
        });
    }

    private readonly AsyncLocal<IngressContext?> _currentIngress = new();
    private sealed record IngressContext(int PortNum, string RemoteCall, Ax25Session Session);

    // ------------------------------------------------------------- broadcast

    /// <summary>
    /// Sends our own NODES broadcasts on the configured interval, then sweeps
    /// the table.
    /// <para>
    /// The sweep runs immediately after the broadcast because that is the
    /// interval NET/ROM defines obsolescence against: a route is expected to be
    /// refreshed by the neighbour that advertised it, so if a broadcast cycle
    /// passes without hearing it, it is one step closer to expiry.
    /// </para>
    /// </summary>
    private async Task BroadcastLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            var interval = TimeSpan.FromMinutes(Math.Max(1, _config().NodesIntervalMinutes));

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }

            try
            {
                await BroadcastAsync(cancellationToken).ConfigureAwait(false);
                Sweep();
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Log($"NODES broadcast failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Transmits a NODES broadcast on every port that may carry one.
    /// <para>
    /// HF ports are skipped unless the sysop has enabled NET/ROM on HF. NODES
    /// broadcasts repeat indefinitely and are a poor fit for a band where
    /// airtime is scarce and shared, which is why the default is off.
    /// </para>
    /// </summary>
    public async Task BroadcastAsync(CancellationToken cancellationToken = default)
    {
        var config = _config();

        if (!Callsign.TryParse(config.NodeCall, out var myCall)) return;

        var entries = BuildAdvertisementEntries(config);

        IReadOnlyList<byte[]> frames = config.NetRomNodesPacLen is { } maxBytes
            ? NodesBroadcastBuilder.Build(config.NodeAlias, entries, maxBytes)
            : NodesBroadcastBuilder.Build(config.NodeAlias, entries);

        foreach (var port in config.Ports)
        {
            if (!_ports.IsPortRunning(port.PortNum)) continue;

            // A VARA channel is one station to one station: there is no other
            // station to hear a NODES broadcast, and no place to send it.
            if (PortTypes.IsVara(port.Type)) continue;

            if (port.Band == PortBand.Hf && !config.NetRomOnHfEnabled)
            {
                // Said once per broadcast rather than once per port would be
                // noisier; the sysop needs to know why the port is silent.
                Log($"Not broadcasting on {port.Id}: it is an HF port and NETROMONHF is off.");
                continue;
            }

            foreach (var info in frames)
            {
                var frame = Ax25Frame.Ui(
                    new Callsign(NodesBroadcast.NodesDestination, 0),
                    myCall,
                    info,
                    Ax25Pid.NetRom,
                    isCommand: true,
                    pollFinal: false,
                    digipeaters: []);

                await _ports.SendAsync(port.PortNum, frame.ToBytes(), cancellationToken)
                            .ConfigureAwait(false);

                BroadcastsSent++;
            }

            LastBroadcastAt = DateTimeOffset.UtcNow;
        }
    }

    /// <summary>
    /// Builds the destinations to advertise: our own node first, then whatever
    /// the engine says is worth propagating.
    /// <para>
    /// Advertising ourselves is not optional. Without it, no other node ever
    /// learns we exist and the network never routes to us — the node would be
    /// able to reach out and never be reachable.
    /// </para>
    /// </summary>
    private IReadOnlyList<NodesBroadcastBuilder.Entry> BuildAdvertisementEntries(QspacketConfig config)
    {
        var entries = new List<NodesBroadcastBuilder.Entry>();

        if (Callsign.TryParse(config.NodeCall, out var myCall))
        {
            entries.Add(new NodesBroadcastBuilder.Entry(
                myCall,
                config.NodeAlias,
                myCall,
                (byte)NetRomQuality.Max));
        }

        List<NodesBroadcastBuilder.Entry> advertised;
        lock (_gate)
        {
            advertised = [.. _table.BuildAdvertisement(config.NetRomObsMin)];
        }

        foreach (var route in advertised)
        {
            // A route that forwards through us is nonsense and would be seen as
            // a loop by every neighbour that heard it, so it is filtered out
            // rather than transmitted.
            if (Callsign.TryParse(config.NodeCall, out var own) &&
                route.BestNeighbour.Equals(own))
                continue;

            entries.Add(route);
        }

        return entries;
    }

    /// <summary>
    /// Feeds a synthetic NODES broadcast through the real ingest path, so a
    /// sysop can confirm routing works without waiting for a neighbour.
    /// <para>
    /// The frame is built by the same codec a real broadcast is, and ingested by
    /// the same method, so what this exercises is the genuine path. Nothing is
    /// transmitted: this proves the receive side, not RF.
    /// </para>
    /// </summary>
    /// <returns>A one-line report of what happened.</returns>
    public string InjectTestBroadcast(
        string senderCall, string senderAlias, string destinationCall, byte quality)
    {
        var info = NodesBroadcastBuilder.Build(senderAlias,
        [
            new NodesBroadcastBuilder.Entry(
                Callsign.Parse(destinationCall), senderAlias, Callsign.Parse(senderCall), quality),
        ]);

        var frame = Ax25Frame.Ui(
            new Callsign(NodesBroadcast.NodesDestination, 0),
            Callsign.Parse(senderCall),
            info[0],
            Ax25Pid.NetRom,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        int before = _runtime.RoutingTable.NodeCount;

        // Port 0 is deliberately not a real port: the frame never touched a
        // transport, so attributing it to one would be a lie.
        bool handled = IngestFrame(0, frame.ToBytes());

        int after = _runtime.RoutingTable.NodeCount;
        int gained = after - before;

        if (!handled)
            return "The synthetic broadcast was not recognised as a NODES broadcast.";

        // A broadcast that parsed but taught us nothing is reported as such.
        // The usual cause is the self-guard rejecting a broadcast in our own
        // callsign, and saying "injected" for that would be a false success.
        if (gained == 0)
            return $"The broadcast from {senderCall} was recognised but taught us nothing. " +
                   "That is expected when the sender or destination is this node itself.";

        return $"Injected a broadcast from {senderCall} advertising {destinationCall} " +
               $"at quality {quality}: {gained} new destination(s), {after} known.";
    }

    /// <summary>
    /// Ages the routing table by one broadcast interval. Returns the number of
    /// routes that expired.
    /// </summary>
    public int Sweep()
    {
        int removed;
        lock (_gate) removed = _table.Sweep();

        if (removed > 0)
        {
            PublishSnapshot();
            Log($"{removed} route(s) expired and were dropped from the routing table.");
        }

        return removed;
    }

    // ---------------------------------------------------------------- options

    /// <summary>
    /// Translates the config's NET/ROM knobs into the engine's options.
    /// </summary>
    private static NetRomRoutingOptions BuildOptions(QspacketConfig config) => new()
    {
        ObsoleteInitial = config.NetRomObsInit,
        ObsoleteMinimum = config.NetRomObsMin,
        MinQuality = config.NetRomMinQuality,
        MaxDestinations = config.NetRomMaxNodes,

        // Port rank decides ties between two routes of equal quality via the
        // same neighbour on different ports. Ordering by the sysop's own port
        // numbering keeps that choice stable and explicable.
        PortRank = portId => PortRankOf(config, portId),
    };

    /// <summary>
    /// Sends INP3 routing information on its own schedule, independent of the
    /// NODES broadcast.
    /// </summary>
    private async Task RifLoopAsync(CancellationToken cancellationToken)
    {
        var interval = _rifInterval > TimeSpan.Zero
            ? _rifInterval
            : TimeSpan.FromMinutes(Math.Max(1, _config().NodesIntervalMinutes));

        while (!cancellationToken.IsCancellationRequested)
        {
            try { await Task.Delay(interval, cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            try { await SendRoutingInformationNowAsync(cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            catch (Exception ex) { Log($"INP3 routing information round failed: {ex.Message}"); }
        }
    }

    /// <summary>
    /// Sends this node's INP3 routing information to every neighbour once.
    /// </summary>
    private async Task SendRoutingInformationNowAsync(CancellationToken cancellationToken = default)
    {
        if (_localCall is null || _inp3 is null) return;

        var ports = _config().Ports
            .Where(p => _ports.IsPortRunning(p.PortNum))
            .Where(p => p.Band != PortBand.Hf || _config().NetRomOnHfEnabled)
            .ToList();

        // Nothing to fan out to means nothing is drained, so a withdrawal is
        // not lost on a round that could not advertise it.
        if (ports.Count == 0) return;

        // One drain per round, shared by every neighbour, so a withdrawal
        // reaches each of them exactly once.
        IReadOnlyList<Callsign> withdrawn;
        lock (_gate) withdrawn = _table.DrainRecentlyWithdrawn();

        foreach (var port in ports)
            await SendRifsAsync(port, withdrawn, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Sends this node's INP3 routing information to every neighbour reachable
    /// on a port, one RIF each, over that neighbour's interlink session.
    /// <para>
    /// A RIF is deliberately not a NODES-style broadcast. The INP3 design has
    /// neighbours exchange routing information as numbered I-frames in the
    /// connected state, and the library's own contract says the host wraps the
    /// result in a PID-0xCF I-frame on the neighbour's interlink. That also
    /// keeps the poison reverse honest: each neighbour gets an advertisement
    /// built with itself held out of it.
    /// </para>
    /// </summary>
    private async Task SendRifsAsync(
        PortConfig port,
        IReadOnlyCollection<Callsign> withdrawn,
        CancellationToken cancellationToken)
    {
        if (_sessions is null || _localCall is not { } myCall) return;

        List<Callsign> neighbours;

        lock (_gate)
        {
            neighbours = _table.Snapshot().Destinations
                .SelectMany(d => d.Routes)
                .Where(r => string.Equals(r.PortId, port.Id, StringComparison.OrdinalIgnoreCase))
                .Select(r => r.Neighbour)
                .Where(_inp3Peers.Contains)
                .Distinct()
                .ToList();
        }

        if (neighbours.Count == 0) return;

        foreach (var neighbour in neighbours)
        {
            if (neighbour.Equals(myCall)) continue;

            var packet = BuildRifFor(neighbour, withdrawn);
            if (packet is null) continue;

            try
            {
                await SendToNeighbourAsync(
                    neighbour, port, packet.ToBytes(), "INP3 routing information", cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"INP3 routing information for {neighbour} failed: {ex.Message}");
            }
        }
    }

    /// <summary>Records a neighbour as speaking INP3.</summary>
    private void RememberInp3Peer(Callsign call)
    {
        lock (_gate) _inp3Peers.Add(call);
    }

    /// <summary>
    /// Builds the RIF datagram this node would send to a neighbour. Exposed so
    /// the advertisement can be inspected without transmitting it.
    /// </summary>
    internal NetRomPacket? BuildRifFor(Callsign neighbour, IReadOnlyCollection<Callsign>? withdrawn = null)
    {
        if (_localCall is null || _inp3 is null) return null;

        Inp3Rif rif;
        lock (_gate) rif = _table.BuildRif(_localCall.Value, neighbour, withdrawn ?? []);

        // The transport header for a level-3 datagram is taken from the
        // library's own L3 probe rather than assembled here, so the opcode and
        // flag shape is the one the engine already transmits.
        var template = Inp3L3RttFrame
            .Build(_localCall.Value, null, NetRomNetworkHeader.DefaultTimeToLive, 0)
            .Packet;

        return new NetRomPacket
        {
            Network = new NetRomNetworkHeader
            {
                Origin = _localCall.Value,
                Destination = neighbour,
                TimeToLive = template.Network.TimeToLive,
            },
            Transport = template.Transport,
            Payload = rif.ToBytes(),
        };
    }

    /// <summary>
    /// Starts INP3 for this node. The engine self-drives off the system clock,
    /// so probes are paced by its own options rather than by our timers.
    /// </summary>
    private void StartInp3(Callsign localCall, Func<NetRomInp3Options>? optionsOverride)
    {
        var options = (optionsOverride?.Invoke() ?? NetRomInp3Options.Default) with
        {
            Enabled = true,
            PreferInp3Routes = true,
        };

        // A null tick interval means the engine only runs when the host calls
        // Tick(), which is the deterministic-test path. Production must give it
        // a cadence or it never probes at all.
        _inp3 = new Inp3Engine(localCall, options, TimeProvider.System, TimeSpan.FromSeconds(1));
        _inp3.SendL3Rtt = OnSendL3Rtt;
        _inp3.NeighbourDown += OnInp3NeighbourDown;
        _rifInterval = options.RifInterval;
    }

    /// <summary>
    /// A neighbour has stopped answering probes. Its routes are withdrawn and
    /// its cached interlink is dropped, so the next attempt dials it afresh
    /// instead of reusing a session that is no longer there.
    /// </summary>
    private void OnInp3NeighbourDown(object? sender, Inp3NeighbourDownEventArgs e) =>
        NeighbourStoppedAnswering(e.Neighbour, e.SilentForMs);

    /// <summary>
    /// Acts on a neighbour going silent. Separated from the event so the
    /// decision can be tested without waiting for a real probe timeout.
    /// </summary>
    internal void NeighbourStoppedAnswering(Callsign neighbour, long silentMs)
    {
        int dropped = 0;

        lock (_gate)
        {
            _inp3Peers.Remove(neighbour);

            // A neighbour can be reachable on more than one port, and each is
            // a separate route key in the table.
            var keys = _table.Snapshot().Destinations
                .SelectMany(d => d.Routes)
                .Where(r => r.Neighbour.Equals(neighbour))
                .Select(r => new NeighbourKey(r.PortId, r.Neighbour))
                .Distinct()
                .ToList();

            foreach (var key in keys) dropped += _table.MarkNeighbourDown(key);
        }

        foreach (string key in _interlinks.Keys.Where(k =>
                     k.EndsWith("|" + neighbour, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            _interlinks.TryRemove(key, out _);
        }

        Log($"{neighbour} stopped answering INP3 probes after {silentMs / 1000}s: " +
            $"{dropped} route(s) withdrawn and its interlink will be re-dialled.");

        if (dropped > 0) PublishSnapshot();
    }

    /// <summary>
    /// Transmits an INP3 probe the engine has produced. The frame arrives ready
    /// to send, so it goes down the same interlink path as any other L3
    /// datagram; a probe that cannot be routed is dropped, never invented onto
    /// a port that has no route.
    /// </summary>
    private void OnSendL3Rtt(Callsign neighbour, Inp3L3RttFrame frame)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                NetRomRoutingSnapshot snapshot;
                lock (_gate) snapshot = _table.Snapshot();

                var route = snapshot.Destinations
                    .SelectMany(d => d.Routes)
                    .FirstOrDefault(r => r.Neighbour.Equals(neighbour));

                if (route is null || _sessions is null) return;

                var port = _config().Ports.FirstOrDefault(p =>
                    string.Equals(p.Id, route.PortId, StringComparison.OrdinalIgnoreCase));

                if (port is null) return;
                if (port.Band == PortBand.Hf && !_config().NetRomOnHfEnabled) return;

                await SendToNeighbourAsync(
                    neighbour, port, frame.Packet.ToBytes(), "INP3 probe", CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log($"INP3 probe to {neighbour} failed: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Sends one level-3 datagram to a neighbour over its interlink. Shared by
    /// probes and routing information, which travel the same way.
    /// </summary>
    private async Task SendToNeighbourAsync(
        Callsign neighbour, PortConfig port, byte[] payload, string what, CancellationToken cancellationToken)
    {
        if (_sessions is null) return;

        var session = await EnsureInterlinkAsync(neighbour, port, cancellationToken).ConfigureAwait(false);

        if (!_sessions.SendLayer3(port.PortNum, session, payload, Ax25Pid.NetRom))
            Log($"Could not send {what} to {neighbour} on {port.Id}.");
    }

    private static int PortRankOf(QspacketConfig config, string portId) =>
        config.Ports.FirstOrDefault(p =>
            string.Equals(p.Id, portId, StringComparison.OrdinalIgnoreCase))?.PortNum ?? int.MaxValue;

    private void Log(string message) =>
        Logged?.Invoke(this, new NetRomLogEventArgs { Message = message });

    /// <summary>
    /// A one-line summary of routing state, for the node's INFO display.
    /// </summary>
    public string Summary()
    {
        lock (_gate)
        {
            var snapshot = _table.Snapshot();
            string last = LastBroadcastAt is { } at ? at.LocalDateTime.ToString("HH:mm:ss") : "never";
            return $"{snapshot.DestinationCount} destinations, {snapshot.NeighbourCount} neighbours, " +
                   $"last broadcast {last}";
        }
    }
}

/// <summary>A NET/ROM event worth showing the sysop.</summary>
public sealed class NetRomLogEventArgs : EventArgs
{
    public required string Message { get; init; }
}

/// <summary>A NET/ROM L4 circuit became connected and ready for a user.</summary>
public sealed class NetRomCircuitOpenedEventArgs : EventArgs
{
    public required NetRomCircuit Circuit { get; init; }
    public required int PortNum { get; init; }
    public required string PortId { get; init; }
    public required string OriginatingUser { get; init; }
    public required bool IsInbound { get; init; }
}
