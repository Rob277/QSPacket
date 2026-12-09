using QSPacket.Core.Node;

namespace QSPacket.Core.Rms;

/// <summary>
/// The Winlink HF station: answers inbound ARDOP connections with the same B2F
/// exchange the packet and telnet paths use, and places outbound ARDOP calls for
/// the sysop's <c>HFCALL</c>.
/// <para>
/// ARDOP is a modem protocol, not a link layer, so this is not a port in the
/// AX.25 sense. The modem owns the ARQ session; when it reports
/// <c>CONNECTED &lt;call&gt;</c> there is already a reliable byte stream to that
/// station, and <see cref="RmsExchange"/> is handed it exactly as the AX.25
/// session path and the telnet listener do.
/// </para>
/// <para>
/// One ARQ session at a time: HF is half-duplex and the modem serves one link.
/// A second <c>CONNECTED</c> while one is live is logged and ignored, and the
/// gateway queues nothing - Winlink clients retry.
/// </para>
/// <para>
/// The modem is a separate program and may be restarted while the node runs.
/// Losing it ends any session in progress and starts a supervised reconnect
/// with backoff, so the HF station comes back by itself.
/// </para>
/// </summary>
public sealed class ArdopGateway : IAsyncDisposable
{
    /// <summary>A session silent for this long is abandoned.</summary>
    public static readonly TimeSpan DefaultSessionIdle = TimeSpan.FromMinutes(3);

    /// <summary>How long an outbound ARQCALL may take before it is abandoned.</summary>
    public static readonly TimeSpan DefaultConnectTimeout = TimeSpan.FromMinutes(3);

    /// <summary>First wait after losing the modem; doubles up to five minutes.</summary>
    public static readonly TimeSpan DefaultReconnectDelay = TimeSpan.FromSeconds(15);

    private static readonly TimeSpan MaximumReconnectDelay = TimeSpan.FromMinutes(5);

    private readonly RmsService _gateway;
    private readonly string _host;
    private readonly int _commandPort;
    private readonly int _dataPort;
    private readonly int _bandwidth;
    private readonly bool _busyBlock;
    private readonly TimeSpan _sessionIdle;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _reconnectDelay;
    private readonly Action<string>? _log;

    /// <summary>
    /// Counts recoveries and bounded attempts. Dire Wolf has had the same
    /// supervisor on the port side; the HF modem needs it too, because ardopcf
    /// is a separate program that can be restarted under the node.
    /// </summary>
    private readonly ModemWatchdog _watchdog;

    private readonly CancellationTokenSource _cts = new();

    // Session state is read from the command loop, the inbound session task and
    // CallAsync, so every transition is taken under this lock.
    private readonly object _state = new();
    private int _inSession;
    private TaskCompletionSource? _sessionEnd;
    private TaskCompletionSource? _outboundEnd;
    private TaskCompletionSource<string?>? _dial;
    private string? _dialling;
    private string _outboundBandwidth = "";

    private ArdopTnc? _tnc;
    private Task? _supervisor;
    private bool _disposed;

    public ArdopGateway(
        RmsService gateway,
        string callsign,
        string host,
        int commandPort,
        int dataPort,
        int bandwidth,
        bool busyBlock,
        Action<string>? log = null,
        TimeSpan? sessionIdle = null,
        TimeSpan? connectTimeout = null,
        TimeSpan? reconnectDelay = null,
        int maximumReconnects = 10)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));

        if (string.IsNullOrWhiteSpace(callsign))
            throw new ArgumentException("The ARDOP gateway callsign is required.", nameof(callsign));

        if (bandwidth is not (200 or 500 or 1000 or 2000))
            throw new ArgumentOutOfRangeException(
                nameof(bandwidth), bandwidth, "ARDOP bandwidth must be 200, 500, 1000 or 2000 Hz.");

        Callsign = callsign.Trim().ToUpperInvariant();
        _host = host;
        _commandPort = commandPort;
        _dataPort = dataPort;
        _bandwidth = bandwidth;
        _busyBlock = busyBlock;
        _sessionIdle = sessionIdle ?? DefaultSessionIdle;
        _connectTimeout = connectTimeout ?? DefaultConnectTimeout;
        _reconnectDelay = reconnectDelay ?? DefaultReconnectDelay;
        _log = log;

        _watchdog = new ModemWatchdog(
            maximumReconnects, _reconnectDelay, MaximumReconnectDelay, "The ARDOP modem");
    }

    /// <summary>The callsign the modem answers for.</summary>
    public string Callsign { get; }

    /// <summary>True when there is a working command link to the modem.</summary>
    public bool IsRunning => _tnc is not null;

    /// <summary>True between <c>CONNECTED</c> and the end of that session.</summary>
    public bool IsInSession => Volatile.Read(ref _inSession) == 1;

    /// <summary>How many times the modem has been brought back since start.</summary>
    public int RestartCount => _watchdog.RestartCount;

    /// <summary>True when the supervisor has stopped trying to reach the modem.</summary>
    public bool HasGivenUp => _watchdog.HasGivenUp;

    /// <summary>Why the supervisor gave up, in one sentence, or null.</summary>
    public string? GiveUpReason => _watchdog.GiveUpReason;

    /// <summary>
    /// Connects to the modem and puts it into ARQ listening mode. Returns once
    /// the modem has been told what to do; the supervisor and session loop run
    /// behind it. Throws if the modem cannot be reached now - a later reconnect
    /// is the supervisor's business.
    /// </summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ArdopGateway));
        if (_tnc is not null) throw new InvalidOperationException("The ARDOP gateway is already started.");

        var tnc = new ArdopTnc(_host, _commandPort, _dataPort);
        await tnc.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await InitialiseAsync(tnc, cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await tnc.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        _tnc = tnc;
        _supervisor = Task.Run(() => SuperviseAsync(_cts.Token), CancellationToken.None);

        _log?.Invoke(
            $"ARDOP HF station {Callsign} ready on {_host}:{_commandPort}/{_dataPort} " +
            $"({_bandwidth} Hz, busy block {(_busyBlock ? "on" : "off")})");
    }

    /// <summary>ardopcf's documented order: initialise, choose ARQ, identify, listen.</summary>
    private async Task InitialiseAsync(ArdopTnc tnc, CancellationToken cancellationToken)
    {
        await tnc.SendCommandAsync("INITIALIZE", cancellationToken).ConfigureAwait(false);
        await tnc.SendCommandAsync("PROTOCOLMODE ARQ", cancellationToken).ConfigureAwait(false);
        await tnc.SendCommandAsync($"MYCALL {Callsign}", cancellationToken).ConfigureAwait(false);
        await tnc.SendCommandAsync($"ARQBW {_bandwidth}MAX", cancellationToken).ConfigureAwait(false);
        await tnc.SendCommandAsync("ARQTIMEOUT 120", cancellationToken).ConfigureAwait(false);
        await tnc.SendCommandAsync(
            $"BUSYBLOCK {(_busyBlock ? "TRUE" : "FALSE")}", cancellationToken).ConfigureAwait(false);
        await tnc.SendCommandAsync("LISTEN TRUE", cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs the modem reader, and reconnects when the modem goes away. The
    /// first connection is made by <see cref="StartAsync"/> so a misconfigured
    /// address fails visibly; this loop handles everything after it.
    /// </summary>
    private async Task SuperviseAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                ArdopTnc? tnc = _tnc;
                if (tnc is null) break;

                await ReadCommandsAsync(tnc, cancellationToken).ConfigureAwait(false);

                if (cancellationToken.IsCancellationRequested) break;

                OnModemLost("the modem closed the connection");
                await tnc.DisposeAsync().ConfigureAwait(false);
                _tnc = null;

                TimeSpan delay = _watchdog.NextDelay;

                while (!cancellationToken.IsCancellationRequested && _tnc is null)
                {
                    _log?.Invoke(
                        $"ARDOP modem lost; retrying in {delay.TotalSeconds:0} seconds " +
                        $"(attempt {_watchdog.FailedReconnects + 1} of {_watchdog.MaximumReconnects}).");

                    try
                    {
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);

                        var fresh = new ArdopTnc(_host, _commandPort, _dataPort);
                        await fresh.OpenAsync(cancellationToken).ConfigureAwait(false);

                        try
                        {
                            await InitialiseAsync(fresh, cancellationToken).ConfigureAwait(false);
                        }
                        catch
                        {
                            await fresh.DisposeAsync().ConfigureAwait(false);
                            throw;
                        }

                        _tnc = fresh;
                        _watchdog.Recovered();
                        _log?.Invoke(
                            $"ARDOP HF station {Callsign} ready again (restart {_watchdog.RestartCount}).");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log?.Invoke($"ARDOP modem reconnect failed: {ex.Message}");

                        // Bounded: a modem that will not come back is a fault to
                        // report, not a retry loop to hide it behind.
                        if (_watchdog.Failed(ex.Message))
                        {
                            _log?.Invoke(
                                $"{_watchdog.GiveUpReason}. HF is offline; the rest of the node " +
                                "carries on. Check the modem, then reload the configuration to try again.");
                            return;
                        }

                        delay = _watchdog.NextDelay;
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"ARDOP gateway stopped: {ex.Message}");
        }
    }

    private async Task ReadCommandsAsync(ArdopTnc tnc, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (string line in tnc.ReadCommandsAsync(cancellationToken)
                               .ConfigureAwait(false))
            {
                Handle(line, tnc, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _log?.Invoke($"ARDOP: reading the modem failed: {ex.Message}");
        }
    }

    /// <summary>Dispatches one modem line. Never throws: the loop must survive.</summary>
    private void Handle(string line, ArdopTnc tnc, CancellationToken cancellationToken)
    {
        // ardopcf sends "<KEYWORD> ..." and sometimes "STATUS ..." prose.
        int space = line.IndexOf(' ');
        string keyword = (space > 0 ? line[..space] : line).ToUpperInvariant();
        string rest = space > 0 ? line[(space + 1)..].Trim() : "";

        switch (keyword)
        {
            case "CONNECTED":
                OnConnected(rest, tnc, cancellationToken);
                break;

            case "DISCONNECTED":
                EndSession("the modem disconnected");
                break;

            case "FAULT":
                FailDial(rest.Length > 0 ? rest : "the modem reported a fault");
                _log?.Invoke($"ARDOP modem fault: {rest}");
                break;

            case "REJECTEDBUSY":
                FailDial($"{rest} is busy");
                _log?.Invoke($"ARDOP connect from {rest} rejected: channel busy.");
                break;

            case "REJECTEDBW":
                FailDial($"{rest} refused the bandwidth");
                _log?.Invoke($"ARDOP connect with {rest} rejected: bandwidth mismatch.");
                break;

            case "STATUS":
                // Connect attempts that fail, timeouts and refusals arrive here.
                // Successful traffic is reported by our own session summary, so
                // only the failure-shaped lines are worth the log space.
                if (IsConnectFailure(rest))
                {
                    FailDial(rest);
                    _log?.Invoke($"ARDOP: {rest}");
                }

                break;
        }
    }

    private static bool IsConnectFailure(string status) =>
        status.Contains("CONNECT FAILED", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("CALL FAILED", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("CONNECT REJECTED", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("TIMEOUT", StringComparison.OrdinalIgnoreCase) ||
        status.Contains("FAILED", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// A station has connected. For an outbound call this is the answer to our
    /// ARQCALL and it is handed to <see cref="CallAsync"/>; otherwise the modem
    /// has accepted an inbound link and the station gets the gateway exchange.
    /// </summary>
    private void OnConnected(string rest, ArdopTnc tnc, CancellationToken cancellationToken)
    {
        string[] parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0 || !LooksLikeCallsign(parts[0]))
        {
            _log?.Invoke($"ARDOP reported a connection with no usable callsign ('{rest}'); ignoring it.");
            return;
        }

        string remote = parts[0].ToUpperInvariant();
        string bandwidth = parts.Length > 1 ? parts[1] : "?";

        TaskCompletionSource<string?>? dial = null;
        TaskCompletionSource? inbound = null;

        lock (_state)
        {
            if (_dial is not null &&
                string.Equals(_dialling, remote, StringComparison.OrdinalIgnoreCase))
            {
                dial = _dial;
                _dial = null;
                _dialling = null;
                _outboundBandwidth = bandwidth;
                _outboundEnd = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
            }
            else if (_inSession == 1)
            {
                _log?.Invoke(
                    $"ARDOP: {remote} connected while a session was live; the modem should not do this.");
                return;
            }
            else
            {
                Volatile.Write(ref _inSession, 1);
                inbound = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _sessionEnd = inbound;
            }
        }

        if (dial is not null)
        {
            _log?.Invoke($"ARDOP: {remote} answered the call at {bandwidth} Hz");
            dial.TrySetResult(null);
            return;
        }

        _log?.Invoke($"ARDOP: {remote} connected at {bandwidth} Hz");

        _ = Task.Run(
            () => RunSessionAsync(remote, inbound!, tnc, cancellationToken),
            CancellationToken.None);
    }

    /// <summary>
    /// Places a call to <paramref name="remote"/> and returns the live session.
    /// The modem's <c>CONNECTED</c> confirms it; a refusal, fault or timeout
    /// throws, and the session slot is released.
    /// </summary>
    public async Task<ArdopLink> CallAsync(
        string remote, CancellationToken cancellationToken = default)
    {
        if (_disposed) throw new ObjectDisposedException(nameof(ArdopGateway));

        string peer = (remote ?? "").Trim().ToUpperInvariant();

        if (!LooksLikeCallsign(peer))
            throw new ArgumentException($"'{remote}' is not a callsign to call.", nameof(remote));

        ArdopTnc tnc = _tnc
            ?? throw new InvalidOperationException(
                "The ARDOP modem is not connected, so no HF call can be placed.");

        var dial = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_state)
        {
            if (_dial is not null || _inSession == 1)
                throw new InvalidOperationException(
                    "The ARDOP modem is already in a session, so another call cannot start.");

            _dial = dial;
            _dialling = peer;
            Volatile.Write(ref _inSession, 1);
        }

        bool established = false;

        try
        {
            await tnc.SendCommandAsync($"ARQCALL {peer} {_bandwidth}", cancellationToken)
                .ConfigureAwait(false);

            string? failure;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_connectTimeout);

            try
            {
                failure = await dial.Task.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                await AbortAsync(tnc).ConfigureAwait(false);
                throw new TimeoutException(
                    $"No ARDOP link to {peer} within {_connectTimeout.TotalSeconds:0} seconds.");
            }

            if (failure is not null)
            {
                await AbortAsync(tnc).ConfigureAwait(false);
                throw new IOException($"Could not connect to {peer} over ARDOP: {failure}.");
            }

            TaskCompletionSource ended;

            lock (_state)
            {
                ended = _outboundEnd ?? new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);

                if (_outboundEnd is null) ended.TrySetResult();
            }

            established = true;

            return new ArdopLink(tnc, peer, ended, _cts.Token, _sessionIdle, _log);
        }
        finally
        {
            lock (_state)
            {
                if (ReferenceEquals(_dial, dial))
                {
                    _dial = null;
                    _dialling = null;
                }

                if (!established) Volatile.Write(ref _inSession, 0);
            }
        }
    }

    /// <summary>Stops a dial the modem is still attempting.</summary>
    private static async Task AbortAsync(ArdopTnc tnc)
    {
        try
        {
            await tnc.SendCommandAsync("ABORT").ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The modem may already have gone; the dial is over either way.
        }
    }

    private void EndSession(string reason)
    {
        TaskCompletionSource? inbound;
        TaskCompletionSource? outbound;

        lock (_state)
        {
            inbound = _sessionEnd;
            outbound = _outboundEnd;
            _sessionEnd = null;
            _outboundEnd = null;
            Volatile.Write(ref _inSession, 0);
        }

        inbound?.TrySetResult();
        outbound?.TrySetResult();
    }

    /// <summary>Fails a dial that is waiting for the modem's confirmation.</summary>
    private void FailDial(string reason)
    {
        TaskCompletionSource<string?>? dial;

        lock (_state)
        {
            dial = _dial;

            if (dial is null) return;

            _dial = null;
            _dialling = null;
            Volatile.Write(ref _inSession, 0);
        }

        dial.TrySetResult(reason);
    }

    /// <summary>The modem socket went away: end everything that depended on it.</summary>
    private void OnModemLost(string reason)
    {
        _log?.Invoke($"ARDOP: {reason}; ending the session in progress.");

        TaskCompletionSource<string?>? dial;
        TaskCompletionSource? inbound;
        TaskCompletionSource? outbound;

        lock (_state)
        {
            dial = _dial;
            inbound = _sessionEnd;
            outbound = _outboundEnd;
            _dial = null;
            _dialling = null;
            _sessionEnd = null;
            _outboundEnd = null;
            Volatile.Write(ref _inSession, 0);
        }

        inbound?.TrySetResult();
        outbound?.TrySetResult();
        dial?.TrySetResult("the ARDOP modem connection was lost");
    }

    /// <summary>
    /// Answers one inbound station: the B2F gateway exchange, over the modem's
    /// byte stream, until the exchange completes or the link ends.
    /// </summary>
    private async Task RunSessionAsync(
        string remote, TaskCompletionSource ended, ArdopTnc tnc, CancellationToken cancellationToken)
    {
        var exchange = _gateway.CreateExchange(remote);

        // The modem can end the link on its own (peer gone, retries exhausted).
        // That arrives on the command socket while this session is waiting on
        // the data socket, so the report cancels the read rather than leaving
        // it to idle out.
        using var sessionCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var onDisconnect = ended.Task.ContinueWith(
            _ => sessionCts.Cancel(), CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

        try
        {
            var update = await exchange.StartAsync(cancellationToken).ConfigureAwait(false);
            await tnc.WriteDataAsync(ArdopLink.Concat(update.Chunks), cancellationToken)
                .ConfigureAwait(false);

            var buffer = new byte[4096];

            while (!update.Complete && !ended.Task.IsCompleted &&
                   !cancellationToken.IsCancellationRequested)
            {
                int read = await ReadDataAsync(tnc, buffer, sessionCts.Token).ConfigureAwait(false);
                if (read <= 0) break;

                update = await exchange.ReceiveAsync(buffer.AsMemory(0, read), cancellationToken)
                    .ConfigureAwait(false);

                await tnc.WriteDataAsync(ArdopLink.Concat(update.Chunks), cancellationToken)
                    .ConfigureAwait(false);
            }

            // B2F has finished (or the link went quiet). End the ARQ session;
            // the modem sends the disconnect and reports DISCONNECTED.
            if (!ended.Task.IsCompleted && !cancellationToken.IsCancellationRequested)
                await tnc.SendCommandAsync("DISCONNECT", cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _log?.Invoke($"ARDOP session with {remote} ended: {ex.Message}");
        }
        finally
        {
            _log?.Invoke(exchange.IsHuman
                ? $"ARDOP: {remote} reached {Callsign} as a person; the gateway page was sent"
                : $"ARDOP {Callsign} with {remote}: {exchange.Sent} sent, {exchange.Received} received" +
                  (exchange.Failure is null ? "" : $" ({exchange.Failure})"));

            lock (_state)
            {
                // Only clear the slot if it is still this session: a CONNECTED
                // that arrived meanwhile owns it now.
                if (ReferenceEquals(_sessionEnd, ended))
                {
                    _sessionEnd = null;
                    Volatile.Write(ref _inSession, 0);
                }
            }
        }
    }

    /// <summary>
    /// Reads session data, giving up after the idle timeout or when the session
    /// token is cancelled. The modem may hold the link while the client
    /// composes; three minutes without a byte is a session that has died, not
    /// one to wait on.
    /// </summary>
    private async Task<int> ReadDataAsync(
        ArdopTnc tnc, byte[] buffer, CancellationToken sessionToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(sessionToken);
        idle.CancelAfter(_sessionIdle);

        try
        {
            return await tnc.ReadDataAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            if (!sessionToken.IsCancellationRequested)
                _log?.Invoke($"ARDOP session idle for {_sessionIdle.TotalSeconds:0}s; disconnecting.");

            return 0;
        }
        catch (ObjectDisposedException)
        {
            return 0;
        }
        catch (IOException)
        {
            return 0;
        }
    }

    /// <summary>A callsign or gateway name: letters and digits, optional SSID.</summary>
    private static bool LooksLikeCallsign(string value)
    {
        if (value.Length is 0 or > 12) return false;

        bool digit = false, letter = false;

        foreach (char c in value)
        {
            if (char.IsAsciiDigit(c)) digit = true;
            else if (char.IsAsciiLetter(c)) letter = true;
            else if (c != '-') return false;
        }

        return digit && letter;
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await _cts.CancelAsync().ConfigureAwait(false);

        OnModemLost("the HF station is shutting down");

        if (_tnc is not null)
        {
            try { await _tnc.SendCommandAsync("LISTEN FALSE").ConfigureAwait(false); }
            catch (Exception) { /* closing anyway */ }

            await _tnc.DisposeAsync().ConfigureAwait(false);
            _tnc = null;
        }

        if (_supervisor is not null)
        {
            try { await _supervisor.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception) { /* shutting down */ }
        }

        _cts.Dispose();
    }
}
