using System.Threading.Channels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;

namespace QSPacket.Core.Ports;

public sealed class PortManager : IAsyncDisposable
{
    private readonly NodeRuntime _runtime;
    private readonly Func<PortConfig, IPortTransport> _transportFactory;
    private readonly Dictionary<int, ManagedPort> _ports = [];
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly string? _direWolfPath;

    private readonly Dictionary<int, int> _restarts = [];

    // A restart that is waiting for RestartDelay, one entry per port. The lock
    // is small on purpose: the fault handler runs on a receive-loop thread and
    // the manual restart runs while the gate is held.
    private readonly Dictionary<int, PendingRestart> _pending = [];
    private readonly object _pendingGate = new();

    // The settings last used for a port, kept so a port that is down can still
    // be reopened by hand without a copy of the configuration.
    private readonly Dictionary<int, PortConfig> _configs = [];

    private bool _disposed;

    public PortManager(NodeRuntime runtime, Func<PortConfig, IPortTransport>? transportFactory = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _transportFactory = transportFactory ?? (cfg => CreateTransport(cfg, ""));
    }

    public PortManager(NodeRuntime runtime, string direWolfPath, Func<PortConfig, IPortTransport>? transportFactory = null)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _direWolfPath = direWolfPath ?? "";
        _transportFactory = transportFactory ??
            (cfg => CreateTransport(cfg, _direWolfPath, _runtime.Identity.NodeCall));
    }

    public TimeSpan RestartDelay { get; set; } = TimeSpan.FromSeconds(10);
    public event EventHandler<PortStateChangedEventArgs>? PortStateChanged;
    public event EventHandler<PortFrameEventArgs>? FrameReceived;

    /// <summary>
    /// A frame that has been handed to a port's transport.
    /// <para>
    /// Raised for every transmit, whichever part of the node asked for it — a
    /// session, a NET/ROM broadcast, a beacon — so a monitor subscribing here
    /// sees the whole of the node's output rather than one layer's.
    /// </para>
    /// </summary>
    public event EventHandler<PortFrameEventArgs>? FrameSent;

    /// <summary>
    /// Builds the transport one port would use, without starting it.
    /// <para>
    /// The node uses this for its own ports; the Setup window uses it to prove a
    /// port's settings by opening them and closing them again, which is the only
    /// honest test of a serial path or a soundcard modem.
    /// </para>
    /// </summary>
    public static IPortTransport CreateTransport(
        PortConfig config, string? direWolfPath, string nodeCall = "")
    {
        var parameters = new ModemParameters
        {
            TxDelayMs = config.TxDelay ?? 300,
            Persist = config.Persist ?? 63,
            SlotTimeMs = config.SlotTime ?? 100,
            TxTailMs = config.TxTail ?? 50,
            FullDuplex = config.FullDuplex ?? false,
        };

        if (string.Equals(config.Type, "SOUNDCARD", StringComparison.OrdinalIgnoreCase))
        {
            // A packaged install carries its own copy; a configured path still
            // wins, because that is the sysop's decision.
            string binaryPath = DireWolfLocator.Resolve(direWolfPath);
            if (binaryPath.Length == 0)
                throw new InvalidOperationException($"Port {config.PortNum} ({config.Id}) is a soundcard port but no Dire Wolf path is configured.");

            string configDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "QSPacket");
            string configFile = Path.Combine(configDir, $"direwolf-{config.PortNum}.conf");
            int kissPort = config.TcpPort ?? DireWolfProcess.DefaultKissPort;

            return new DireWolfProcess(binaryPath, configFile, kissPort, parameters,
                config.AudioDevice, config.ModemSpeed,
                config.PttMethod, config.PttGpioPin, config.PttPort, config.Fx25Tx, config.Il2pTx);
        }

        if (string.Equals(config.Type, "INTERNAL", StringComparison.OrdinalIgnoreCase))
            return new LoopbackTransport();

        if (PortTypes.IsUdpLink(config.Type))
        {
            if (config.IpAddr.Length == 0)
                throw new InvalidOperationException(
                    $"Port {config.PortNum} ({config.Id}) is TYPE={config.Type} but has no IPADDR. " +
                    "Set IPADDR to the peer node's address, or remove the port.");

            if (config.UdpPort is not > 0)
            {
                throw new InvalidOperationException(
                    config.Type.Equals("AXIP", StringComparison.OrdinalIgnoreCase)
                        ? $"Port {config.PortNum} ({config.Id}) is TYPE=AXIP but has no UDPPORT. " +
                          "AXIP over IP protocol 93 is not supported; use TYPE=AXUDP with the " +
                          "UDP port both ends listen on (10093 is the usual one)."
                        : $"Port {config.PortNum} ({config.Id}) is TYPE={config.Type} but has no UDPPORT. " +
                          "AXUDP listens on and dials the same UDP port at each end; 10093 is the usual one.");
            }

            // Two nodes on one computer cannot both bind the same UDP port, so
            // IPADDR may carry the peer's port: IPADDR=127.0.0.1:10094 with
            // UDPPORT=10093 binds our port and dials theirs. Without a port in
            // IPADDR both ends use UDPPORT, which is what the internet wants.
            string peerHost = config.IpAddr;
            int peerPort = config.UdpPort.Value;
            int colon = peerHost.LastIndexOf(':');

            if (colon > 0 &&
                int.TryParse(peerHost[(colon + 1)..], out int splitPort) &&
                splitPort is > 0 and <= 65535)
            {
                peerHost = peerHost[..colon];
                peerPort = splitPort;
            }

            return new AxudpTransport(peerHost, peerPort, config.UdpPort);
        }

        if (config.Type.Equals("VARA", StringComparison.OrdinalIgnoreCase))
        {
            // One point-to-point HF channel on a VARA-compatible modem. The
            // control socket is TCPPORT and the data socket VARADATAPORT; its
            // 8100 broadcast KISS port is deliberately not used here.
            if (config.TcpPort is not > 0)
                throw new InvalidOperationException(
                    $"Port {config.PortNum} ({config.Id}) is TYPE=VARA but has no TCPPORT. " +
                    "Set it to the modem's control port: 8300 for Mercury, 8310 for Data2G.");

            if (config.VaraDataPort is not > 0)
                throw new InvalidOperationException(
                    $"Port {config.PortNum} ({config.Id}) is TYPE=VARA but has no VARADATAPORT. " +
                    "It is the control port plus one: 8301 or 8311.");

            if (nodeCall.Trim().Length == 0)
                throw new InvalidOperationException(
                    $"Port {config.PortNum} ({config.Id}) is TYPE=VARA but the node has no callsign, " +
                    "which the modem needs as MYCALL.");

            string modemHost = config.IpAddr.Length > 0 ? config.IpAddr : "127.0.0.1";

            return new VaraTunnelTransport(
                modemHost, config.TcpPort.Value, config.VaraDataPort.Value,
                config.VaraProgram, nodeCall, parameters);
        }

        if (config.TcpPort is > 0)
        {
            string host = config.IpAddr.Length > 0 ? config.IpAddr : "127.0.0.1";
            return new KissTcpTransport(host, config.TcpPort.Value, parameters);
        }

        if (config.ComPort.Length > 0)
            return new KissSerialTransport(config.ComPort, config.BaudRate ?? 9600, parameters);

        throw new InvalidOperationException(
            $"Port {config.PortNum} ({config.Id}) has no COMPORT, TCPPORT, UDPPORT or TYPE=INTERNAL. " +
            "Nothing can be opened until one of those is set.");
    }

    /// <summary>
    /// Opens every port described by the configuration. Ports that fail are
    /// reported and left down; the others still come up, because one bad TNC
    /// should not stop the node.
    /// </summary>
    public async Task OpenAllAsync(IEnumerable<PortConfig> ports, CancellationToken cancellationToken = default)
    {
        foreach (var config in ports.OrderBy(p => p.PortNum))
        {
            try
            {
                await OpenPortAsync(config, cancellationToken);
            }
            catch (Exception ex)
            {
                // Already published as port state by OpenPortAsync; keep going.
                _ = ex;
            }
        }
    }

    /// <summary>
    /// Opens one port. On failure the port is marked down with the reason and
    /// the exception is rethrown so the caller can log it.
    /// </summary>
    public async Task OpenPortAsync(PortConfig config, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await OpenPortLockedAsync(config, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Opens a port while the caller holds <c>_gate</c>. Every open goes through
    /// here, so there is one place where a transport is made.
    /// </summary>
    private async Task OpenPortLockedAsync(PortConfig config, CancellationToken cancellationToken)
    {
        _configs[config.PortNum] = config;

        if (_ports.TryGetValue(config.PortNum, out var existing))
        {
            if (existing.IsRunning) return;
            await existing.DisposeAsync();
            _ports.Remove(config.PortNum);
        }

        IPortTransport transport;
        try
        {
            transport = _transportFactory(config);
        }
        catch (Exception ex)
        {
            // Making the transport failed: the modem program or the peer named
            // in the config is the link that did not answer.
            Fail(config.PortNum, ex.Message, PortFailureStage.Transport);
            throw;
        }

        var managed = new ManagedPort(config, transport, this);
        _ports[config.PortNum] = managed;

        try
        {
            await transport.OpenAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Opening it failed. A serial port has a COM port behind the link,
            // so the device is the honest place to point; a TCP or Dire Wolf
            // link has no separate device and fails on the link itself.
            PortFailureStage stage = config.ComPort.Trim().Length > 0
                ? PortFailureStage.Device
                : PortFailureStage.Transport;

            Fail(config.PortNum, ex.Message, stage);
            await managed.DisposeAsync();
            _ports.Remove(config.PortNum);
            throw;
        }

        managed.Start();
        Succeed(config.PortNum);

        // Nudge the modem's timing settings; a modem that rejects them is
        // still usable, so this does not fail the port.
        if (transport is KissTcpTransport tcp) await tcp.ApplyParametersAsync(cancellationToken);
        else if (transport is KissSerialTransport serial) await serial.ApplyParametersAsync(cancellationToken);
    }

    /// <summary>Closes one port.</summary>
    public async Task ClosePortAsync(int portNum)
    {
        await _gate.WaitAsync();
        try
        {
            await ClosePortLockedAsync(portNum, "Closed by operator");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Closes a port while the caller holds <c>_gate</c>. A close that the
    /// sysop asked for stops any restart that was waiting, so a port does not
    /// come back up behind them.
    /// </summary>
    private async Task ClosePortLockedAsync(int portNum, string reason)
    {
        CancelPendingRestart(portNum);

        if (!_ports.TryGetValue(portNum, out var managed)) return;

        await managed.DisposeAsync();
        _ports.Remove(portNum);

        _runtime.SetPortState(portNum, active: false, reason: reason);
        PortStateChanged?.Invoke(this, new PortStateChangedEventArgs
        {
            PortNum = portNum,
            IsActive = false,
            Message = reason,
        });
    }

    /// <summary>
    /// Closes and reopens one port. This is the only way a running port is
    /// restarted: it holds <c>_gate</c> for the whole close and open, and it
    /// cancels a restart that was waiting, so a manual restart and an automatic
    /// one can never open the same port twice.
    /// </summary>
    public async Task RestartPortAsync(int portNum, string reason, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_disposed) return;

            CancelPendingRestart(portNum);

            if (!_configs.TryGetValue(portNum, out var config))
                throw new InvalidOperationException($"Port {portNum} has no settings to reopen it with.");

            await ReopenLockedAsync(portNum, config, reason, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Closes then opens a port while the caller holds <c>_gate</c>.</summary>
    private async Task ReopenLockedAsync(
        int portNum, PortConfig config, string reason, CancellationToken cancellationToken)
    {
        await ClosePortLockedAsync(portNum, reason);
        await OpenPortLockedAsync(config, cancellationToken);
    }

    /// <summary>Closes every port.</summary>
    public async Task CloseAllAsync()
    {
        await _gate.WaitAsync();
        try
        {
            foreach (var managed in _ports.Values)
                await managed.DisposeAsync();

            _ports.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// What the VARA channel on a port is doing, in words. Empty when the port
    /// is not a VARA channel or is not open.
    /// </summary>
    public string VaraStateText(int portNum) =>
        _ports.TryGetValue(portNum, out var managed) &&
        managed.Transport is VaraTunnelTransport channel
            ? channel.StatusText
            : "";

    /// <summary>The state behind an outbound choice, for the command path.</summary>
    public VaraChannelStatus VaraStatus(int portNum) =>
        _ports.TryGetValue(portNum, out var managed) &&
        managed.Transport is VaraTunnelTransport channel
            ? channel.Status
            : VaraChannelStatus.Down;

    /// <summary>
    /// A channel's state changed: say so on the port row and to the window.
    /// Listening, busy and faulted are the channel's own news. Down is the port
    /// stopping, which the port reports itself.
    /// </summary>
    internal void OnVaraStateChanged(PortConfig config, VaraTunnelTransport channel)
    {
        // Down is the port stopping, which the port reports itself. Everything
        // else, faulted included, is the channel own news.
        if (channel.Status == VaraChannelStatus.Down) return;

        string text = channel.StatusText;

        _runtime.SetPortMessage(config.PortNum, text);

        PortStateChanged?.Invoke(this, new PortStateChangedEventArgs
        {
            PortNum = config.PortNum,
            IsActive = true,
            Message = text,
        });
    }

    /// <summary>
    /// Dire Wolf's last audio level for a soundcard port, or null when the port
    /// is not a soundcard port or Dire Wolf has not reported yet.
    /// </summary>
    public int? AudioLevel(int portNum) =>
        _ports.TryGetValue(portNum, out var managed) && managed.Transport is DireWolfProcess wolf
            ? wolf.AudioLevel
            : null;

    /// <summary>True when the port's transport is open and receiving.</summary>
    public bool IsPortRunning(int portNum) =>
        _ports.TryGetValue(portNum, out var managed) && managed.IsRunning;

    /// <summary>
    /// Opens an independent receive subscription for the session layer or a monitor.
    /// Dispose the returned subscription when finished; the manager retains ownership
    /// of the underlying transport.
    /// <para>
    /// Returns null when the port is not open. The session layer must not
    /// attach to a transport that is not running, or a port that failed to
    /// open would still appear to accept connections.
    /// </para>
    /// </summary>
    public IPortTransport? GetTransport(int portNum) =>
        _ports.TryGetValue(portNum, out var managed) && managed.IsRunning
            ? managed.Subscribe()
            : null;

    /// <summary>Sends a frame out of a port.</summary>
    public async Task SendAsync(int portNum, ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        if (!_ports.TryGetValue(portNum, out var managed))
            throw new InvalidOperationException($"Port {portNum} is not open.");

        await managed.SendAsync(frame, cancellationToken);
    }

    /// <summary>Frames received on a port that could not be used.</summary>
    public long BadFrameCount(int portNum) =>
        _ports.TryGetValue(portNum, out var managed) ? managed.BadFrames : 0;

    // ------------------------------------------------------------- state updates

    internal void RecordReceived(int portNum, int length) =>
        _runtime.RecordPortTraffic(portNum, transmitted: false, bytes: length);

    internal void RecordSent(int portNum, int length) =>
        _runtime.RecordPortTraffic(portNum, transmitted: true, bytes: length);

    internal void RecordBadFrame(int portNum) =>
        _runtime.RecordPortTraffic(portNum, transmitted: false, bytes: 0, bad: true);

    internal void RaiseFrameReceivedForTest(int portNum, byte[] frame) =>
        RaiseFrameReceived(portNum, frame);

    internal void RaiseFrameReceived(int portNum, byte[] frame) =>
        FrameReceived?.Invoke(this, new PortFrameEventArgs { PortNum = portNum, Frame = frame });

    internal void RaiseFrameSent(int portNum, byte[] frame) =>
        FrameSent?.Invoke(this, new PortFrameEventArgs { PortNum = portNum, Frame = frame });

    /// <summary>
    /// Called by a managed port when its transport faults. Marks the port down
    /// and schedules a retry when the failure looks recoverable.
    /// </summary>
    /// <summary>
    /// How many times a port has been reopened after a fault since the node
    /// started. A sysop needs this: a modem that restarts once a day is a
    /// nuisance, and one that restarts every minute is a fault to chase.
    /// </summary>
    public int RestartCount(int portNum) =>
        _restarts.TryGetValue(portNum, out int count) ? count : 0;

    internal void OnTransportFaulted(int portNum, string reason, bool retryable)
    {
        if (retryable)
        {
            // The count is part of the reason, so it reaches the port row and
            // the console line without a second message.
            int restarts = RestartCount(portNum) + 1;
            _restarts[portNum] = restarts;

            Fail(portNum, $"{reason} (restart {restarts})");

            if (!_disposed) ScheduleRestart(portNum);
            return;
        }

        Fail(portNum, reason);
    }

    /// <summary>
    /// Sets a restart to run after <see cref="RestartDelay"/>. A second fault on
    /// the same port replaces the first, so one port never has two restarts
    /// waiting.
    /// </summary>
    private void ScheduleRestart(int portNum)
    {
        // The settings are taken now: the port may be gone from the table by
        // the time the restart runs.
        if (!_ports.TryGetValue(portNum, out var managed)) return;
        _configs[portNum] = managed.Config;

        var pending = new PendingRestart();
        PendingRestart? replaced;
        lock (_pendingGate)
        {
            _pending.Remove(portNum, out replaced);
            _pending[portNum] = pending;
        }

        CancelQuietly(replaced);
        _ = RetryLaterAsync(portNum, pending);
    }

    /// <summary>Stops a restart that is waiting, if there is one.</summary>
    private void CancelPendingRestart(int portNum)
    {
        PendingRestart? pending;
        lock (_pendingGate) _pending.Remove(portNum, out pending);
        CancelQuietly(pending);
    }

    private static void CancelQuietly(PendingRestart? pending)
    {
        if (pending is null) return;

        try { pending.Cancel.Cancel(); }
        catch (ObjectDisposedException) { /* already finished */ }
    }

    private async Task RetryLaterAsync(int portNum, PendingRestart pending)
    {
        try
        {
            await Task.Delay(RestartDelay, pending.Cancel.Token);

            if (_disposed) return;

            await _gate.WaitAsync(pending.Cancel.Token);
            try
            {
                // A manual restart may have taken this one's place while it
                // waited for the gate. Then it is that restart's turn.
                bool mine;
                lock (_pendingGate)
                {
                    mine = _pending.TryGetValue(portNum, out var current) && ReferenceEquals(current, pending);
                    if (mine) _pending.Remove(portNum);
                }

                if (!mine || _disposed) return;
                if (!_configs.TryGetValue(portNum, out var config)) return;

                // The same close and open the manual button uses, so a port
                // that came back from a fault is not a second kind of port.
                await ReopenLockedAsync(portNum, config, "Reopened after a fault", pending.Cancel.Token);
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            // A manual restart or a shutdown took over.
        }
        catch (Exception)
        {
            // Already reported as port state; a failed retry is not a new
            // error, so it is not raised again.
        }
        finally
        {
            lock (_pendingGate)
            {
                if (_pending.TryGetValue(portNum, out var still) && ReferenceEquals(still, pending))
                    _pending.Remove(portNum);
            }

            try { pending.Cancel.Dispose(); }
            catch (ObjectDisposedException) { }
        }
    }

    /// <summary>A restart waiting for its delay.</summary>
    private sealed class PendingRestart
    {
        public CancellationTokenSource Cancel { get; } = new();
    }

    private void Succeed(int portNum)
    {
        _runtime.SetPortState(portNum, active: true);
        PortStateChanged?.Invoke(this, new PortStateChangedEventArgs
        {
            PortNum = portNum,
            IsActive = true,
            Message = null,
        });
    }

    private void Fail(int portNum, string reason, PortFailureStage stage = PortFailureStage.None)
    {
        if (_runtime.FindPort(portNum) is { } status) status.FailedStage = stage;

        _runtime.SetPortState(portNum, active: false, reason: reason);
        PortStateChanged?.Invoke(this, new PortStateChangedEventArgs
        {
            PortNum = portNum,
            IsActive = false,
            Message = reason,
        });
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        List<PendingRestart> pending;
        lock (_pendingGate)
        {
            pending = [.. _pending.Values];
            _pending.Clear();
        }

        foreach (var restart in pending) CancelQuietly(restart);

        await CloseAllAsync();
        _gate.Dispose();
    }

    /// <summary>
    /// One open port: its transport, its receive loop, and its counters.
    /// </summary>
    private sealed class ManagedPort : IAsyncDisposable
    {
        private readonly IPortTransport _transport;
        private readonly PortManager _owner;
        private CancellationTokenSource? _cts;
        private Task? _receiveLoop;
        private long _badFrames;
        private readonly object _subscribersGate = new();
        private readonly HashSet<PortSubscription> _subscribers = [];
        private volatile bool _stopped;

        public ManagedPort(PortConfig config, IPortTransport transport, PortManager owner)
        {
            Config = config;
            _transport = transport;
            _owner = owner;

            _transport.FrameError += OnFrameError;
            _transport.Faulted += OnFaulted;

            // A VARA channel has more to say than up or down: listening, busy
            // with a named station, or faulted with a reason.
            if (_transport is VaraTunnelTransport vara)
                vara.StateChanged += (_, _) => _owner.OnVaraStateChanged(Config, vara);
        }

        public PortConfig Config { get; }

        /// <summary>The transport itself, for a caller that needs its own state.</summary>
        public IPortTransport Transport => _transport;

        /// <summary>Creates an independent receive subscription; the manager owns the physical transport.</summary>
        public IPortTransport Subscribe()
        {
            lock (_subscribersGate)
            {
                if (_stopped) throw new ObjectDisposedException(nameof(ManagedPort));
                var subscription = new PortSubscription(this);
                _subscribers.Add(subscription);
                return subscription;
            }
        }

        private void Unsubscribe(PortSubscription subscription)
        {
            lock (_subscribersGate)
            {
                _subscribers.Remove(subscription);
                subscription.Complete();
            }
        }

        private void CompleteSubscriptions(Exception? error = null)
        {
            lock (_subscribersGate)
            {
                _stopped = true;
                foreach (var subscriber in _subscribers) subscriber.Complete(error);
                _subscribers.Clear();
            }
        }

        private void FanOut(byte[] frame)
        {
            lock (_subscribersGate)
                foreach (var subscriber in _subscribers) subscriber.Deliver(frame);
        }

        private sealed class PortSubscription(ManagedPort owner) : IPortTransport
        {
            private readonly Channel<byte[]> _frames = Channel.CreateUnbounded<byte[]>(
                new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
            private int _disposed;
            public string Description => owner._transport.Description;
            public bool IsOpen => Volatile.Read(ref _disposed) == 0 && !owner._stopped && owner._transport.IsOpen;
            public bool ModemStripsFcs => owner._transport.ModemStripsFcs;
            public event EventHandler<FrameErrorEventArgs>? FrameError { add => owner._transport.FrameError += value; remove => owner._transport.FrameError -= value; }
            public event EventHandler<TransportFaultedEventArgs>? Faulted { add => owner._transport.Faulted += value; remove => owner._transport.Faulted -= value; }
            public Task OpenAsync(CancellationToken cancellationToken = default) => throw new InvalidOperationException("The port manager owns this transport.");
            public Task CloseAsync() { DisposeAsync(); return Task.CompletedTask; }
            public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
                return owner.SendAsync(frame, cancellationToken);
            }
            public IAsyncEnumerable<byte[]> ReceiveAsync(CancellationToken cancellationToken = default) => _frames.Reader.ReadAllAsync(cancellationToken);
            public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() => new Ax25TransportAdapter(this);
            public void Deliver(byte[] frame) => _frames.Writer.TryWrite((byte[])frame.Clone());
            public void Complete(Exception? error = null) => _frames.Writer.TryComplete(error);
            public ValueTask DisposeAsync()
            {
                if (Interlocked.Exchange(ref _disposed, 1) == 0) owner.Unsubscribe(this);
                return ValueTask.CompletedTask;
            }
        }

        public bool IsRunning => _receiveLoop is { IsCompleted: false };

        public long BadFrames => Interlocked.Read(ref _badFrames);

        public void Start()
        {
            _cts = new CancellationTokenSource();
            _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
        }

        private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
        {
            try
            {
                await foreach (var frame in _transport.ReceiveAsync(cancellationToken))
                {
                    _owner.RecordReceived(Config.PortNum, frame.Length);
                    FanOut(frame);
                    _owner.RaiseFrameReceived(Config.PortNum, frame);
                }

                // A KISS socket that closes ends the stream without an
                // exception. Silence from here would leave the node deaf and
                // silent about it, so the port is reported and retried, which
                // starts the modem again.
                if (!cancellationToken.IsCancellationRequested)
                {
                    CompleteSubscriptions();
                    _owner.OnTransportFaulted(
                        Config.PortNum, "The modem link closed", retryable: true);
                }
            }
            catch (OperationCanceledException)
            {
                // Normal shutdown.
            }
            catch (Exception ex)
            {
                CompleteSubscriptions(ex);
                _owner.OnTransportFaulted(Config.PortNum, $"Receive loop stopped: {ex.Message}", retryable: true);
            }
            finally
            {
                CompleteSubscriptions();
            }
        }

        /// <summary>
        /// Sends a frame and counts it.
        /// </summary>
        public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
        {
            await _transport.SendAsync(frame, cancellationToken);
            _owner.RecordSent(Config.PortNum, frame.Length);

            // Announced only once the transport has taken it: a monitor must not
            // show a frame as transmitted that never left.
            _owner.RaiseFrameSent(Config.PortNum, frame.ToArray());
        }

        private void OnFrameError(object? sender, FrameErrorEventArgs e)
        {
            // The runtime is updated first, then the fast local counter.
            //
            // A reader polling BadFrameCount can therefore only see a non-zero
            // value once the runtime's FramesBad has also been updated. The
            // other order leaves a window where the two disagree, which is
            // exactly what made this test flaky — the counter said "1 bad
            // frame" while the port still said none.
            _owner.RecordBadFrame(Config.PortNum);
            Interlocked.Increment(ref _badFrames);
        }

        private void OnFaulted(object? sender, TransportFaultedEventArgs e) =>
            _owner.OnTransportFaulted(Config.PortNum, e.Reason, e.IsRetryable);

        public async ValueTask DisposeAsync()
        {
            CompleteSubscriptions();
            _transport.FrameError -= OnFrameError;
            _transport.Faulted -= OnFaulted;

            if (_cts is not null)
            {
                await _cts.CancelAsync();
                if (_receiveLoop is not null)
                {
                    try { await _receiveLoop.WaitAsync(TimeSpan.FromSeconds(5)); }
                    catch { /* shutting down anyway */ }
                }
                _cts.Dispose();
                _cts = null;
            }

            await _transport.DisposeAsync();
        }
    }
}

/// <summary>A port changed state.</summary>
public sealed class PortStateChangedEventArgs : EventArgs
{
    public required int PortNum { get; init; }
    public required bool IsActive { get; init; }

    /// <summary>Why it went down, when it did.</summary>
    public string? Message { get; init; }
}

/// <summary>A frame arrived on a port, in host form.</summary>
public sealed class PortFrameEventArgs : EventArgs
{
    public required int PortNum { get; init; }
    public required byte[] Frame { get; init; }
}
