using System.Buffers;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace QSPacket.Core.Internet;

/// <summary>
/// A read-only status page over HTTP.
/// <para>
/// It is a convenience for a phone on the same bench, not a web application.
/// Two paths answer, one request per connection, and the listener is off
/// unless a sysop sets a port, so a node that was never configured has nothing
/// open. The bind is loopback by default; an address beyond loopback needs a
/// token, because a status page that names every station is a map of who is
/// about.
/// </para>
/// <para>
/// A plain <see cref="TcpListener"/> is used rather than HttpListener: on
/// Windows a prefix other than loopback needs an administrator URL
/// reservation, which would make the one setting a sysop wants (reach it from
/// the shack tablet) the one setting that needs elevation.
/// </para>
/// </summary>
public sealed class WebStatusServer : IAsyncDisposable
{
    /// <summary>Connections served at once. A status page is read by one person.</summary>
    public const int DefaultMaximumConnections = 4;

    /// <summary>How long a client may take to send its request.</summary>
    public static readonly TimeSpan DefaultRequestTimeout = TimeSpan.FromSeconds(5);

    /// <summary>
    /// The address a person types to read the page, or an empty string when no
    /// port is set. A wildcard bind is shown as loopback: a browser cannot open
    /// 0.0.0.0, and on this machine that is where the page answers.
    /// </summary>
    public static string Url(string bind, int port)
    {
        if (port is <= 0 or > 65535) return "";

        string host = bind.Trim();

        if (host.Length == 0 || host is "0.0.0.0" or "*" or "::" or "[::]")
            host = "127.0.0.1";

        // An IPv6 literal needs its brackets back in a URL.
        if (host.Contains(':') && !host.StartsWith('[')) host = $"[{host}]";

        return $"http://{host}:{port}/";
    }

    /// <summary>
    /// True when a bind address reaches only this machine. An empty box means
    /// the default, which is loopback; a wildcard or a named address does not.
    /// </summary>
    public static bool IsLoopbackBind(string bind)
    {
        string text = bind.Trim();

        if (text.Length == 0 || text.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return true;

        if (text is "0.0.0.0" or "*" or "::" or "[::]") return false;

        return IPAddress.TryParse(text.Trim('[', ']'), out IPAddress? address)
            && IPAddress.IsLoopback(address);
    }

    /// <summary>
    /// The largest request accepted. A status page needs one short line and a
    /// few headers; anything larger is a probe or a mistake.
    /// </summary>
    public const int MaxRequestBytes = 4096;

    private readonly IPAddress _bind;
    private readonly int _requestedPort;
    private readonly Func<WebStatusSnapshot> _snapshot;
    private readonly string? _token;
    private readonly int _maximumConnections;
    private readonly TimeSpan _requestTimeout;
    private readonly Action<string>? _log;

    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;
    private int _active;
    private bool _stopped;

    /// <param name="bind">The address to listen on. Loopback unless changed.</param>
    /// <param name="port">The port, or 0 to let the system choose one (tests).</param>
    /// <param name="snapshot">Builds what the page shows, once per request.</param>
    /// <param name="token">
    /// Required when the bind is not loopback. A blank token on a public
    /// address is refused in <see cref="Start"/> rather than served.
    /// </param>
    public WebStatusServer(
        IPAddress bind,
        int port,
        Func<WebStatusSnapshot> snapshot,
        string? token = null,
        int maximumConnections = DefaultMaximumConnections,
        TimeSpan? requestTimeout = null,
        Action<string>? log = null)
    {
        _bind = bind ?? throw new ArgumentNullException(nameof(bind));
        _requestedPort = port;
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _token = string.IsNullOrWhiteSpace(token) ? null : token.Trim();
        _maximumConnections = Math.Max(1, maximumConnections);
        _requestTimeout = requestTimeout ?? DefaultRequestTimeout;
        _log = log;
    }

    /// <summary>The port actually bound, which matters when 0 was asked for.</summary>
    public int Port { get; private set; }

    /// <summary>True when this listener needs a token on every request.</summary>
    public bool RequiresToken => !IPAddress.IsLoopback(_bind);

    public void Start()
    {
        if (_listener is not null) return;

        if (!IPAddress.IsLoopback(_bind) && _token is null)
        {
            throw new InvalidOperationException(
                "A status page outside loopback needs WEBTOKEN. Without one, anyone who " +
                "reaches the port can read this node's stations and counters.");
        }

        var listener = new TcpListener(_bind, _requestedPort);
        listener.Start();

        _listener = listener;
        Port = ((IPEndPoint)listener.LocalEndpoint).Port;
        _cts = new CancellationTokenSource();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    private async Task AcceptLoopAsync(TcpListener listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            TcpClient client;

            try
            {
                client = await listener.AcceptTcpClientAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException)
            {
                // The listener was closed under us; the stop path handles the rest.
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            if (Interlocked.Increment(ref _active) > _maximumConnections)
            {
                Interlocked.Decrement(ref _active);
                client.Dispose();
                continue;
            }

            _ = Task.Run(async () =>
            {
                try
                {
                    await ServeAsync(client, token).ConfigureAwait(false);
                }
                finally
                {
                    Interlocked.Decrement(ref _active);
                }
            });
        }
    }

    private async Task ServeAsync(TcpClient client, CancellationToken token)
    {
        using (client)
        {
            client.NoDelay = true;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeout.CancelAfter(_requestTimeout);

            try
            {
                await HandleAsync(client.GetStream(), timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // A client that connects and says nothing is common enough that
                // it is not worth a log line. The socket closes with the using.
            }
            catch (IOException)
            {
                // The client went away mid-answer. Nothing to do.
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    private async Task HandleAsync(NetworkStream stream, CancellationToken token)
    {
        string? request = await ReadRequestAsync(stream, token).ConfigureAwait(false);

        if (request is null)
        {
            // Either the limit was passed or the client never finished. In both
            // cases the answer is the same: say nothing it can use, close.
            return;
        }

        string[] lines = request.Replace("\r\n", "\n").Split('\n', StringSplitOptions.None);
        string[] parts = lines[0].Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length < 2)
        {
            await WriteAsync(stream, 400, "Bad Request", WebStatusPage.HtmlContentType,
                Minimal("Bad Request"), headOnly: false, token).ConfigureAwait(false);
            return;
        }

        string method = parts[0].ToUpperInvariant();
        string target = parts[1];

        if (method is not ("GET" or "HEAD"))
        {
            await WriteAsync(stream, 405, "Method Not Allowed", WebStatusPage.HtmlContentType,
                Minimal("Only GET and HEAD are answered."), headOnly: false, token,
                extraHeaders: "Allow: GET, HEAD\r\n").ConfigureAwait(false);
            return;
        }

        if (RequiresToken && !HasToken(lines, target))
        {
            await WriteAsync(stream, 401, "Unauthorized", WebStatusPage.HtmlContentType,
                Minimal("A token is needed. Send it as the X-Web-Token header."),
                headOnly: false, token).ConfigureAwait(false);
            return;
        }

        string path = target;
        int query = path.IndexOf('?');
        if (query >= 0) path = path[..query];

        WebStatusSnapshot snapshot = _snapshot();
        bool headOnly = method == "HEAD";

        switch (path)
        {
            case "/":
                await WriteAsync(stream, 200, "OK", WebStatusPage.HtmlContentType,
                    WebStatusPage.Html(snapshot), headOnly, token).ConfigureAwait(false);
                break;

            case "/status.json":
                await WriteAsync(stream, 200, "OK", WebStatusPage.JsonContentType,
                    WebStatusPage.Json(snapshot), headOnly, token).ConfigureAwait(false);
                break;

            default:
                await WriteAsync(stream, 404, "Not Found", WebStatusPage.HtmlContentType,
                    Minimal("There is nothing at that address."), headOnly, token).ConfigureAwait(false);
                break;
        }
    }

    /// <summary>
    /// Reads the request line and headers. Null means the request was too large
    /// or ended early.
    /// </summary>
    private static async Task<string?> ReadRequestAsync(NetworkStream stream, CancellationToken token)
    {
        var buffer = new ArrayBufferWriter<byte>(1024);
        var chunk = new byte[512];
        int headerEnd = -1;

        while (headerEnd < 0)
        {
            int read = await stream.ReadAsync(chunk, token).ConfigureAwait(false);
            if (read <= 0) return null;

            buffer.Write(chunk.AsSpan(0, read));

            if (buffer.WrittenCount > MaxRequestBytes) return null;

            ReadOnlySpan<byte> written = buffer.WrittenSpan;
            headerEnd = written.IndexOf("\r\n\r\n"u8);
            if (headerEnd < 0) headerEnd = written.IndexOf("\n\n"u8);
        }

        return Encoding.ASCII.GetString(buffer.WrittenSpan[..headerEnd]);
    }

    /// <summary>
    /// True when the request carries the right token, in a header or in the
    /// query. The header is preferred; the query is there for a browser.
    /// </summary>
    private bool HasToken(string[] lines, string target)
    {
        if (_token is null) return true;

        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0) continue;

            if (lines[i][..colon].Trim().Equals("X-Web-Token", StringComparison.OrdinalIgnoreCase)
                && lines[i][(colon + 1)..].Trim() == _token)
            {
                return true;
            }
        }

        int mark = target.IndexOf('?');
        if (mark < 0) return false;

        foreach (string pair in target[(mark + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int equals = pair.IndexOf('=');
            if (equals <= 0) continue;

            string name = pair[..equals];
            if (name is "t" or "token"
                && Uri.UnescapeDataString(pair[(equals + 1)..]) == _token)
            {
                return true;
            }
        }

        return false;
    }

    private static async Task WriteAsync(
        NetworkStream stream, int status, string reason, string contentType, string body,
        bool headOnly, CancellationToken token, string extraHeaders = "")
    {
        byte[] bytes = Encoding.UTF8.GetBytes(body);

        var head = new StringBuilder(256);
        head.Append("HTTP/1.1 ").Append(status).Append(' ').Append(reason).Append("\r\n");
        head.Append("Content-Type: ").Append(contentType).Append("\r\n");
        head.Append("Content-Length: ").Append(bytes.Length).Append("\r\n");
        head.Append("Cache-Control: no-store\r\n");
        head.Append("X-Content-Type-Options: nosniff\r\n");
        head.Append(extraHeaders);
        head.Append("Connection: close\r\n\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(head.ToString()), token).ConfigureAwait(false);

        if (!headOnly)
        {
            await stream.WriteAsync(bytes, token).ConfigureAwait(false);
        }

        await stream.FlushAsync(token).ConfigureAwait(false);
    }

    private static string Minimal(string sentence) =>
        "<!doctype html>\n<html lang=\"en\"><head><meta charset=\"utf-8\"><title>QSPacket</title></head>" +
        "<body><p>" + WebStatusPage.Esc(sentence) + "</p></body></html>\n";

    /// <summary>Stops the listener and waits for the accept loop to end.</summary>
    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;

        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }

        try { _listener?.Stop(); } catch (SocketException) { }

        if (_acceptLoop is not null)
        {
            try { await _acceptLoop.ConfigureAwait(false); } catch { /* it was asked to stop */ }
            _acceptLoop = null;
        }

        _listener = null;
        _cts?.Dispose();
        _cts = null;

        _log?.Invoke("Status page closed.");
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);
}
