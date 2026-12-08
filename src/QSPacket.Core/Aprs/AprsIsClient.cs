using System.Net.Sockets;
using System.Text;

namespace QSPacket.Core.Aprs;

/// <summary>
/// A connection to an APRS-IS server: the internet side of an APRS gateway.
/// <para>
/// APRS-IS is a line protocol, not an API. A client connects, sends one login
/// line, then reads packets as TNC2 text and writes packets back as the same
/// text. There is no handshake to negotiate and no schema to version, which is
/// why this is a socket reader rather than an HTTP client.
/// </para>
/// <para>
/// The connection is kept up in the background and re-established with a
/// bounded backoff. A server that is down must not stop the node answering its
/// radio: the RF side simply stops gating until the link returns, and the
/// sysop's console says so.
/// </para>
/// </summary>
public sealed class AprsIsClient : IAsyncDisposable
{
    /// <summary>The longest line the network carries. Anything longer is refused.</summary>
    public const int MaxLineLength = AprsPacket.MaxTnc2Length;

    /// <summary>How long to wait after the first failed connection.</summary>
    public static readonly TimeSpan MinimumBackoff = TimeSpan.FromSeconds(5);

    /// <summary>The longest wait between attempts, so a dead server is retried.</summary>
    public static readonly TimeSpan MaximumBackoff = TimeSpan.FromMinutes(1);

    private readonly string _host;
    private readonly int _port;
    private readonly string _callsign;
    private readonly int _passcode;
    private readonly string _filter;
    private readonly string _software;
    private readonly string _version;
    private readonly Action<string>? _log;

    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private Task? _loop;
    private TcpClient? _client;
    private string _lastComment = "";

    /// <param name="host">The server, e.g. rotate.aprs2.net.</param>
    /// <param name="port">Its port. 14580 is the filtered, user-defined port.</param>
    /// <param name="callsign">
    /// The station's own callsign. The SSID is not part of the login: APRS-IS
    /// validates the base call, so the hash and the login both use it.
    /// </param>
    /// <param name="passcode">
    /// The code from <see cref="AprsPasscode.Of"/>, or -1 for a receive-only
    /// login. A verification code is what lets the client inject packets.
    /// </param>
    /// <param name="filter">An APRS-IS filter expression, or empty for the default feed.</param>
    /// <param name="software">The software name reported in the login line.</param>
    /// <param name="version">The version reported alongside it.</param>
    /// <param name="log">Where connection and comment lines go, for the sysop's console.</param>
    public AprsIsClient(
        string host,
        int port,
        string callsign,
        int passcode,
        string filter = "",
        string software = "QSPacket",
        string version = "0.1",
        Action<string>? log = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("An APRS-IS host is required.", nameof(host));

        if (port is <= 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), "APRS-IS needs a TCP port.");

        string call = AprsPasscode.BaseCall(callsign);

        if (call.Length == 0)
            throw new ArgumentException("An APRS-IS callsign is required.", nameof(callsign));

        _host = host.Trim();
        _port = port;
        _callsign = call;
        _passcode = passcode;
        _filter = OneLine(filter, nameof(filter));
        _software = OneLine(software, nameof(software));
        _version = OneLine(version, nameof(version));
        _log = log;
    }

    /// <summary>The exact line the server will receive when the link comes up.</summary>
    public string LoginLine
    {
        get
        {
            string login = $"user {_callsign} pass {_passcode} vers {_software} {_version}";

            return _filter.Length > 0 ? $"{login} filter {_filter}" : login;
        }
    }

    /// <summary>What the link is doing, in words for the console.</summary>
    public string Status { get; private set; } = "not started";

    /// <summary>True while the server link is up.</summary>
    public bool IsConnected => Status == "connected";

    /// <summary>The last failure, or null when nothing has failed since the last connect.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// One packet line from the server, already trimmed of its line ending.
    /// Comment and keepalive lines are not raised: they are the server talking,
    /// not a packet, and gating one onto the air would be a fault.
    /// </summary>
    public event Action<string>? PacketReceived;

    /// <summary>Starts the background connection. Safe to call twice.</summary>
    public void Start()
    {
        if (_loop is not null || _cts.IsCancellationRequested) return;

        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        TimeSpan backoff = MinimumBackoff;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient { NoDelay = true };

                await client.ConnectAsync(_host, _port, cancellationToken).ConfigureAwait(false);

                _client = client;

                using NetworkStream stream = client.GetStream();

                await WriteLineAsync(stream, LoginLine, cancellationToken).ConfigureAwait(false);

                Status = "connected";
                LastError = null;
                _lastComment = "";
                backoff = MinimumBackoff;

                _log?.Invoke($"APRS-IS: connected to {_host}:{_port} as {_callsign}");

                await ReadLoopAsync(stream, cancellationToken).ConfigureAwait(false);

                if (!cancellationToken.IsCancellationRequested)
                {
                    LastError = "the server closed the connection";
                    _log?.Invoke("APRS-IS: the server closed the connection");
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (
                ex is SocketException or IOException or ObjectDisposedException)
            {
                LastError = ex.Message;
                _log?.Invoke($"APRS-IS: {ex.Message}");
            }
            finally
            {
                _client = null;

                if (!cancellationToken.IsCancellationRequested) Status = "reconnecting";
            }

            try
            {
                await Task.Delay(backoff, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            backoff = TimeSpan.FromSeconds(
                Math.Min(MaximumBackoff.TotalSeconds, backoff.TotalSeconds * 2));
        }

        Status = "stopped";
    }

    private async Task ReadLoopAsync(NetworkStream stream, CancellationToken cancellationToken)
    {
        // Stop can dispose the socket between the connect returning and this
        // call, and a StreamReader cannot be built on a dead stream. That is a
        // shutdown, not a fault, so the loop ends quietly instead of throwing.
        if (cancellationToken.IsCancellationRequested) return;

        StreamReader reader;
        try
        {
            reader = new StreamReader(stream, Encoding.ASCII, false, 4096, leaveOpen: true);
        }
        catch (Exception ex) when (ex is ArgumentException or ObjectDisposedException or IOException)
        {
            return;
        }

        using var readerScope = reader;

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

            if (line is null) return;
            if (line.Length == 0) continue;

            if (line.Length > MaxLineLength)
            {
                _log?.Invoke(
                    $"APRS-IS: dropped a {line.Length}-character line (limit {MaxLineLength})");
                continue;
            }

            if (line[0] == '#')
            {
                // Keepalives arrive every few seconds and repeat verbatim. A
                // console that prints them is unreadable, so only a change in
                // what the server is saying is worth a line.
                if (!string.Equals(line, _lastComment, StringComparison.Ordinal))
                {
                    _lastComment = line;
                    _log?.Invoke($"APRS-IS: {line}");
                }

                continue;
            }

            try
            {
                PacketReceived?.Invoke(line);
            }
            catch (Exception ex)
            {
                // A subscriber's fault must not drop the feed: one bad handler
                // would otherwise take the gateway down for every station.
                _log?.Invoke($"APRS-IS: a packet handler failed: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Sends one packet line to the server. Returns false when the link is down
    /// or the line is not something APRS-IS would accept; a gateway must not
    /// queue internet packets for later, because a stale position is worse than
    /// no position.
    /// </summary>
    public async Task<bool> SendAsync(string tnc2Line, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(tnc2Line)) return false;

        string line = tnc2Line.TrimEnd('\r', '\n');

        if (line.Length == 0 || line[0] == '#') return false;

        if (line.Length > MaxLineLength)
        {
            _log?.Invoke($"APRS-IS: not sending a {line.Length}-character line (limit {MaxLineLength})");
            return false;
        }

        foreach (char c in line)
        {
            if (c is < ' ' or > '~')
            {
                _log?.Invoke("APRS-IS: not sending a line with control characters in it");
                return false;
            }
        }

        TcpClient? client = _client;
        if (client is null || !client.Connected) return false;

        try
        {
            await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await WriteLineAsync(client.GetStream(), line, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            return true;
        }
        catch (Exception ex) when (
            ex is IOException or SocketException or ObjectDisposedException or InvalidOperationException)
        {
            LastError = ex.Message;
            _log?.Invoke($"APRS-IS: sending failed: {ex.Message}");
            return false;
        }
    }

    /// <summary>Stops the background loop and closes the link.</summary>
    public async Task StopAsync()
    {
        if (_loop is null) return;

        await _cts.CancelAsync().ConfigureAwait(false);

        // The read is waiting on the socket, not on the token, so closing the
        // client is what unblocks it.
        try { _client?.Close(); } catch (Exception) { /* already gone */ }

        try
        {
            await _loop.ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Expected during shutdown.
        }

        _loop = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
        _writeLock.Dispose();
    }

    private static async Task WriteLineAsync(
        NetworkStream stream, string line, CancellationToken cancellationToken)
    {
        byte[] bytes = Encoding.ASCII.GetBytes(line + "\r\n");
        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The login line is space separated, so a value containing a line break or
    /// nothing at all would either truncate it or shift its fields.
    /// </summary>
    private static string OneLine(string? value, string parameter)
    {
        string trimmed = (value ?? "").Trim();

        if (trimmed.IndexOfAny(['\r', '\n']) >= 0)
            throw new ArgumentException("A login field cannot contain a line break.", parameter);

        return trimmed;
    }
}
