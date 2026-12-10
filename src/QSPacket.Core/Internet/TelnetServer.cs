using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.Core.Node;

namespace QSPacket.Core.Internet;

/// <summary>
/// A station that reached the node over TCP instead of a radio.
/// <para>
/// The node's command surface is the same one a packet operator sees, so the
/// console must look like a connected station: it has a callsign, a port, and
/// somewhere for replies to go. That is all this is - the adapter decides how
/// those pieces map onto the command server.
/// </para>
/// </summary>
public interface ITelnetStation
{
    /// <summary>The station's callsign, as it typed it at the login prompt.</summary>
    string Callsign { get; }

    /// <summary>A synthetic port number, so the station never collides with a radio port.</summary>
    int PortNum { get; }

    /// <summary>Feeds a line to the station exactly as if it had been typed there.</summary>
    void Receive(string line);

    /// <summary>Tells the node the station has gone.</summary>
    void Detach();
}

/// <summary>
/// Turns a logged-in telnet caller into a station the command server can talk
/// to. Kept as an interface so the listener can be tested without a node, and
/// so the node's reply path is not duplicated here.
/// </summary>
public interface ITelnetConsole
{
    /// <param name="callsign">The callsign the caller gave, already validated.</param>
    /// <param name="send">Where replies for this station go.</param>
    ITelnetStation Attach(string callsign, Action<string> send);
}

/// <summary>
/// The telnet server: a TCP listener that gives a caller the node prompt.
/// <para>
/// It is an operator's convenience, not a second command surface. A caller
/// logs in with a callsign and then types exactly what a station on the radio
/// types, including PASSWORD before any sysop command. Sysop privilege is
/// therefore still decided in one place, by the command server, and this
/// listener never grants it.
/// </para>
/// <para>
/// The default bind is loopback because an exposed node console is an open
/// door: anyone who reaches the port can read the node's tables and use its
/// commands. The limits are the same shape as the Winlink listener's - a fixed
/// number of sessions and an idle timeout - so a silent caller cannot hold a
/// slot forever.
/// </para>
/// </summary>
public sealed class TelnetServer : IAsyncDisposable
{
    /// <summary>Sessions allowed at once. A node console serves few.</summary>
    public const int DefaultMaximumSessions = 4;

    /// <summary>
    /// New connections allowed from one address in a minute. A caller that
    /// reconnects in a loop is a flood or a guess, and either way the node stops
    /// answering that address for the rest of the minute.
    /// </summary>
    public const int DefaultMaximumConnectsPerMinute = 10;

    /// <summary>How long a caller may go without typing anything.</summary>
    public static readonly TimeSpan DefaultIdleTimeout = TimeSpan.FromMinutes(15);

    private readonly ITelnetConsole _console;
    private readonly IPAddress _bind;
    private readonly int _requestedPort;
    private readonly int _maximumSessions;
    private readonly TimeSpan _idleTimeout;
    private readonly AdmissionWindow _admissions;
    private readonly Action<string>? _log;

    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _sessions = [];

    private TcpListener? _listener;
    private Task? _acceptLoop;
    private bool _stopped;

    /// <param name="console">Where a logged-in caller becomes a station.</param>
    /// <param name="bind">Address to listen on. Loopback unless the sysop says otherwise.</param>
    /// <param name="port">Port, or 0 for an ephemeral one (tests).</param>
    /// <param name="maximumSessions">Sessions allowed at once.</param>
    /// <param name="idleTimeout">How long a caller may stay silent.</param>
    /// <param name="maximumConnectsPerMinute">Connections allowed per address per minute.</param>
    /// <param name="log">Where to report what the listener is doing.</param>
    public TelnetServer(
        ITelnetConsole console,
        IPAddress bind,
        int port,
        int maximumSessions = DefaultMaximumSessions,
        TimeSpan? idleTimeout = null,
        int maximumConnectsPerMinute = DefaultMaximumConnectsPerMinute,
        Action<string>? log = null)
    {
        _console = console ?? throw new ArgumentNullException(nameof(console));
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

        _admissions = new AdmissionWindow(
            maximumConnectsPerMinute >= 1
                ? maximumConnectsPerMinute
                : throw new ArgumentOutOfRangeException(nameof(maximumConnectsPerMinute)),
            TimeSpan.FromMinutes(1));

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

        _log?.Invoke($"Telnet console listening on {_bind}:{Port}");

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
                _log?.Invoke($"Telnet console stopped accepting: {ex.Message}");
                return;
            }

            // One address may open a few connections a minute and no more: a
            // caller that reconnects in a loop is either broken or guessing.
            string origin = client.Client.RemoteEndPoint is IPEndPoint endpoint
                ? endpoint.Address.ToString()
                : "unknown";

            bool admitted = _admissions.TryAdmit(origin, DateTimeOffset.UtcNow);

            if (!admitted)
                _log?.Invoke($"Telnet console refused {origin}: more than " +
                    $"{_admissions.Maximum} connections in a minute");

            // A closed session must free its slot at once, not when the task is
            // next looked at, or a busy console could refuse a caller forever.
            bool room;
            lock (_sessions)
            {
                _sessions.RemoveAll(task => task.IsCompleted);
                room = _sessions.Count < _maximumSessions;
            }

            Task session = !admitted
                ? RefuseAsync(client, "Busy: too many connections. Try again shortly.\r\n")
                : room ? ServeAsync(client, cancellationToken) : RefuseAsync(client);

            lock (_sessions) _sessions.Add(session);
        }
    }

    private async Task RefuseAsync(TcpClient client, string message = "Busy: too many sessions.\r\n")
    {
        try
        {
            using (client)
            using (var stream = client.GetStream())
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                await WriteAsync(stream, message, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (
            ex is IOException or SocketException or ObjectDisposedException or OperationCanceledException)
        {
            // The caller went away before it could be told; nothing to do.
        }

        _log?.Invoke($"Telnet console refused a connection: {_maximumSessions} session(s) already live");
    }

    private async Task ServeAsync(TcpClient client, CancellationToken cancellationToken)
    {
        ITelnetStation? station = null;
        var writeGate = new SemaphoreSlim(1, 1);

        try
        {
            using (client)
            using (var stream = client.GetStream())
            {
                await WriteAsync(stream,
                    "QSPacket node console.\r\nType BYE to leave.\r\nCallsign :", cancellationToken)
                    .ConfigureAwait(false);

                string callsign = (await ReadLineAsync(stream, cancellationToken).ConfigureAwait(false))
                    .Trim().ToUpperInvariant();

                if (!LooksLikeCallsign(callsign))
                {
                    await WriteAsync(stream, "\r\nThat is not a callsign.\r\n", cancellationToken)
                        .ConfigureAwait(false);
                    _log?.Invoke("Telnet console refused a caller: invalid callsign");
                    return;
                }

                // Every write goes through this gate: the node may answer from
                // several threads, and interleaved fragments would look like
                // corruption to the operator.
                station = _console.Attach(callsign, text => SendToSocket(writeGate, stream, text));

                _log?.Invoke($"{callsign} logged in to the telnet console");

                var buffer = new byte[1024];

                while (true)
                {
                    int read = await ReadAsync(stream, buffer, cancellationToken).ConfigureAwait(false);
                    if (read == 0) break;

                    string text = Encoding.ASCII.GetString(buffer, 0, read);

                    // Echo as the characters arrive: the caller's terminal is in
                    // remote-echo mode, and silence reads as a dead console.
                    await WriteAsync(stream, FilterForEcho(text), cancellationToken).ConfigureAwait(false);

                    station.Receive(text);
                }
            }
        }
        catch (IdleTimeoutException)
        {
            _log?.Invoke($"Telnet console session closed after {_idleTimeout.TotalSeconds:0} s idle");
        }
        catch (OperationCanceledException)
        {
            // Shutting down.
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            _log?.Invoke($"Telnet console session ended: {ex.Message}");
        }
        catch (Exception ex)
        {
            // Anything else is a fault in the console rather than a caller
            // hanging up. Closing without a word leaves the operator looking at
            // a dead telnet prompt and the log empty, which is the one outcome
            // nobody can act on, so it is named.
            _log?.Invoke($"Telnet console session failed: {ex.GetType().Name}: {ex.Message}");
        }
        finally
        {
            station?.Detach();
            writeGate.Dispose();
            lock (_sessions) _sessions.RemoveAll(task => task.IsCompleted);
        }
    }

    /// <summary>
    /// Shows what the caller typed without echoing the line endings back: the
    /// terminal already moves the cursor for those, and echoing them would put
    /// a blank line between every command.
    /// </summary>
    private static string FilterForEcho(string text) =>
        new(text.Where(c => c is not ('\r' or '\n')).ToArray());

    /// <summary>
    /// Serializes writes for one session. A closed socket is an ordinary end of
    /// session: the node's reply is dropped rather than being allowed to kill
    /// the command that produced it.
    /// </summary>
    private static void SendToSocket(SemaphoreSlim gate, NetworkStream stream, string text)
    {
        if (text.Length == 0) return;

        gate.Wait();

        try
        {
            stream.Write(Encoding.ASCII.GetBytes(text), 0, Encoding.ASCII.GetByteCount(text));
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            // The caller has gone. The session loop notices on its next read.
        }
        finally
        {
            gate.Release();
        }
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
    /// Reads, but not forever. A silent caller is dropped after the idle
    /// timeout; a cancelled listener read stays a cancellation so shutdown is
    /// not mistaken for idleness.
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

    /// <summary>Raised by <see cref="ReadAsync"/> so a silent caller is not read as a shutdown.</summary>
    private sealed class IdleTimeoutException : Exception
    {
    }
}
