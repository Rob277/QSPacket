using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using QSPacket.Core.Rms;

namespace QSPacket.Core.Ports;

/// <summary>
/// A point-to-point HF channel carried by a VARA-compatible modem: Mercury or
/// Data2G, both of which expose the VARA control and data sockets.
/// <para>
/// The modem owns one reliable ARQ byte stream at a time, so this transport
/// uses that stream as a carrier for AX.25 frames. Each frame is sent as a
/// 2-byte big-endian length followed by the frame without its FCS, and each
/// AX.25 link is one VARA session: the first frame for a new station dials the
/// modem, and an inbound session starts a link that the far station dialled.
/// The rest of the node - session timers, the BBS, forwarding - sees an
/// ordinary AX.25 port and needs no special case.
/// </para>
/// <para>
/// It is deliberately not a NET/ROM or beacon port: a VARA session is one
/// station to one station, and a broadcast has nowhere to go. The modem keeps
/// the waveform and the retransmissions, so only one session runs at a time.
/// </para>
/// </summary>
public sealed class VaraTunnelTransport : IPortTransport
{
    /// <summary>Largest AX.25 frame accepted, matching the VARA session's own limits.</summary>
    private const int MaximumFrame = 2048;

    /// <summary>Shortest possible AX.25 frame: two addresses and a control byte.</summary>
    private const int MinimumFrame = 15;

    private readonly string _host;
    private readonly int _controlPort;
    private readonly int _dataPort;
    private readonly string _program;
    private readonly string _callsign;
    private readonly ModemParameters _parameters;
    private readonly TimeSpan _idleTimeout;
    private readonly TimeSpan _connectTimeout;

    private readonly Channel<byte[]> _received = Channel.CreateUnbounded<byte[]>();
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly SemaphoreSlim _endGate = new(1, 1);
    private readonly object _state = new();

    private VaraTnc? _tnc;
    private Task? _controlLoop;
    private Task? _dataLoop;
    private Task? _idleLoop;

    private int _inSession;
    private string? _remote;
    private string? _dialling;
    private TaskCompletionSource<string?>? _dial;
    private TaskCompletionSource? _ended;
    private long _lastActivity = Environment.TickCount64;

    private bool _disposed;

    // A normal close leaves the channel Down; a modem that fails leaves it
    // Faulted with the reason kept for the sysop until the next open.
    private bool _closed;
    private string? _fault;
    private (VaraChannelStatus Status, string? Fault) _notified = (VaraChannelStatus.Down, null);

    /// <param name="host">Where the modem listens, usually 127.0.0.1.</param>
    /// <param name="controlPort">The VARA control port: 8300 for Mercury, configurable for Data2G.</param>
    /// <param name="dataPort">The VARA data port, normally the control port plus one.</param>
    /// <param name="program">"MERCURY", "DATA2G" or empty, only for the port description.</param>
    /// <param name="callsign">The node callsign the modem identifies with.</param>
    public VaraTunnelTransport(
        string host,
        int controlPort,
        int dataPort,
        string program,
        string callsign,
        ModemParameters? parameters = null,
        TimeSpan? idleTimeout = null,
        TimeSpan? connectTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("A VARA modem host must be provided.", nameof(host));

        if (string.IsNullOrWhiteSpace(callsign))
            throw new ArgumentException(
                "A VARA channel needs the node callsign, which the modem sends as MYCALL.",
                nameof(callsign));

        _host = host.Trim();
        _controlPort = controlPort;
        _dataPort = dataPort;
        _program = program.Trim().ToUpperInvariant();
        _callsign = callsign.Trim().ToUpperInvariant();
        _parameters = parameters ?? new ModemParameters();
        _idleTimeout = idleTimeout ?? TimeSpan.FromMinutes(10);
        _connectTimeout = connectTimeout ?? TimeSpan.FromMinutes(3);
    }

    public string Description =>
        (_program.Length > 0 ? _program : "VARA") + $" HF {_host}:{_controlPort}";

    public bool IsOpen => _tnc is not null;

    /// <summary>
    /// True: this transport frames frames itself, so no FCS ever reaches it.
    /// The flag is stated rather than guessed, as the interface requires.
    /// </summary>
    public bool ModemStripsFcs => true;

    /// <summary>The station of the live session, or null when there is none.</summary>
    public string? Remote
    {
        get { lock (_state) return _remote; }
    }

    public bool IsInSession => Volatile.Read(ref _inSession) == 1;

    /// <summary>
    /// What the channel is doing now, for the setup window and the health feed.
    /// It is computed from the live fields, so it cannot report a stale state.
    /// </summary>
    public VaraChannelStatus Status
    {
        get { lock (_state) return ComputeStatusLocked(); }
    }

    /// <summary>One short ASCII sentence saying what the channel is doing.</summary>
    public string StatusText
    {
        get
        {
            lock (_state)
            {
                return ComputeStatusLocked() switch
                {
                    VaraChannelStatus.Busy =>
                        $"Busy: session with {(_remote ?? "an unknown station")}",
                    VaraChannelStatus.Faulted =>
                        $"Faulted: {_fault ?? "the modem failed"}",
                    VaraChannelStatus.Listening =>
                        $"Listening on {_controlPort}",
                    _ => $"Down: no modem at {_host}:{_controlPort}",
                };
            }
        }
    }

    /// <summary>
    /// The last failure, in the words the console uses, or null when the modem
    /// is healthy. A successful open clears it.
    /// </summary>
    public string? LastFault
    {
        get { lock (_state) return _fault; }
    }

    /// <summary>Raised when <see cref="Status"/> or <see cref="LastFault"/> changes.</summary>
    public event EventHandler? StateChanged;

    public event EventHandler<FrameErrorEventArgs>? FrameError;
    public event EventHandler<TransportFaultedEventArgs>? Faulted;

    public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
        new Ax25TransportAdapter(this);

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_tnc is not null) return;

        var tnc = new VaraTnc(_host, _controlPort, _dataPort);
        await tnc.OpenAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            // MYCALL must come before LISTEN: a VARA modem will not answer for
            // a callsign it has not been given.
            await tnc.SendCommandAsync($"MYCALL {_callsign}", cancellationToken).ConfigureAwait(false);
            await tnc.SendCommandAsync("LISTEN ON", cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            await tnc.DisposeAsync().ConfigureAwait(false);
            throw;
        }

        lock (_state)
        {
            _tnc = tnc;
            _closed = false;
            _fault = null;
        }

        NotifyState();

        _controlLoop = Task.Run(() => RunControlAsync(tnc, _cts.Token), CancellationToken.None);
        _dataLoop = Task.Run(() => RunDataAsync(tnc, _cts.Token), CancellationToken.None);
        _idleLoop = Task.Run(() => RunIdleAsync(_cts.Token), CancellationToken.None);
    }

    public Task CloseAsync()
    {
        _cts.Cancel();

        lock (_state)
        {
            _closed = true;
            _dial?.TrySetResult("the transport closed");
            _dial = null;
            _dialling = null;
        }

        NotifyState();

        _received.Writer.TryComplete();
        return Task.CompletedTask;
    }

    /// <summary>
    /// Sends one AX.25 frame. The first frame for a station that has no session
    /// dials it, so the node's ordinary connect path works unchanged.
    /// </summary>
    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        var tnc = _tnc ?? throw new InvalidOperationException("Transport is not open.");

        if (frame.Length is < MinimumFrame or > MaximumFrame)
            throw new ArgumentException(
                $"An AX.25 frame of {frame.Length} bytes cannot be sent over a VARA channel.", nameof(frame));

        string remote = DestinationOf(frame.Span);

        await _sessionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string? current;
            lock (_state) current = _remote;

            if (!IsInSession)
            {
                await DialAsync(tnc, remote, cancellationToken).ConfigureAwait(false);
            }
            else if (current is not null &&
                     !string.Equals(current, remote, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException(
                    $"The VARA channel is in a session with {current}, so a frame for {remote} " +
                    "cannot be sent. The modem carries one station at a time.");
            }

            await WriteFrameAsync(tnc, frame, cancellationToken).ConfigureAwait(false);

            if (IsDisconnectFrame(frame.Span))
                _ = CloseSessionAsync();
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public async IAsyncEnumerable<byte[]> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (_tnc is null) throw new InvalidOperationException("Transport is not open.");

        await foreach (byte[] frame in _received.Reader.ReadAllAsync(cancellationToken)
                           .ConfigureAwait(false))
        {
            yield return frame;
        }
    }

    // ------------------------------------------------------------- the session

    /// <summary>Dials a station and waits for the modem to confirm the session.</summary>
    private async Task DialAsync(VaraTnc tnc, string remote, CancellationToken cancellationToken)
    {
        var dial = new TaskCompletionSource<string?>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        lock (_state)
        {
            if (_dial is not null || _inSession == 1)
                throw new InvalidOperationException(
                    "The VARA modem is already in a session, so another call cannot start.");

            _dial = dial;
            _dialling = remote;
            _ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _lastActivity = Environment.TickCount64;
        }

        try
        {
            // Mercury and Data2G both take the two-call form.
            await tnc.SendCommandAsync($"CONNECT {_callsign} {remote}", cancellationToken)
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
                    $"No VARA link to {remote} within {_connectTimeout.TotalMinutes:0} minutes.");
            }

            if (failure is not null)
            {
                await AbortAsync(tnc).ConfigureAwait(false);
                throw new IOException($"Could not connect to {remote} over the VARA channel: {failure}.");
            }
        }
        finally
        {
            lock (_state)
            {
                if (ReferenceEquals(_dial, dial))
                {
                    _dial = null;
                    _dialling = null;

                    if (!IsInSession) _ended = null;
                }
            }
        }
    }

    private static async Task AbortAsync(VaraTnc tnc)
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

    /// <summary>Asks the modem to end the session, then waits briefly for it to agree.</summary>
    private async Task CloseSessionAsync()
    {
        var tnc = _tnc;
        if (tnc is null || !IsInSession) return;

        await _endGate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (!IsInSession) return;

            Task ended;
            lock (_state)
            {
                ended = _ended?.Task ?? Task.CompletedTask;
            }

            try
            {
                await tnc.SendCommandAsync("DISCONNECT").ConfigureAwait(false);
                await ended.WaitAsync(TimeSpan.FromSeconds(20)).ConfigureAwait(false);
            }
            catch (TimeoutException)
            {
                // The modem may be waiting for the far station; ABORT frees it.
                await AbortAsync(tnc).ConfigureAwait(false);
                EndSession("the disconnect was not confirmed");
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                EndSession("the modem went away");
            }
        }
        finally
        {
            _endGate.Release();
        }
    }

    private void EndSession(string reason)
    {
        TaskCompletionSource? ended;
        TaskCompletionSource<string?>? dial;

        lock (_state)
        {
            if (_inSession == 0)
            {
                ended = null;
                dial = _dial;

                if (dial is not null)
                {
                    _dial = null;
                    _dialling = null;
                }
            }
            else
            {
                ended = _ended;
                dial = _dial;
                _dial = null;
                _dialling = null;
                _ended = null;
                _remote = null;
                Volatile.Write(ref _inSession, 0);
            }
        }

        ended?.TrySetResult();
        dial?.TrySetResult(reason);

        NotifyState();
    }

    /// <summary>The state as the fields say it. The caller holds <c>_state</c>.</summary>
    private VaraChannelStatus ComputeStatusLocked()
    {
        if (_fault is not null) return VaraChannelStatus.Faulted;
        if (_tnc is null || _closed) return VaraChannelStatus.Down;
        return _inSession == 1 ? VaraChannelStatus.Busy : VaraChannelStatus.Listening;
    }

    /// <summary>
    /// Raises <see cref="StateChanged"/> only when the state really moved, so a
    /// health feed redraws on a change and not on every control line.
    /// </summary>
    private void NotifyState()
    {
        bool changed;

        lock (_state)
        {
            var now = (ComputeStatusLocked(), _fault);
            changed = now != _notified;
            _notified = now;
        }

        if (changed) StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // -------------------------------------------------------------- the sockets

    /// <summary>Reads the modem's control lines and keeps the session state.</summary>
    private async Task RunControlAsync(VaraTnc tnc, CancellationToken cancellationToken)
    {
        try
        {
            await foreach (string line in tnc.ReadCommandsAsync(cancellationToken)
                               .ConfigureAwait(false))
            {
                Handle(line);
            }
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            RaiseFault($"Reading the VARA modem failed: {ex.Message}", ex);
        }

        if (!cancellationToken.IsCancellationRequested)
        {
            EndSession("the modem closed the control connection");
            RaiseFault("The VARA modem closed the control connection.", null);
        }
    }

    /// <summary>Dispatches one control line. Never throws: the loop must survive.</summary>
    private void Handle(string line)
    {
        int space = line.IndexOf(' ');
        string keyword = (space > 0 ? line[..space] : line).ToUpperInvariant();
        string rest = space > 0 ? line[(space + 1)..].Trim() : "";

        switch (keyword)
        {
            case "CONNECTED":
            {
                // Mercury sends the two calls and the bandwidth: the source
                // call is the station we are talking to.
                string[] parts = rest.Split(' ', StringSplitOptions.RemoveEmptyEntries);

                if (parts.Length == 0 || parts[0].Length is 0 or > 12)
                {
                    RaiseFault($"The VARA modem reported a connection with no callsign ('{rest}').", null);
                    return;
                }

                OnConnected(parts[0].ToUpperInvariant());
                break;
            }

            case "DISCONNECTED":
                EndSession("the modem disconnected");
                break;

            case "WRONG":
                // A refused command during a dial means no call will be made.
                // Ending the session fails the dial with this reason instead
                // of leaving the caller to wait out the connect timeout.
                if (_dial is not null) EndSession("the modem refused the call");

                RaiseFrameError(
                    $"The VARA modem rejected a command{(rest.Length > 0 ? " (" + rest + ")" : "")}.");
                break;

            case "PENDING":
            case "CANCELPENDING":
            case "OK":
            case "PTT":
            case "IAMALIVE":
            case "BUFFER":
            case "BITRATE":
            case "SN":
            case "VERSION":
                // Progress reports and keepalives. Nothing here changes a session.
                break;
        }
    }

    private void OnConnected(string remote)
    {
        TaskCompletionSource<string?>? dial = null;
        TaskCompletionSource? ended;

        lock (_state)
        {
            if (_dial is not null &&
                (_dialling is null ||
                 string.Equals(_dialling, remote, StringComparison.OrdinalIgnoreCase)))
            {
                dial = _dial;
                _dial = null;
                _dialling = null;
                ended = _ended ?? new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _ended = ended;
            }
            else if (_inSession == 1)
            {
                // One session at a time. A second CONNECTED is the modem's
                // mistake or a stale line, not a reason to drop the live link.
                RaiseFrameError($"The VARA modem reported {remote} while a session was live.");
                return;
            }
            else
            {
                ended = new TaskCompletionSource(
                    TaskCreationOptions.RunContinuationsAsynchronously);
                _ended = ended;
            }

            _remote = remote;
            _lastActivity = Environment.TickCount64;
            Volatile.Write(ref _inSession, 1);
        }

        NotifyState();
        dial?.TrySetResult(null);
    }

    /// <summary>Splits the data socket into length-prefixed frames.</summary>
    private async Task RunDataAsync(VaraTnc tnc, CancellationToken cancellationToken)
    {
        var buffer = new byte[4096];
        var pending = new List<byte>(8192);

        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                int read = await tnc.ReadDataAsync(buffer, cancellationToken).ConfigureAwait(false);
                if (read <= 0) break;

                for (int i = 0; i < read; i++) pending.Add(buffer[i]);

                while (pending.Count >= 2)
                {
                    int length = (pending[0] << 8) | pending[1];

                    if (length is < MinimumFrame or > MaximumFrame)
                    {
                        RaiseFrameError(
                            $"A VARA data frame claimed {length} bytes, which is not an AX.25 frame.",
                            length);
                        pending.Clear();
                        break;
                    }

                    if (pending.Count < length + 2) break;

                    var frame = new byte[length];
                    pending.CopyTo(2, frame, 0, length);
                    pending.RemoveRange(0, length + 2);

                    _lastActivity = Environment.TickCount64;
                    _received.Writer.TryWrite(frame);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
        catch (Exception ex)
        {
            RaiseFault($"Reading the VARA data socket failed: {ex.Message}", ex);
        }
        finally
        {
            _received.Writer.TryComplete();
        }
    }

    /// <summary>Ends a session that has heard nothing for the idle timeout.</summary>
    private async Task RunIdleAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(15), cancellationToken).ConfigureAwait(false);

                if (!IsInSession) continue;

                long idle = Environment.TickCount64 - Interlocked.Read(ref _lastActivity);
                if (idle >= _idleTimeout.TotalMilliseconds)
                    await CloseSessionAsync().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Closing.
        }
    }

    private async Task WriteFrameAsync(
        VaraTnc tnc, ReadOnlyMemory<byte> frame, CancellationToken cancellationToken)
    {
        var batch = new byte[frame.Length + 2];
        batch[0] = (byte)(frame.Length >> 8);
        batch[1] = (byte)frame.Length;
        frame.CopyTo(batch.AsMemory(2));

        await tnc.WriteDataAsync(batch, cancellationToken).ConfigureAwait(false);
        Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);
    }

    /// <summary>The destination call of an AX.25 frame: the first seven bytes.</summary>
    private static string DestinationOf(ReadOnlySpan<byte> frame)
    {
        Span<char> call = stackalloc char[6];
        for (int i = 0; i < 6; i++) call[i] = (char)(frame[i] >> 1);

        string baseCall = new string(call).TrimEnd();
        int ssid = (frame[6] >> 1) & 0x0F;

        return ssid > 0 ? $"{baseCall}-{ssid}" : baseCall;
    }

    /// <summary>True for an AX.25 DISC frame, whose control byte is 0x43 with P/F clear.</summary>
    private static bool IsDisconnectFrame(ReadOnlySpan<byte> frame)
    {
        if (frame.Length < MinimumFrame) return false;

        // The control byte follows the two seven-byte addresses.
        byte control = frame[14];
        return (control & 0xEF) == 0x43;
    }

    private void RaiseFault(string reason, Exception? ex)
    {
        lock (_state) _fault = reason;

        NotifyState();

        Faulted?.Invoke(this, new TransportFaultedEventArgs
        {
            Reason = reason,
            Exception = ex,
            IsRetryable = true,
        });
    }

    private void RaiseFrameError(string reason, int length = 0) =>
        FrameError?.Invoke(this, new FrameErrorEventArgs { Reason = reason, Length = length });

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;

        await CloseAsync().ConfigureAwait(false);

        var tnc = _tnc;
        _tnc = null;

        if (tnc is not null)
        {
            try { await tnc.SendCommandAsync("LISTEN OFF").ConfigureAwait(false); }
            catch (Exception) { /* closing anyway */ }

            await tnc.DisposeAsync().ConfigureAwait(false);
        }

        foreach (Task? loop in new[] { _controlLoop, _dataLoop, _idleLoop })
        {
            if (loop is null) continue;

            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (Exception) { /* shutting down */ }
        }

        _sessionGate.Dispose();
        _endGate.Dispose();
        _cts.Dispose();
    }
}
