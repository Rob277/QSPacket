using System.Net;
using System.Net.Sockets;
using System.Text;

namespace QSPacket.Core.Rms;

/// <summary>
/// A TCP listener for Winlink peer-to-peer sessions, so Pat and Winlink Express
/// can exchange mail with this node without a radio in between.
/// <para>
/// The handshake is not invented here: wl2k-go's telnet listener (used by Pat)
/// prompts <c>Callsign :</c> and then <c>Password :</c> before handing the
/// connection to B2F, so that is exactly what this sends. The callsign becomes
/// the peer identity the gateway needs, which an AX.25 link supplies for free.
/// </para>
/// <para>
/// The password is Pat's own convention and is optional. An empty password
/// accepts anyone who can reach the port, which is why the default bind address
/// is loopback: exposing the listener to a network is a deliberate change. Two
/// limits bound the damage either way: a fixed number of live sessions, and a
/// read timeout so a silent peer cannot hold a slot forever.
/// </para>
/// </summary>
public sealed class RmsTelnetListener : IAsyncDisposable
{
    /// <summary>Live sessions allowed at once. A gateway on a small computer serves few.</summary>
    public const int DefaultMaximumSessions = 8;

    /// <summary>How long a session may go without sending anything.</summary>
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(5);

    private readonly RmsService _gateway;
    private readonly IPAddress _bind;
    private readonly int _requestedPort;
    private readonly string _password;
    private readonly int _maximumSessions;
    private readonly TimeSpan _idleTimeout;
    private readonly Action<string>? _log;

    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _sessions = [];

    private TcpListener? _listener;
    private Task? _acceptLoop;
    private bool _stopped;

    /// <param name="gateway">The running RMS service, shared with the RF path.</param>
    /// <param name="bind">Address to listen on. Loopback unless the sysop says otherwise.</param>
    /// <param name="port">Port, or 0 for an ephemeral one (tests).</param>
    /// <param name="password">Required password, or empty to accept any.</param>
    /// <param name="maximumSessions">Live sessions allowed at once.</param>
    /// <param name="idleTimeout">How long a peer may stay silent before it is dropped.</param>
    public RmsTelnetListener(
        RmsService gateway,
        IPAddress bind,
        int port,
        string password = "",
        Action<string>? log = null,
        int maximumSessions = DefaultMaximumSessions,
        TimeSpan? idleTimeout = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _bind = bind ?? throw new ArgumentNullException(nameof(bind));
        _requestedPort = port is >= 0 and <= 65535
            ? port
            : throw new ArgumentOutOfRangeException(nameof(port));

        _maximumSessions = maximumSessions >= 1
            ? maximumSessions
            : throw new ArgumentOutOfRangeException(nameof(maximumSessions));

        _idleTimeout = idleTimeout ?? DefaultIdleTimeout;

        if (_idleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(idleTimeout));

        _password = password;
        _log = log;
    }

    /// <summary>The port actually bound, which is how a test learns port 0's choice.</summary>
    public int Port { get; private set; }

    /// <summary>Starts accepting. Returns once the socket is bound.</summary>
    public void Start()
    {
        if (_listener is not null) throw new InvalidOperationException("The listener is already started.");

        _listener = new TcpListener(_bind, _requestedPort);
        _listener.Start();
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;

        _log?.Invoke($"RMS telnet P2P listening on {_bind}:{Port}" +
            (_password.Length > 0 ? " (password required)" : " (no password)"));

        _acceptLoop = AcceptLoopAsync(_cts.Token);
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener!.AcceptTcpClientAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                _log?.Invoke($"RMS telnet listener stopped accepting: {ex.Message}");
                return;
            }

            // Prune finished sessions before counting: a closed connection must
            // free its slot immediately, not when the task is next looked at.
            bool room;
            lock (_sessions)
            {
                _sessions.RemoveAll(task => task.IsCompleted);
                room = _sessions.Count < _maximumSessions;
            }

            Task session = room ? ServeAsync(client, cancellationToken) : RefuseAsync(client);

            lock (_sessions) _sessions.Add(session);
        }
    }

    /// <summary>Tells an extra caller to come back later, then closes the socket.</summary>
    private async Task RefuseAsync(TcpClient client)
    {
        try
        {
            using (client)
            using (var stream = client.GetStream())
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                await WriteAsync(stream, "Busy: too many sessions.\r\n", timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The caller went away, or did not read, before it could be told;
            // nothing to do.
        }

        _log?.Invoke($"RMS telnet refused a connection: {_maximumSessions} session(s) already live");
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        string remote = "unknown";

        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                string? callsign = await LoginAsync(stream, cancellationToken).ConfigureAwait(false);

                if (callsign is null) return;
                remote = callsign;

                // From here the session is exactly the one the radio produces:
                // SID first, then the peer's first line decides B2F or person.
                var exchange = _gateway.CreateExchange(callsign);
                var update = await exchange.StartAsync(cancellationToken).ConfigureAwait(false);
                await WriteAsync(stream, update.Chunks, cancellationToken).ConfigureAwait(false);

                var buffer = new byte[8192];

                while (!update.Complete)
                {
                    int read = await ReadAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;

                    update = await exchange.ReceiveAsync(buffer.AsMemory(0, read), cancellationToken)
                        .ConfigureAwait(false);
                    await WriteAsync(stream, update.Chunks, cancellationToken).ConfigureAwait(false);
                }

                _log?.Invoke(exchange.IsHuman
                    ? $"{callsign} connected to {_gateway.Callsign} RMS over telnet as a person"
                    : $"RMS telnet {_gateway.Callsign} with {callsign}: {exchange.Sent} sent, " +
                      $"{exchange.Received} received" +
                      (exchange.Failure is null ? "" : $" ({exchange.Failure})"));
            }
        }
        catch (IdleTimeoutException)
        {
            _log?.Invoke(
                $"RMS telnet session with {remote} closed after {_idleTimeout.TotalSeconds:0} s idle");
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _log?.Invoke($"RMS telnet session with {remote} ended: {ex.Message}");
        }
        finally
        {
            lock (_sessions) _sessions.RemoveAll(task => task.IsCompleted);
        }
    }

    /// <summary>
    /// Pat's handshake: prompt for the callsign, then the password. Returns the
    /// callsign, or null when the peer did not identify itself usably.
    /// </summary>
    private async Task<string?> LoginAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        await WriteAsync(stream, "Callsign :\r", cancellationToken).ConfigureAwait(false);
        string callsign = (await ReadLineAsync(stream, cancellationToken).ConfigureAwait(false))
            .Trim().ToUpperInvariant();

        if (!LooksLikeCallsign(callsign))
        {
            await WriteAsync(stream, "Invalid callsign.\r", cancellationToken).ConfigureAwait(false);
            return null;
        }

        await WriteAsync(stream, "Password :\r", cancellationToken).ConfigureAwait(false);
        string password = (await ReadLineAsync(stream, cancellationToken).ConfigureAwait(false)).Trim();

        if (_password.Length > 0 && !string.Equals(password, _password, StringComparison.Ordinal))
        {
            await WriteAsync(stream, "Invalid password.\r", cancellationToken).ConfigureAwait(false);
            _log?.Invoke($"RMS telnet refused {callsign}: wrong password");
            return null;
        }

        return callsign;
    }

    /// <summary>A callsign or BBS name: letters and digits, an optional SSID.</summary>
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

    /// <summary>
    /// Reads, but not forever. A silent peer is dropped after the idle timeout;
    /// a cancelled listener read is left as a cancellation so shutdown is not
    /// mistaken for idleness.
    /// </summary>
    private async Task<int> ReadAsync(
        NetworkStream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        idle.CancelAfter(_idleTimeout);

        try
        {
            return await stream.ReadAsync(buffer, idle.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IdleTimeoutException();
        }
    }

    private async Task<string> ReadLineAsync(
        NetworkStream stream, CancellationToken cancellationToken)
    {
        // Telnet clients send CR LF or just CR; one carriage return ends the
        // line, and a cap keeps a hostile peer from growing the buffer.
        var text = new StringBuilder();
        var one = new byte[1];

        while (text.Length < 128)
        {
            int read = await ReadAsync(stream, one, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;

            char c = (char)one[0];
            if (c is '\r' or '\n') break;

            text.Append(c);
        }

        return text.ToString();
    }

    private static async Task WriteAsync(
        NetworkStream stream, IReadOnlyList<byte[]> chunks, CancellationToken cancellationToken)
    {
        foreach (byte[] chunk in chunks)
            if (chunk.Length > 0)
                await stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);
    }

    private static async Task WriteAsync(
        NetworkStream stream, string text, CancellationToken cancellationToken)
    {
        if (text.Length > 0)
            await stream.WriteAsync(Encoding.ASCII.GetBytes(text), cancellationToken)
                .ConfigureAwait(false);
    }

    /// <summary>Stops accepting and waits for live sessions to finish.</summary>
    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;

        _cts.Cancel();

        try { _listener?.Stop(); } catch (Exception) { /* already closed */ }

        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        Task[] live;
        lock (_sessions) live = [.. _sessions];

        try { await Task.WhenAll(live).ConfigureAwait(false); }
        catch (Exception) { /* sessions log their own ending */ }

        _listener = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    /// <summary>Raised by <see cref="ReadAsync"/> so a silent peer is not read as a shutdown.</summary>
    private sealed class IdleTimeoutException : Exception
    {
    }
}
