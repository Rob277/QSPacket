using QSPacket.Core.Config;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;

namespace QSPacket.Core.Node;

/// <summary>
/// Runs the node's link layer: it opens the ports, then starts NET/ROM routing
/// and the beacons on top of them.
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
    private BeaconService? _beacon;

    public NodeHost(NodeRuntime runtime, Func<QspacketConfig> config)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    /// <summary>The open ports, or null when the node is not running.</summary>
    public PortManager? Ports { get; private set; }

    /// <summary>NET/ROM level-3 routing, once the ports are open.</summary>
    public NetRomService? NetRom { get; private set; }

    /// <summary>The periodic beacon sender, or null when it is not running.</summary>
    public BeaconService? Beacons => _beacon;

    public bool IsRunning => Ports is not null;

    /// <summary>Something the operator should see, with how serious it is.</summary>
    public event EventHandler<NodeHostLogEventArgs>? Logged;

    /// <summary>
    /// Forwarded from NET/ROM when a level-4 circuit opens. The window uses it
    /// to greet an inbound station with the node prompt.
    /// </summary>
    public event EventHandler<NetRomCircuitOpenedEventArgs>? CircuitOpened;

    /// <summary>
    /// Opens every configured port and starts routing over them. Safe to call
    /// once; a second call does nothing.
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
        netRom.CircuitOpened += (_, e) => CircuitOpened?.Invoke(this, e);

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

    /// <summary>Stops routing and closes every port.</summary>
    public async Task StopAsync()
    {
        await StopRoutingAsync().ConfigureAwait(false);

        if (Ports is not null)
        {
            var ports = Ports;
            Ports = null;
            await ports.DisposeAsync().ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void Log(DiagnosticSeverity severity, string message) =>
        Logged?.Invoke(this, new NodeHostLogEventArgs(severity, message));
}

/// <summary>One line from the node host, with how serious it is.</summary>
public sealed record NodeHostLogEventArgs(DiagnosticSeverity Severity, string Message);
