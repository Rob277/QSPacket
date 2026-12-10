using System.Net;
using System.Net.Sockets;
using Packet.Ax25;
using Packet.Core;
using QSPacket.Core.Aprs;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Licensing;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;

namespace QSPacket.Core.Node;

/// <summary>
/// Runs the node: it opens the ports, starts NET/ROM routing and the beacons on
/// top of them, then the AX.25 session layer and the command server on top of
/// that.
/// <para>
/// This work used to sit in the window's view model. Keeping it here means the
/// same node can run without a window, and the window only shows what this
/// object reports. Nothing here invents a port that is not open: a port with
/// no hardware behind it is reported down with its reason.
/// </para>
/// </summary>
public sealed class NodeHost : IAsyncDisposable
{
    private readonly NodeRuntime _runtime;
    private readonly Func<QspacketConfig> _config;
    private readonly NodeHostOptions _options;
    private BeaconService? _beacon;
    private HttpClient? _http;
    private HttpClient? _llmHttp;
    private LlmCommandService? _llmService;
    private ILlmProvider? _llmProvider;
    private string? _activeLlmModel;
    private TelnetServer? _telnetConsole;
    private AprsIsClient? _aprsIs;
    private AprsBridge? _aprsBridge;
    private NodeMapReporter? _nodeMap;
    private SnmpAgent? _snmp;
    private WebStatusServer? _webStatus;
    private HfGatewayHost? _hfGateway;
    private CancellationTokenSource? _forwardTimer;
    private Task? _forwardLoop;

    /// <summary>Peers a forward is talking to right now, so a second run cannot double-dial one.</summary>
    private readonly HashSet<string> _forwardingTo = new(StringComparer.OrdinalIgnoreCase);
    private ForwardStateStore? _forwardState;

    public NodeHost(
        NodeRuntime runtime,
        Func<QspacketConfig> config,
        NodeHostOptions? options = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _options = options ?? new NodeHostOptions();
    }

    /// <summary>The open ports, or null when the node is not running.</summary>
    public PortManager? Ports { get; private set; }

    /// <summary>NET/ROM level-3 routing, once the ports are open.</summary>
    public NetRomService? NetRom { get; private set; }

    /// <summary>The AX.25 session layer, once the node has started.</summary>
    public SessionManager? Sessions { get; private set; }

    /// <summary>The command server that answers stations, once it is running.</summary>
    public NodeCommandServer? Commands { get; private set; }

    /// <summary>The mailbox and Winlink gateway, or null when the node has none.</summary>
    public MailboxHost? Mailbox { get; private set; }

    /// <summary>The chat room, or null when no CHAT application is configured.</summary>
    public ChatService? Chat { get; private set; }

    /// <summary>The weather service the WX command uses.</summary>
    public WeatherService? Weather { get; private set; }

    /// <summary>The propagation service the PROP command uses.</summary>
    public PropagationService? Propagation { get; private set; }

    /// <summary>The DX cluster feed, or null when it is off or not configured.</summary>
    public DxClusterService? Dx { get; private set; }

    /// <summary>A one-line chat status for the window.</summary>
    public string ChatState { get; private set; } = "No chat room is configured.";

    /// <summary>A short state word for the CHAT application box.</summary>
    public string ChatStatus { get; private set; } = "not configured";

    /// <summary>The periodic beacon sender, or null when it is not running.</summary>
    public BeaconService? Beacons => _beacon;

    /// <summary>The telnet console listener, or null when it is off.</summary>
    public TelnetServer? TelnetConsole => _telnetConsole;

    /// <summary>The APRS-IS client, or null when the gateway is off.</summary>
    public AprsIsClient? AprsIs => _aprsIs;

    /// <summary>The APRS bridge between the radio port and APRS-IS.</summary>
    public AprsBridge? AprsBridge => _aprsBridge;

    /// <summary>The node map reporter, or null when registration is off.</summary>
    public NodeMapReporter? NodeMap => _nodeMap;

    /// <summary>The SNMP agent, or null when it is off.</summary>
    public SnmpAgent? Snmp => _snmp;

    /// <summary>The read-only status page, or null when it is off.</summary>
    public WebStatusServer? WebStatus => _webStatus;

    /// <summary>The assistant, or null when it is off or has no model.</summary>
    public LlmCommandService? Llm => _llmService;

    /// <summary>The HF (ARDOP) gateway, or null when it is off.</summary>
    public HfGatewayHost? HfGateway => _hfGateway;

    /// <summary>True while a scheduled forwarding run is under way.</summary>
    public bool IsForwarding => Volatile.Read(ref _forwardingRuns) > 0;

    /// <summary>
    /// The forwarding state the node is using, loaded on first use. The
    /// desktop reads and changes it through this property so there is one
    /// writer and one copy: a window that kept its own would overwrite the
    /// node's counts with stale ones.
    /// </summary>
    /// <summary>
    /// The APRS positions heard lately, fed by the gateway's own packets, so the
    /// map draws only a place a station really sent.
    /// </summary>
    public AprsPositionStore AprsPositions { get; } = new();

    /// <summary>The recently heard stations, for the map and the tables.</summary>
    public MheardList Mheard => _runtime.Mheard;

    /// <summary>
    /// When this node last started, for the daily uptime. The runtime's own
    /// clock, so a statistic and the STATS command agree.
    /// </summary>
    public DateTimeOffset StartedAt => _runtime.Stats.StartedAt;

    private StatisticsStore? _statistics;

    /// <summary>
    /// The daily statistics, loaded on first use, so the host and the windows
    /// share one store and one writer.
    /// </summary>
    public StatisticsStore? Statistics
    {
        get
        {
            if (_statistics is not null || _options.StatisticsPath is null) return _statistics;

            _statistics = StatisticsStore.Load(
                _options.StatisticsPath,
                _options.StatisticsRetention?.Invoke() ?? StatisticsLimits.DefaultRetentionDays);

            return _statistics;
        }
    }

    public ForwardStateStore? ForwardState
    {
        get
        {
            if (_forwardState is not null || _options.ForwardStatePath is null) return _forwardState;
            lock (_forwardingTo)
            {
                _forwardState ??= ForwardStateStore.Load(_options.ForwardStatePath);
            }

            return _forwardState;
        }
    }

    private bool IsForwardingTo(string callsign)
    {
        lock (_forwardingTo) return _forwardingTo.Contains(callsign);
    }

    private void MarkForwardingTo(string callsign, bool busy)
    {
        lock (_forwardingTo)
        {
            if (busy) _forwardingTo.Add(callsign);
            else _forwardingTo.Remove(callsign);
        }
    }

    private int _forwardingRuns;

    public bool IsRunning => Ports is not null;

    /// <summary>Something the operator should see, with how serious it is.</summary>
    public event EventHandler<NodeHostLogEventArgs>? Logged;

    /// <summary>
    /// Forwarded from NET/ROM when a level-4 circuit opens. The window uses it
    /// to greet an inbound station with the node prompt.
    /// </summary>
    public event EventHandler<NetRomCircuitOpenedEventArgs>? CircuitOpened;

    /// <summary>
    /// Raised after the mailbox starts or stops. The window reads
    /// <see cref="Mailbox"/> here, because the start happens during
    /// <see cref="StartAsync"/>, before it can look for itself.
    /// </summary>
    public event EventHandler? MailboxChanged;

    /// <summary>
    /// Raised after the chat room and the internet services start or stop. The
    /// window reads <see cref="Chat"/> here, because the start happens during
    /// <see cref="StartAsync"/>.
    /// </summary>
    public event EventHandler? AppsChanged;

    /// <summary>
    /// True when this run must stay off the network: every listener and bridge
    /// is skipped, and the operator is told once. Ports, routing and the
    /// mailbox still run, because the radio side is the node. Set by the
    /// application before <see cref="StartAsync"/> when the last run did not
    /// stop cleanly.
    /// </summary>
    public bool SafeMode { get; set; }

    /// <summary>
    /// Opens every configured port, starts routing over them, and then starts
    /// the session layer and command server. Safe to call once; a second call
    /// does nothing.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (Ports is not null) return;

        QspacketConfig config = _config();

        // The runtime is the one place the port states live, so the host puts
        // the configured ports there itself rather than trusting a caller to
        // have done it.
        _runtime.ApplyPortConfig(config.Ports);

        var ports = new PortManager(_runtime, config.DireWolfPath);

        ports.PortStateChanged += (_, e) =>
            Log(e.IsActive ? DiagnosticSeverity.Info : DiagnosticSeverity.Warning,
                $"Port {e.PortNum}: {(e.IsActive ? "up" : $"down — {e.Message}")}");

        // AXIPUDP is the master switch for internet linking. A link the sysop
        // has switched off is reported as held back rather than opened behind
        // their back, and it says so instead of looking like broken hardware.
        var portsToOpen = config.Ports
            .Where(p => config.AxipUdpEnabled || !PortTypes.IsUdpLink(p.Type))
            .ToList();

        if (!config.AxipUdpEnabled)
        {
            foreach (var port in config.Ports.Where(p => PortTypes.IsUdpLink(p.Type)))
            {
                _runtime.SetPortState(port.PortNum, active: false,
                    reason: "AXIPUDP is off in Setup, so this AXUDP link was not opened.");
            }
        }

        await ports.OpenAllAsync(portsToOpen, cancellationToken).ConfigureAwait(false);
        Ports = ports;

        foreach (var port in _runtime.Ports.Where(p => !p.IsActive))
            Log(DiagnosticSeverity.Warning, $"Port {port.PortNum} ({port.Id}): {port.StatusMessage}");

        StartNetRom();
        StartBeacons();

        // The session layer sits on the open ports, so it starts last. A
        // failure here must not leave half a node behind: the ports are closed
        // again and the error is passed on.
        try
        {
            await StartSessionsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>
    /// Starts NET/ROM routing: hearing neighbours' NODES broadcasts, and
    /// originating our own on the configured interval.
    /// <para>
    /// This runs after the ports are open, because it listens on the port
    /// layer's frame stream and broadcasts through it. It runs even when no
    /// licence database is loaded: routing is a layer-3 concern and has
    /// nothing to do with who is allowed to connect.
    /// </para>
    /// </summary>
    private void StartNetRom()
    {
        if (Ports is null) return;

        var netRom = new NetRomService(_runtime, Ports, () => _config());

        netRom.Logged += (_, e) => Log(DiagnosticSeverity.Warning, $"[NET/ROM] {e.Message}");
        netRom.CircuitOpened += (_, e) =>
        {
            CircuitOpened?.Invoke(this, e);
            OnNetRomCircuitOpened(e);
        };

        netRom.Start();
        NetRom = netRom;

        int interval = _config().NodesIntervalMinutes;
        Log(DiagnosticSeverity.Info,
            $"NET/ROM routing started: NODES broadcasts every {interval} minute(s)" +
            (_config().NetRomOnHfEnabled ? ", including HF ports." : ", VHF/UHF ports only."));
    }

    private void StartBeacons()
    {
        if (Ports is null) return;

        _beacon = new BeaconService(_runtime, Ports, () => _config());
        _beacon.Logged += (_, e) => Log(DiagnosticSeverity.Info, $"[BEACON] {e.Message}");
        _beacon.Start();
    }

    /// <summary>
    /// Starts the session layer, which is what actually checks a connecting
    /// station against the licence database, and the command server that
    /// answers it once it is admitted.
    /// <para>
    /// The hooks come from the caller because the licence database, the saved
    /// configuration and the mailbox belong to the application, not to the
    /// node's link layer.
    /// </para>
    /// </summary>
    private async Task StartSessionsAsync(CancellationToken cancellationToken)
    {
        if (Ports is null) return;

        var policy = _options.Policy?.Invoke();
        var sessions = new SessionManager(_runtime, policy, num => _config().FindPort(num));

        sessions.ConnectionDecided += (_, e) =>
        {
            // Counted here, at the one gate every session passes: a headless
            // node then has the same connect history as the desktop.
            Statistics?.RecordConnect(e.IsAllowed, e.Reason, DateTimeOffset.UtcNow);

            if (e.IsAllowed)
            {
                Log(DiagnosticSeverity.Info,
                    $"{e.Callsign} connected on port {e.PortNum} ({e.PortId}). {e.Reason}");
            }
            else
            {
                // A refusal is worth showing prominently: the sysop needs to
                // know someone tried and was turned away, and why.
                Log(DiagnosticSeverity.Warning,
                    $"{e.Callsign} refused on port {e.PortNum} ({e.PortId}): {e.Reason}");
            }
        };

        sessions.SessionClosed += (_, e) =>
            Log(DiagnosticSeverity.Info, $"{e.Callsign} disconnected: {e.Reason}");

        sessions.SendFailed += (_, e) =>
            Log(DiagnosticSeverity.Warning, $"Could not send to {e.Callsign}: {e.Reason}");

        // The command server answers the station once it is admitted. It is
        // created regardless of whether licence checking is on, so a node with
        // no database still serves its command surface.
        var commands = new NodeCommandServer(_runtime, sessions, () => _config())
        {
            SaveConfig = _options.SaveConfig,
            // Routing is already running when the command server is built, so
            // the RF commands report the live table instead of an empty one.
            NetRom = NetRom,
            // A connect asks the VARA channels what they are doing.
            Ports = Ports,
            InfoText = _options.InfoText,
            LicenseLookup = _options.LicenseLookup,
            AccessCheck = _options.AccessCheck,
        };

        commands.Logged += (_, e) => Log(DiagnosticSeverity.Info, $"[RF] {e.Callsign} {e.Message}");

        // The assistant is built here, on the command server it serves.
        // An externally supplied service (the old Llm hook) still wins:
        // it is given to the server as it is, and the host does not own it.
        _llmService = _options.Llm?.Invoke();
        if (_llmService is not null) commands.Llm = _llmService;
        else StartLlm(commands);

        sessions.ConnectionDecided += (_, e) =>
        {
            // The call the station dialled decides what answers it: the node
            // prompt, or an application's own callsign such as the BBS. A call
            // this node made itself is not greeted at all: its welcome text
            // would be sent to the far end, and a forwarding peer would take it
            // for protocol. That is how a forward used to fail at once.
            if (e.IsAllowed && !sessions.IsOutboundSession(e.PortNum, e.Callsign))
                commands.GreetStation(e.PortNum, e.Callsign, e.Local);
        };

        Sessions = sessions;
        Commands = commands;

        // The HF gateway answers on its own modem link, so it starts with the
        // node like the mailbox does, before any port is attached. The mailbox
        // starts it, because the gateway serves its RMS service; the node host
        // owns it, so it stops with the node rather than with the mailbox.
        _hfGateway = new HfGatewayHost(() => _config(), _options.HfGateway);
        _hfGateway.Logged += (_, e) => Log(e.Severity, e.Message);

        // The mailbox is built on the command server, so it is started here,
        // before any port is attached: a station connecting immediately must
        // find a working mailbox rather than one that is still coming up.
        if (_options.Mailbox is not null)
        {
            // Safe mode is read per start, so a reload after the sysop has seen
            // the fault starts the network services again.
            var mailboxOptions = _options.Mailbox with { InternetAllowed = () => !SafeMode };
            var mailbox = new MailboxHost(() => _config(), mailboxOptions);
            mailbox.Logged += (_, e) => Log(e.Severity, e.Message);

            Mailbox = mailbox;
            await mailbox.StartAsync(commands, _hfGateway).ConfigureAwait(false);

            // A message left on the shelf is counted by the BBS itself, because
            // that is the one place a message is accepted.
            if (mailbox.Bbs is { } bbsService) bbsService.Statistics = Statistics;

            MailboxChanged?.Invoke(this, EventArgs.Empty);
        }

        // The applications that answer on the command server start here too,
        // for the same reason: a station may type WX or CHAT at any time.
        await StartAppsAsync(commands).ConfigureAwait(false);

        // The optional network services have sockets of their own, so they
        // start here too: after the command server they serve, before any
        // port is attached.
        await StartNetServicesAsync(commands).ConfigureAwait(false);

        // The mailbox is built on the command server, so it is started here,
        // before any port is attached: a station connecting immediately must
        // find a working mailbox rather than one that is still coming up.
        if (_options.OnSessionsCreated is not null)
            await _options.OnSessionsCreated().ConfigureAwait(false);

        if (!sessions.IsEnforcing)
        {
            Log(DiagnosticSeverity.Warning,
                "No licence database is loaded, so connecting stations are not licence-checked. " +
                "Import one from Setup → Callsigns to enforce the HF restriction.");
        }

        foreach (var port in _config().Ports)
        {
            var transport = Ports.GetTransport(port.PortNum);
            if (transport is null) continue;

            try
            {
                await sessions
                    .AttachAsync(port.PortNum, transport, _config().NodeCall, cancellationToken)
                    .ConfigureAwait(false);
                // A station dialling an application's own call must be answered
                // by that application, not by the node prompt.
                RegisterApplicationCalls(sessions, port.PortNum);
                _options.PortAttached?.Invoke(port.PortNum);
            }
            catch (Exception ex)
            {
                Log(DiagnosticSeverity.Error,
                    $"Could not start sessions on port {port.PortNum} ({port.Id}): {ex.Message}");
            }
        }

        Log(DiagnosticSeverity.Info,
            $"Licence checking is active on {sessions.ActivePortCount} port(s).");

        // NET/ROM hears L3 datagrams from connected neighbours and originates
        // its own L4 circuits over the same AX.25 listener.
        NetRom?.AttachSessions(sessions);

        StartForwardTimer(sessions, commands);
    }

    /// <summary>
    /// Registers each application's callsign with the AX.25 listener, so a
    /// station dialling GB7TST-1 is answered by the BBS instead of silence.
    /// <para>
    /// Only applications set to answer on their own callsign are registered;
    /// the rest stay reachable by typing their alias at the node prompt, and
    /// the node's own call is never added twice.
    /// </para>
    /// </summary>
    private void RegisterApplicationCalls(SessionManager sessions, int portNum)
    {
        QspacketConfig config = _config();

        foreach (var application in config.Applications)
        {
            if (!application.AnswersOnSsid) continue;
            if (application.Callsign.Length == 0) continue;
            if (application.Callsign.Equals(config.NodeCall, StringComparison.OrdinalIgnoreCase)) continue;

            if (!sessions.AddLocalAlias(portNum, application.Callsign))
            {
                Log(DiagnosticSeverity.Warning,
                    $"Could not answer {application.Callsign} ({application.Alias}) on port {portNum}: " +
                    "the callsign is not usable or the port is not attached.");
            }
        }
    }

    /// <summary>
    /// A station that routed here over NET/ROM is a station at the node, so it
    /// gets the node prompt. Without this it is connected to a node that never
    /// speaks to it.
    /// </summary>
    private void OnNetRomCircuitOpened(NetRomCircuitOpenedEventArgs e)
    {
        if (!e.IsInbound || Commands is null) return;

        try
        {
            Commands.AttachCircuit(e.Circuit, e.PortNum, e.PortId, e.OriginatingUser);
        }
        catch (Exception ex)
        {
            // A circuit that cannot be greeted must not take the node down.
            Log(DiagnosticSeverity.Warning,
                $"Could not greet {e.OriginatingUser} over NET/ROM: {ex.Message}");
        }
    }

    /// <summary>
    /// Starts the forwarding timer when the mailbox has forwarding and an
    /// interval is set. Each cycle forwards pending mail to every configured
    /// peer. One timer runs for the node, so a reload cannot leave two.
    /// </summary>
    private void StartForwardTimer(SessionManager sessions, NodeCommandServer commands)
    {
        StopForwardTimer();

        if (_options.ForwardInterval?.Invoke() is not { } interval) return;
        if (interval <= TimeSpan.Zero) return;
        if (Mailbox?.Forwarding is null) return;

        Log(DiagnosticSeverity.Info,
            $"BBS forwarding scheduled every {interval.TotalMinutes:0.#} minute(s)");

        var cts = _forwardTimer = new CancellationTokenSource();
        _forwardLoop = ScheduleForwardAsync(sessions, commands, interval, cts);
    }

    private void StopForwardTimer()
    {
        var timer = _forwardTimer;
        _forwardTimer = null;

        // Cancel only. A run in progress is waited for at the one place that
        // stops the sessions it uses, see WaitForForwardingToFinish. This
        // method is also called while a start is still running, where
        // waiting would deadlock.
        timer?.Cancel();
    }

    /// <summary>
    /// Runs a periodic forwarding loop. Each cycle checks every configured peer
    /// and forwards pending mail. The interval is read afresh each cycle, so a
    /// reload that changes it takes effect on the next cycle.
    /// </summary>
    private async Task ScheduleForwardAsync(
        SessionManager sessions, NodeCommandServer commands, TimeSpan interval, CancellationTokenSource cancellationTokenSource)
    {
        CancellationToken cancellationToken = cancellationTokenSource.Token;
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
                if (cancellationToken.IsCancellationRequested) return;

                await ForwardAllConfiguredAsync(sessions, commands, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Stopping.
        }
        finally
        {
            // The token source is disposed here, not by StopForwardTimer: a
            // run in progress may still register on it, and disposing it
            // early would fault that run.
            if (ReferenceEquals(_forwardTimer, cancellationTokenSource)) _forwardTimer = null;
            cancellationTokenSource.Dispose();
        }
    }

    /// <summary>Forward pending mail to every configured peer.</summary>
    private async Task ForwardAllConfiguredAsync(
        SessionManager sessions, NodeCommandServer commands, CancellationToken cancellationToken)
    {
        if (commands.BbsForwarding is null) return;

        // A run under way is one of the reasons the exit prompt asks first: a
        // message can be half sent when the ports go down.
        Interlocked.Increment(ref _forwardingRuns);

        try
        {
            var peers = _config().ForwardPeers
                .Where(p => !string.IsNullOrWhiteSpace(p.Callsign))
                .ToList();

            int nodeInterval = _config().ForwardIntervalMinutes;

            foreach (var peer in peers)
            {
                if (cancellationToken.IsCancellationRequested) break;

                try
                {
                    // Why this peer is or is not tried now is one decision, made
                    // in one place, so the window and the timer cannot disagree
                    // about whether the node is waiting, held or out of tries.
                    var policy = peer.Policy(nodeInterval);
                    var state = ForwardState?.For(peer.Callsign) ?? new ForwardPeerState();
                    bool hasMail = Mailbox?.Store?.PendingForwardFor(peer.Callsign).Count > 0;

                    var decision = ForwardDecisions.For(
                        state,
                        policy,
                        hasMail,
                        sessions.HasSessionTo(peer.Callsign) || IsForwardingTo(peer.Callsign),
                        DateTimeOffset.Now);

                    if (!decision.Allowed)
                    {
                        // Only the reasons a sysop must act on are logged. A peer
                        // with no mail is the normal case and would fill the log.
                        if (decision.Stuck || state.Held)
                        {
                            Log(DiagnosticSeverity.Warning, $"Forward to {peer.Callsign} skipped: {decision.Reason}");
                        }

                        continue;
                    }

                    int portNum = peer.PortNum > 0 ? peer.PortNum : _runtime.Ports
                        .Where(p => p.IsActive && p.Quality > 0)
                        .OrderBy(p => p.PortNum)
                        .FirstOrDefault()?.PortNum ?? 0;
                    if (portNum <= 0) continue;

                    MarkForwardingTo(peer.Callsign, true);

                    var session = await sessions.ConnectAsync(portNum, peer.Callsign, cancellationToken)
                        .ConfigureAwait(false);
                    var exchange = new BbsForwardingExchange(
                        commands.BbsForwarding, peer.Callsign, portNum, session, sessions);
                    var result = await exchange.StartAsync(cancellationToken).ConfigureAwait(false);
                    sessions.Disconnect(portNum, peer.Callsign, "Scheduled forward");

                    if (result.Failure is null)
                    {
                        ForwardState?.RecordSuccess(peer.Callsign, DateTimeOffset.Now);
                    }
                    else
                    {
                        ForwardState?.RecordFailure(peer.Callsign, DateTimeOffset.Now, result.Failure);
                    }

                    StatisticsWiring.ForwardFinished(
                        Statistics, result.Sent, result.Failure is null, DateTimeOffset.UtcNow);

                    Log(DiagnosticSeverity.Info,
                        result.Failure is null
                            ? $"Forward to {peer.Callsign}: {result.Sent} sent, {result.Received} received"
                            : $"Forward to {peer.Callsign} failed: {result.Failure}");
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ForwardState?.RecordFailure(peer.Callsign, DateTimeOffset.Now, ex.Message);
                    Log(DiagnosticSeverity.Warning,
                        $"Scheduled forward to {peer.Callsign}: {ex.Message}");
                }
                finally
                {
                    MarkForwardingTo(peer.Callsign, false);
                }
            }
        }
        finally
        {
            Interlocked.Decrement(ref _forwardingRuns);
        }
    }

    /// <summary>
    /// How long a stop waits for a forwarding run. A run checks the cancelled
    /// token between peers, so this is only reached when it is stuck; the
    /// property exists so a test can prove the bound without waiting 30 s.
    /// </summary>
    internal TimeSpan ForwardStopTimeout { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Waits for a forwarding run in progress to end at the next peer. Bounded,
    /// so a stuck run cannot block a stop.
    /// </summary>
    private async Task WaitForForwardingToFinishAsync()
    {
        Task? loop = _forwardLoop;
        _forwardLoop = null;
        if (loop is null) return;

        await AwaitForwardingStopAsync(loop).ConfigureAwait(false);
    }

    /// <summary>
    /// Waits for one forwarding run, up to <see cref="ForwardStopTimeout"/>.
    /// The sessions are disposed right after this, and a run that does not end
    /// faults out against them and is caught by the loop, so the stop goes on.
    /// </summary>
    internal async Task AwaitForwardingStopAsync(Task loop)
    {
        try
        {
            await loop.WaitAsync(ForwardStopTimeout).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            Log(DiagnosticSeverity.Warning,
                $"A BBS forwarding run did not end within {ForwardStopTimeout.TotalSeconds:0} second(s), " +
                "so the node stops anyway. A message may be half sent.");
        }
        catch { /* a failed run must not block the stop */ }
    }

    /// <summary>
    /// Stops the command server and the session layer but leaves routing and
    /// the ports open. A reload uses this before it tears the rest down,
    /// because the command server holds subscriptions to the sessions.
    /// </summary>
    public async Task StopSessionsAsync()
    {
        // The forwarding timer sends through the sessions below, so it stops
        // first. Cancelling its wait lets a run in progress end at the next peer,
        // and waiting for it here means no run touches the sessions while they
        // are disposed.
        StopForwardTimer();
        await WaitForForwardingToFinishAsync().ConfigureAwait(false);

        // The assistant serves the command server below, so it lets go
        // before the server does. An externally supplied service is not
        // owned here, so it is left alone.
        if (_llmProvider is not null) StopLlm(Commands);

        // The network services hold sockets of their own and the APRS bridge
        // holds a subscription to the ports, so they let go first.
        await StopNetServicesAsync().ConfigureAwait(false);

        // The applications hand their services to the command server, so they
        // let go before it is disposed.
        await StopAppsAsync(Commands).ConfigureAwait(false);

        // The mailbox holds the socket and the relay, and it hands services to
        // the command server, so it lets go before the server does.
        if (Mailbox is not null)
        {
            var mailbox = Mailbox;
            await mailbox.StopAsync(Commands).ConfigureAwait(false);
            Mailbox = null;
            MailboxChanged?.Invoke(this, EventArgs.Empty);
        }

        // The HF gateway serves the mailbox's RMS service on its own modem
        // link, so it stops before the command server it holds.
        if (_hfGateway is not null)
        {
            var gateway = _hfGateway;
            _hfGateway = null;
            await gateway.StopAsync(Commands).ConfigureAwait(false);
            await gateway.DisposeAsync().ConfigureAwait(false);
        }

        var commands = Commands;
        Commands = null;
        if (commands is not null) await commands.DisposeAsync().ConfigureAwait(false);

        var sessions = Sessions;
        Sessions = null;
        if (sessions is not null) await sessions.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Stops the beacons and NET/ROM but leaves the ports open. A reload uses
    /// this before it tears down the session layer, because both send through
    /// the port manager and must let go first.
    /// </summary>
    public async Task StopRoutingAsync()
    {
        if (_beacon is not null)
        {
            var beacon = _beacon;
            _beacon = null;
            await beacon.DisposeAsync().ConfigureAwait(false);
        }

        if (NetRom is not null)
        {
            var netRom = NetRom;
            NetRom = null;
            await netRom.DisposeAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Starts the assistant if configured and enabled, and hands it to the
    /// command server. A reload calls this again, so the same model stays
    /// loaded and its weights are not read from disk a second time.
    /// </summary>
    private void StartLlm(NodeCommandServer commands)
    {
        QspacketConfig config = _config();
        if (!config.LlmEnabled)
        {
            StopLlm(commands);
            return;
        }

        // A configured path wins; otherwise a GGUF dropped in a models
        // folder is used, beside the executable first and beside the
        // configuration second. Nothing here touches the network.
        var location = ModelResolver.Resolve(
            config,
            _options.AssistantBaseDirectory ?? AppContext.BaseDirectory,
            _options.AssistantDataDirectory);

        if (!location.IsAvailable)
        {
            StopLlm(commands);
            Log(DiagnosticSeverity.Info, location.Ambiguous
                ? "Several GGUF files are in the models folder, so none was chosen. " +
                  "Set LLMMODEL to the one to use."
                : "No assistant model is installed, so the assistant is off. The node and " +
                  "its commands are unaffected. Put a GGUF in the models folder, or set " +
                  "LLMMODEL to a model file or a remote endpoint.");
            return;
        }

        string path = location.Path!;
        // Keep the existing weights resident when unrelated settings change.
        if (_llmProvider is { IsAvailable: true } &&
            string.Equals(_activeLlmModel, path, StringComparison.Ordinal))
        {
            commands.Llm = _llmService;
            _options.AssistantChanged?.Invoke(_llmService);
            return;
        }

        StopLlm(commands);
        try
        {
            ILlmProvider provider;
            string displayModel;

            if (location.IsRemote)
            {
                // HTTP endpoint: OpenAI-compatible API.
                var parts = path.Split('|');
                string endpoint = parts[0];
                string model = parts.Length > 1 ? parts[1] : "default";
                string? apiKey = parts.Length > 2 ? parts[2] : null;
                _llmHttp ??= new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
                provider = new OpenAiLlmProvider(_llmHttp, endpoint, model, apiKey);
                displayModel = model;
            }
            else if (File.Exists(path))
            {
                // Local GGUF file.
                var local = new LocalLlmProvider(path);
                provider = local;
                displayModel = Path.GetFileName(path);
            }
            else
            {
                Log(DiagnosticSeverity.Warning,
                    $"LLM model path '{path}' is not a URL and no file was found there. " +
                    "The assistant will not start.");
                commands.Llm = null;
                _options.AssistantChanged?.Invoke(null);
                return;
            }

            _llmProvider = provider;
            _activeLlmModel = path;
            _llmService = new LlmCommandService(
                provider,
                () => _config(),
                _runtime,
                _options.AssistantExecute ?? (_ => null));
            _llmService.UseConcisePrompt = !location.IsRemote;
            commands.Llm = _llmService;
            _options.AssistantChanged?.Invoke(_llmService);

            // Say once, where the assistant announces itself, what a floor-tier
            // model will not do well. A caveat repeated on every request would
            // be noise; said once at startup it sets the expectation.
            string caution = location.Source == ModelSource.Remote
                ? ""
                : ModelCatalog.CautionForFileName(Path.GetFileName(path)) is { Length: > 0 } limited
                    ? " " + limited
                    : "";

            Log(DiagnosticSeverity.Info, $"LLM assistant ready ({(location.IsRemote ? "remote" : "local, model loaded")}: {displayModel}).{caution}");
        }
        catch (Exception ex)
        {
            Log(DiagnosticSeverity.Warning, $"Could not start LLM assistant: {ex.Message}");
            StopLlm(commands);
        }
    }

    /// <summary>
    /// Stops the assistant and clears it from the command server and from the
    /// caller's slot, so neither side can answer with a dead service.
    /// </summary>
    private void StopLlm(NodeCommandServer? commands = null)
    {
        if (commands is not null) commands.Llm = null;
        _llmService = null;
        _llmProvider?.Dispose();
        _llmProvider = null;
        _activeLlmModel = null;
        _options.AssistantChanged?.Invoke(null);
    }

    /// <summary>
    /// Starts the applications that answer on the command server: the chat
    /// room, and the internet services behind WX, PROP and DX.
    /// <para>
    /// Weather and space weather are always available: neither costs anything
    /// until a station asks. The DX feed is started only when its slot, its
    /// switch and a host are all present, because it holds a connection open.
    /// </para>
    /// </summary>
    private async Task StartAppsAsync(NodeCommandServer commands)
    {
        await StopAppsAsync(commands).ConfigureAwait(false);

        QspacketConfig config = _config();

        var chatApplication = config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("CHAT", StringComparison.OrdinalIgnoreCase));

        if (chatApplication is null)
        {
            ChatState = "No chat room is configured.";
            ChatStatus = "not configured";
        }
        else
        {
            Chat = new ChatService(chatApplication.Callsign, chatApplication.Alias);
            commands.Chat = Chat;

            ChatStatus = "running";
            ChatState = $"{chatApplication.Callsign} ({chatApplication.Alias}), one room on every port";
            Log(DiagnosticSeverity.Info,
                $"Chat room started: {chatApplication.Callsign} ({chatApplication.Alias})");
        }

        _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        Weather = new WeatherService(_http);
        Propagation = new PropagationService(_http);
        commands.Weather = Weather;
        commands.Propagation = Propagation;

        bool hasSlot = config.Applications.Any(a =>
            a.Alias.Equals("DX", StringComparison.OrdinalIgnoreCase));

        if (hasSlot && config.DxClusterEnabled && config.DxClusterHost.Trim().Length > 0)
        {
            Dx = new DxClusterService(
                config.DxClusterHost.Trim(), config.DxClusterPort, config.NodeCall);
            Dx.Start();
            commands.Dx = Dx;

            Log(DiagnosticSeverity.Info,
                $"DX cluster: connecting to {Dx.Host}:{Dx.Port} as {config.NodeCall}.");
        }

        AppsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Stops the chat room and the internet services. The DX feed holds a TCP
    /// connection of its own, so it is closed rather than left reconnecting
    /// into a node that is restarting.
    /// </summary>
    private async Task StopAppsAsync(NodeCommandServer? commands)
    {
        if (Dx is not null)
        {
            var dx = Dx;
            Dx = null;
            await dx.DisposeAsync().ConfigureAwait(false);
        }

        Weather = null;
        Propagation = null;
        Chat = null;
        ChatState = "No chat room is configured.";
        ChatStatus = "not configured";

        if (commands is not null)
        {
            commands.Chat = null;
            commands.Weather = null;
            commands.Propagation = null;
            commands.Dx = null;
        }

        AppsChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Starts the four optional network services. Each is off unless its switch
    /// is on, and each failure is logged and survived: a busy SNMP port must not
    /// take the node off the air.
    /// </summary>
    private async Task StartNetServicesAsync(NodeCommandServer commands)
    {
        await StopNetServicesAsync().ConfigureAwait(false);

        // Safe mode: nothing that listens on a network. The reason is said out
        // loud, with the way back, so the node does not look half-broken.
        if (SafeMode)
        {
            Log(DiagnosticSeverity.Warning,
                "Safe mode: the last run did not stop cleanly, so the telnet console, SNMP agent, " +
                "status page, APRS-IS and node map are off for this run. Reload the configuration " +
                "to start them again.");
            return;
        }

        StartTelnetConsole(commands);
        StartAprsGateway();
        StartNodeMap();
        StartSnmp();
        StartWebStatus();
    }

    /// <summary>Turns a configured bind address into the one the listeners use.</summary>
    private static IPAddress NetBind(string text) => text.Trim().ToLowerInvariant() switch
    {
        "" or "loopback" or "localhost" => IPAddress.Loopback,
        "any" or "0.0.0.0" or "*" => IPAddress.Any,
        _ => IPAddress.TryParse(text.Trim(), out var address) ? address : IPAddress.Loopback,
    };

    /// <summary>
    /// Says, at startup and in the health feed, which listeners are reachable
    /// from outside this computer. A listener on loopback is the sysop's own
    /// machine and needs no line.
    /// </summary>
    private void WarnIfExposed(string name, IPAddress bind, int port, string detail)
    {
        string? warning = ListenerExposure.Warning(name, bind, port, detail);
        if (warning is not null) Log(DiagnosticSeverity.Warning, warning);
    }

    private void StartTelnetConsole(NodeCommandServer commands)
    {
        QspacketConfig config = _config();
        if (!config.TelnetEnabled) return;

        if (config.TelnetPort <= 0)
        {
            Log(DiagnosticSeverity.Warning,
                "Telnet console is switched on but TELNETPORT is 0, so no listener was opened.");
            return;
        }

        IPAddress bind = NetBind(config.TelnetBind);

        try
        {
            _telnetConsole = new TelnetServer(
                new NodeTelnetConsole(commands), bind, config.TelnetPort,
                log: message => Log(DiagnosticSeverity.Info, message));

            _telnetConsole.Start();

            Log(DiagnosticSeverity.Info,
                $"Telnet console open on {bind}:{_telnetConsole.Port}; callers log in with a callsign, " +
                "and sysop commands still need PASSWORD.");

            // A console caller is not licence-checked: there is no AX.25 port to
            // check against. On loopback that is the sysop's own machine; on any
            // other address it is an open door, and the log has to say so.
            WarnIfExposed("Telnet console", bind, _telnetConsole.Port,
                "Callers are not licence-checked and can read the node's tables. " +
                "Only sysop commands need PASSWORD.");
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            _telnetConsole = null;
            Log(DiagnosticSeverity.Error,
                $"Telnet console could not start on {config.TelnetBind}:{config.TelnetPort}: {ex.Message}");
        }
    }

    private void StartAprsGateway()
    {
        QspacketConfig config = _config();
        if (!config.AprsIsGateEnabled || Ports is null) return;

        string call = config.NodeCall.Trim().ToUpperInvariant();

        if (call.Length == 0)
        {
            Log(DiagnosticSeverity.Warning,
                "APRS-IS is switched on but this node has no callsign, so the gateway did not start.");
            return;
        }

        _aprsIs = new AprsIsClient(
            config.AprsIsHost, config.AprsIsPort, call,
            AprsPasscode.Of(call), config.AprsIsFilter,
            log: message => Log(DiagnosticSeverity.Info, $"APRS-IS: {message}"));

        var ports = Ports;
        _aprsBridge = new AprsBridge(
            () => _config().AprsRfPort,
            port => ports.IsPortRunning(port),
            (port, bytes, token) => ports.SendAsync(port, bytes, token),
            (line, token) => _aprsIs!.SendAsync(line, token),
            call,
            message => Log(DiagnosticSeverity.Info, message));

        _aprsIs.PacketReceived += line =>
        {
            RecordAprsPosition(line);
            _ = _aprsBridge!.OnInternetLineAsync(line);
        };
        ports.FrameReceived += OnAprsFrame;

        _aprsIs.Start();

        Log(DiagnosticSeverity.Info, config.AprsRfPort > 0
            ? $"APRS-IS gateway: {call} gating port {config.AprsRfPort} to " +
              $"{config.AprsIsHost}:{config.AprsIsPort}"
            : $"APRS-IS gateway: {call} connecting to {config.AprsIsHost}:{config.AprsIsPort}, " +
              "but no APRSISRFPORT is set, so nothing will be transmitted.");
    }

    /// <summary>
    /// Keeps a position for the map when a gated line carries one. A line this
    /// code does not understand is ignored, because a wrong point is worse than
    /// no point.
    /// </summary>
    private void RecordAprsPosition(string line)
    {
        if (!AprsPacket.TryParse(line, out AprsPacket packet)) return;

        AprsPositions.Record(packet, DateTimeOffset.UtcNow);
    }

    private void OnAprsFrame(object? sender, PortFrameEventArgs e)
    {
        if (_aprsBridge is null) return;

        if (!Ax25Frame.TryParse(
                e.Frame, Ax25ParseOptions.Lenient, out var frame))
            return;

        AprsPositions.Record(AprsPacket.FromAx25(frame), DateTimeOffset.UtcNow);

        _ = _aprsBridge.OnRadioFrameAsync(e.PortNum, frame);
    }

    private void StartNodeMap()
    {
        QspacketConfig config = _config();
        if (!config.NodeMapEnabled) return;

        string call = config.NodeCall.Trim().ToUpperInvariant();
        string locator = config.Locator.Trim().ToUpperInvariant();

        if (call.Length == 0 || locator.Length == 0)
        {
            Log(DiagnosticSeverity.Warning,
                "Node map registration is on but needs NODECALL and LOCATOR; it was not started.");
            return;
        }

        INodeMapTransport transport = _options.NodeMapTransport?.Invoke(config)
            ?? new UdpNodeMapTransport(config.NodeMapServer, config.NodeMapPort);

        _nodeMap = new NodeMapReporter(
            transport,
            () => new NodeMapReport
            {
                NodeCall = call,
                Locator = locator,
                Comment = _config().MapComment.Trim(),
            },
            TimeSpan.FromMinutes(Math.Max(1, config.NodeMapIntervalMinutes)),
            startupDelay: _options.NodeMapStartupDelay,
            log: message => Log(DiagnosticSeverity.Info, $"Node map: {message}"));

        try
        {
            _nodeMap.Start();

            Log(DiagnosticSeverity.Info,
                $"Node map: reporting {call} at {locator} to " +
                $"{config.NodeMapServer}:{config.NodeMapPort} every " +
                $"{config.NodeMapIntervalMinutes} minute(s).");
        }
        catch (InvalidOperationException ex)
        {
            _nodeMap = null;
            Log(DiagnosticSeverity.Error, $"Node map registration could not start: {ex.Message}");
        }
    }

    private void StartSnmp()
    {
        QspacketConfig config = _config();
        if (!config.SnmpEnabled) return;

        IPAddress bind = NetBind(config.SnmpBind);

        try
        {
            _snmp = new SnmpAgent(
                () => new SnmpSnapshot(
                    _config().NodeCall.Trim().ToUpperInvariant(),
                    _config().NodeAlias.Trim().ToUpperInvariant(),
                    $"QSPacket node {_config().NodeCall.Trim().ToUpperInvariant()}",
                    "",
                    _config().Locator.Trim().ToUpperInvariant(),
                    // sysUpTime is time since the agent's host was initialised;
                    // the machine's tick count is the honest available value.
                    TimeSpan.FromMilliseconds(Environment.TickCount64),
                    _runtime.Ports.Select(port => new SnmpPort(
                        port.PortNum, port.Id, port.IsActive,
                        (ulong)Math.Max(0, port.BytesRx), (ulong)Math.Max(0, port.BytesTx),
                        (ulong)Math.Max(0, port.FramesRx), (ulong)Math.Max(0, port.FramesTx))).ToList()),
                bind, config.SnmpPort, config.SnmpCommunity,
                message => Log(DiagnosticSeverity.Info, $"SNMP: {message}"));

            _snmp.Start();

            Log(DiagnosticSeverity.Info,
                $"SNMP agent on {bind}:{_snmp.Port}, read-only, community protected.");

            WarnIfExposed("SNMP agent", bind, _snmp.Port,
                "It is read-only, but anyone who can reach it and knows the community can read " +
                "the node's counters and identity.");
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            _snmp = null;
            Log(DiagnosticSeverity.Error,
                $"SNMP agent could not start on {config.SnmpBind}:{config.SnmpPort}: {ex.Message}");
        }
    }

    private void StartWebStatus()
    {
        QspacketConfig config = _config();
        if (config.WebStatusPort <= 0) return;

        IPAddress bind = NetBind(config.WebStatusBind);

        try
        {
            _webStatus = new WebStatusServer(
                bind, config.WebStatusPort,
                () => BuildWebSnapshot(),
                config.WebStatusToken,
                log: message => Log(DiagnosticSeverity.Info, $"Status page: {message}"));

            _webStatus.Start();

            Log(DiagnosticSeverity.Info,
                $"Status page on {bind}:{_webStatus.Port}, read-only. " +
                (_webStatus.RequiresToken
                    ? "A token is needed to read it."
                    : "Loopback only, so this computer can read it."));

            WarnIfExposed("Status page", bind, _webStatus.Port,
                "It names the ports and the stations heard. A token is needed to read it.");
        }
        catch (Exception ex)
            when (ex is InvalidOperationException or SocketException or ArgumentException)
        {
            _webStatus = null;
            Log(DiagnosticSeverity.Error,
                $"Status page could not start on {config.WebStatusBind}:{config.WebStatusPort}: " +
                ex.Message);
        }
    }

    /// <summary>
    /// What the status page shows. Counts and state only, gathered here rather
    /// than handing the page the node, so the page cannot reach a message, a
    /// password or a user note even by mistake.
    /// </summary>
    private WebStatusSnapshot BuildWebSnapshot()
    {
        QspacketConfig config = _config();
        DateTimeOffset now = DateTimeOffset.UtcNow;

        StatisticsDay? today = Statistics?.Days
            .FirstOrDefault(day => day.Date == StatisticsStore.DateKey(now));

        var ports = _runtime.Ports
            .OrderBy(port => port.PortNum)
            .Select(port => new WebStatusPort(
                port.PortNum,
                OneLine(port.Id, "port " + port.PortNum),
                port.IsActive,
                port.IsActive ? "up" : OneLine(port.StatusMessage, "down"),
                port.FramesTx,
                port.FramesRx,
                port.FramesBad))
            .ToList();

        var heard = _runtime.Mheard.Entries
            .OrderByDescending(entry => entry.LastHeard)
            .Take(20)
            .Select(entry => new WebStatusHeard(
                OneLine(entry.Call, "unknown"), entry.Port, Age(entry.LastHeard, now)))
            .ToList();

        return new WebStatusSnapshot(
            OneLine(config.NodeCall.Trim().ToUpperInvariant(), "no callsign"),
            config.NodeAlias.Trim().ToUpperInvariant(),
            config.Locator.Trim().ToUpperInvariant(),
            Duration(now - _runtime.Stats.StartedAt),
            ports,
            heard,
            Mailbox?.MessageCount ?? 0,
            Mailbox?.Store?.PendingForward.Count ?? 0,
            StatisticsStore.DateKey(now),
            today?.FramesTx ?? 0,
            today?.FramesRx ?? 0,
            today?.StationsSeen ?? 0,
            today?.ConnectsAccepted ?? 0,
            today?.ConnectsRefused ?? 0,
            (today?.MessagesLeft ?? 0) + (today?.MessagesSent ?? 0),
            today?.ForwardsOk ?? 0,
            today?.ForwardsFailed ?? 0);
    }

    /// <summary>A length of time a person reads: "3 d 4 h", "12 min", "8 s".</summary>
    private static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;

        if (span.TotalDays >= 1) return $"{(int)span.TotalDays} d {span.Hours} h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours} h {span.Minutes} min";
        if (span.TotalMinutes >= 1) return $"{(int)span.TotalMinutes} min";
        return $"{(int)span.TotalSeconds} s";
    }

    /// <summary>"just now", "5 min ago", "3 h ago", "2 d ago".</summary>
    private static string Age(DateTimeOffset when, DateTimeOffset now)
    {
        TimeSpan span = now - when;

        if (span < TimeSpan.FromMinutes(1)) return "just now";
        if (span < TimeSpan.FromHours(1)) return $"{(int)span.TotalMinutes} min ago";
        if (span < TimeSpan.FromDays(1)) return $"{(int)span.TotalHours} h ago";
        return $"{(int)span.TotalDays} d ago";
    }

    /// <summary>Text a stranger may read: one line, never blank.</summary>
    private static string OneLine(string? text, string fallback)
    {
        string value = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return value.Length == 0 ? fallback : value;
    }

    private async Task StopNetServicesAsync()
    {
        if (_aprsBridge is not null)
        {
            if (Ports is not null) Ports.FrameReceived -= OnAprsFrame;
            _aprsBridge = null;
        }

        if (_aprsIs is not null)
        {
            var client = _aprsIs;
            _aprsIs = null;
            try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* logged by the client */ }
        }

        if (_telnetConsole is not null)
        {
            var console = _telnetConsole;
            _telnetConsole = null;
            try { await console.DisposeAsync().ConfigureAwait(false); } catch { /* sessions log their own ending */ }
        }

        if (_nodeMap is not null)
        {
            var map = _nodeMap;
            _nodeMap = null;
            try { await map.DisposeAsync().ConfigureAwait(false); } catch { /* stopped already */ }
        }

        if (_snmp is not null)
        {
            var agent = _snmp;
            _snmp = null;
            try { await agent.DisposeAsync().ConfigureAwait(false); } catch { /* stopped already */ }
        }

        if (_webStatus is not null)
        {
            var page = _webStatus;
            _webStatus = null;
            try { await page.DisposeAsync().ConfigureAwait(false); } catch { /* stopped already */ }
        }
    }

    /// <summary>Stops the session layer, routing and every port.</summary>
    public async Task StopAsync()
    {
        await StopSessionsAsync().ConfigureAwait(false);
        await StopRoutingAsync().ConfigureAwait(false);

        if (Ports is not null)
        {
            var ports = Ports;
            Ports = null;
            await ports.DisposeAsync().ConfigureAwait(false);
        }

        // The internet client serves the applications that just stopped, so it
        // goes with them rather than with the ports.
        if (_http is not null)
        {
            _http.Dispose();
            _http = null;
        }

        // The assistant's client goes with the assistant that used it.
        if (_llmHttp is not null)
        {
            _llmHttp.Dispose();
            _llmHttp = null;
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    /// <summary>
    /// Everything the host says while it runs, with a time and a severity, so a
    /// fault is still findable after the console has scrolled past it.
    /// </summary>
    public RuntimeEventLog Events { get; } = new();

    private void Log(DiagnosticSeverity severity, string message)
    {
        Events.Add(new RuntimeEvent(DateTimeOffset.UtcNow, severity, "Node", message));
        Logged?.Invoke(this, new NodeHostLogEventArgs(severity, message));
    }
}

/// <summary>One line from the node host, with how serious it is.</summary>
public sealed record NodeHostLogEventArgs(DiagnosticSeverity Severity, string Message);

/// <summary>
/// What the node host needs from the application that owns it: who may connect,
/// where the configuration is saved, and how to greet a station.
/// <para>
/// Every member is optional. A host with no options runs the node with no
/// licence checking and no way to save, which is what a test or a headless node
/// wants.
/// </para>
/// </summary>
public sealed record NodeHostOptions
{
    /// <summary>
    /// The access policy, or null for no licence checking. Asked each time the
    /// session layer starts, so a database reload is picked up.
    /// </summary>
    public Func<AccessPolicy?>? Policy { get; init; }

    /// <summary>Writes the configuration after a station changes it.</summary>
    public Func<Task>? SaveConfig { get; init; }

    /// <summary>The node's INFO page.</summary>
    public Func<string?>? InfoText { get; init; }

    /// <summary>Looks a callsign up in the licence database.</summary>
    public Func<string, LicenseLookupResult?>? LicenseLookup { get; init; }

    /// <summary>Checks a callsign against a port before a command runs.</summary>
    public Func<string, PortConfig, AccessDecision>? AccessCheck { get; init; }

    /// <summary>
    /// An assistant the caller already built, or null when the host builds
    /// its own from the configuration. Kept for a caller that hands in a
    /// service of its own; the host does not own or stop it.
    /// </summary>
    public Func<LlmCommandService?>? Llm { get; init; }

    /// <summary>
    /// Runs a command the assistant resolved, for the assistant the host
    /// builds. Null runs nothing, so the assistant can only answer, never
    /// act. The desktop passes its own command processor here.
    /// </summary>
    public Func<string, string?>? AssistantExecute { get; init; }

    /// <summary>
    /// Told when the assistant the host built starts or stops, so the
    /// caller can point its own command surface at the same service. Null
    /// when the caller does not need it.
    /// </summary>
    public Action<LlmCommandService?>? AssistantChanged { get; init; }

    /// <summary>
    /// Where the program sits, for the models folder beside the
    /// executable. Null uses the running program's own folder.
    /// </summary>
    public string? AssistantBaseDirectory { get; init; }

    /// <summary>
    /// Where the configuration sits, for the models folder beside it.
    /// Null searches no second folder.
    /// </summary>
    public string? AssistantDataDirectory { get; init; }

    /// <summary>
    /// Called once per attached port, so the application can register the
    /// callsigns its applications answer on.
    /// </summary>
    public Action<int>? PortAttached { get; init; }

    /// <summary>
    /// Awaited after the mailbox exists and before any port is attached. The
    /// application starts the chat room and the internet services here, so a
    /// station connecting immediately finds them ready.
    /// </summary>
    public Func<Task>? OnSessionsCreated { get; init; }

    /// <summary>
    /// The mailbox and Winlink gateway, or null for a node with no mailbox.
    /// It starts before any port is attached, so a station dialling the BBS
    /// call gets an answer as soon as the port is live.
    /// </summary>
    public MailboxHostOptions? Mailbox { get; init; }

    /// <summary>
    /// How node map reports are sent, or null for the UDP transport to the
    /// configured server. A hook exists so a test can capture a report
    /// without the network.
    /// </summary>
    public Func<QspacketConfig, INodeMapTransport>? NodeMapTransport { get; init; }

    /// <summary>
    /// Delay before the first node map report, or null for the reporter's own
    /// two minutes. A hook exists so a test does not wait two minutes.
    /// </summary>
    public TimeSpan? NodeMapStartupDelay { get; init; }

    /// <summary>
    /// Opts the node into scheduled BBS forwarding, with the interval it
    /// should use. Null, the default, means no timer: the mailbox alone does
    /// not start one, because the interval is a node policy, not a mailbox
    /// fact. The desktop passes an interval provider; a test passes its own.
    /// </summary>
    public Func<TimeSpan?>? ForwardInterval { get; init; }

    /// <summary>
    /// Where the node keeps what it remembers about each forwarding peer:
    /// the failures that drive the backoff, the sysop's hold, and a message's
    /// priority. Null keeps it all in memory, for a test or a node that does
    /// not care to remember. The desktop points it at a file beside the config,
    /// because a restart that forgets a dead peer retries it for ever.
    /// </summary>
    public string? ForwardStatePath { get; init; }

    /// <summary>
    /// Where the daily statistics live. The host writes the connects and the
    /// refusals because it is the one place every session passes, so the file
    /// keeps counting on a headless node with no window open. Null keeps the
    /// records in memory only.
    /// </summary>
    public string? StatisticsPath { get; init; }

    /// <summary>How many days the statistics file keeps. Zero keeps today only.</summary>
    public Func<int>? StatisticsRetention { get; init; }

    /// <summary>
    /// The HF gateway options, or null for an external modem only. The
    /// desktop passes its soundcard here; a headless node with no soundcard
    /// keeps ARDOPMODEM=EXTERNAL.
    /// </summary>
    public HfGatewayOptions? HfGateway { get; init; }
}
