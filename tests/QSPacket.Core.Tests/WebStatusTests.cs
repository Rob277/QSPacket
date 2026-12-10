using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The read-only status page: what it says, what it refuses, and what it never
/// says. Driven over a real loopback socket, because the point of the page is
/// that a stranger can reach it.
/// </summary>
public sealed class WebStatusTests
{
    private static WebStatusSnapshot Sample(
        string call = "W1ABC-7", string alias = "ABC", string locator = "FN20")
    {
        return new WebStatusSnapshot(
            call, alias, locator, "2 h 5 min",
            [
                new WebStatusPort(1, "2m", true, "up", 120, 240, 0),
                new WebStatusPort(2, "70cm", false, "no route to host", 0, 3, 7),
            ],
            [new WebStatusHeard("GB7TST", 1, "5 min ago")],
            12, 3,
            "2026-12-09",
            340, 510, 27, 4, 1, 9, 6, 1);
    }

    [Fact]
    public void The_page_defaults_to_off()
    {
        var config = new QspacketConfig();

        Assert.Equal(0, config.WebStatusPort);
        Assert.Equal("127.0.0.1", config.WebStatusBind);
        Assert.Equal("", config.WebStatusToken);
    }

    [Fact]
    public void The_page_holds_the_counts_and_the_state()
    {
        string html = WebStatusPage.Html(Sample());

        Assert.Contains("W1ABC-7", html);
        Assert.Contains("FN20", html);
        Assert.Contains("2 h 5 min", html);
        Assert.Contains("no route to host", html);
        Assert.Contains("GB7TST", html);
        Assert.Contains("12 held, 3 waiting to forward", html);
        Assert.Contains("6/1", html);            // forwards good/failed
        Assert.Contains("27", html);             // stations
        Assert.Contains("1 of 2 ports up", html);
        Assert.Contains("Read-only status page", html);
    }

    [Fact]
    public void The_page_carries_nothing_that_should_stay_on_this_computer()
    {
        string html = WebStatusPage.Html(Sample()) + WebStatusPage.Json(Sample());

        Assert.DoesNotContain("password", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("hash", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("note", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sysop", html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("token", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_call_sign_is_escaped_so_it_cannot_start_a_tag()
    {
        string html = WebStatusPage.Html(Sample(call: "<script>alert(1)</script>", alias: "A&B"));

        Assert.DoesNotContain("<script>", html);
        Assert.Contains("&lt;script&gt;", html);
        Assert.Contains("A&amp;B", html);
    }

    [Fact]
    public void An_empty_node_says_so_in_words()
    {
        string html = WebStatusPage.Html(new WebStatusSnapshot(
            "W1ABC-7", "", "", "1 s", [], [], 0, 0, "2026-12-09", 0, 0, 0, 0, 0, 0, 0, 0));

        Assert.Contains("No ports are configured.", html);
        Assert.Contains("No stations have been heard yet.", html);
    }

    [Fact]
    public async Task A_loopback_page_answers_without_a_token()
    {
        await using var server = Start(IPAddress.Loopback);
        string response = await Request(server.Port, "/");

        Assert.StartsWith("HTTP/1.1 200 OK", response);
        Assert.Contains("<h1>W1ABC-7</h1>", response);
    }

    [Fact]
    public async Task A_page_off_loopback_refuses_to_start_without_a_token()
    {
        await using var server = new WebStatusServer(IPAddress.Any, 0, () => Sample());

        var error = Assert.Throws<InvalidOperationException>(server.Start);
        Assert.Contains("WEBTOKEN", error.Message);
    }

    [Fact]
    public async Task A_page_off_loopback_asks_for_its_token()
    {
        await using var server = Start(IPAddress.Any, token: "hunter2-shack");

        string refused = await Request(server.Port, "/");
        Assert.StartsWith("HTTP/1.1 401", refused);

        string wrong = await Request(server.Port, "/", header: "X-Web-Token: nope");
        Assert.StartsWith("HTTP/1.1 401", wrong);

        string allowed = await Request(server.Port, "/",
            header: "X-Web-Token: hunter2-shack");
        Assert.StartsWith("HTTP/1.1 200", allowed);

        string viaQuery = await Request(server.Port, "/status.json?t=hunter2-shack");
        Assert.StartsWith("HTTP/1.1 200", viaQuery);
    }

    [Fact]
    public void A_public_page_gets_a_config_note()
    {
        var config = new QspacketConfig { WebStatusPort = 8080, WebStatusBind = "0.0.0.0" };

        var notes = ConfigNotes.Build(config, safeMode: false, modelMissing: false);

        Assert.Contains(notes, note => note.Id == "web-status-exposed");
    }

    [Fact]
    public async Task HEAD_answers_headers_and_no_body()
    {
        await using var server = Start(IPAddress.Loopback);
        string response = await Request(server.Port, "/", method: "HEAD");

        Assert.StartsWith("HTTP/1.1 200", response);
        Assert.Contains("Content-Type: text/html; charset=utf-8", response);
        Assert.EndsWith("\r\n\r\n", response);
    }

    [Fact]
    public async Task Only_GET_and_HEAD_are_answered()
    {
        await using var server = Start(IPAddress.Loopback);
        string response = await Request(server.Port, "/", method: "POST");

        Assert.StartsWith("HTTP/1.1 405", response);
        Assert.Contains("Allow: GET, HEAD", response);
    }

    [Fact]
    public async Task An_unknown_path_is_a_404()
    {
        await using var server = Start(IPAddress.Loopback);

        Assert.StartsWith("HTTP/1.1 404", await Request(server.Port, "/admin"));
        Assert.StartsWith("HTTP/1.1 404", await Request(server.Port, "/../qspacket.cfg"));
    }

    [Fact]
    public async Task The_answer_is_not_cached_and_is_labelled()
    {
        await using var server = Start(IPAddress.Loopback);
        string response = await Request(server.Port, "/");

        Assert.Contains("Cache-Control: no-store", response);
        Assert.Contains("X-Content-Type-Options: nosniff", response);
        Assert.Contains("Connection: close", response);
    }

    [Fact]
    public async Task The_json_form_carries_the_same_numbers()
    {
        await using var server = Start(IPAddress.Loopback);
        string response = await Request(server.Port, "/status.json");

        Assert.StartsWith("HTTP/1.1 200", response);
        Assert.Contains("application/json", response);
        Assert.Contains("\"nodeCall\": \"W1ABC-7\"", response);
        Assert.Contains("\"mailHeld\": 12", response);
    }

    [Fact]
    public async Task An_oversized_request_is_closed()
    {
        await using var server = Start(IPAddress.Loopback);

        string response = await Request(server.Port, new string('X', WebStatusServer.MaxRequestBytes + 100),
            complete: false, method: "GET");

        // Nothing useful goes back: the connection just ends.
        Assert.Equal("", response);
    }

    [Fact]
    public async Task A_client_that_says_nothing_is_closed()
    {
        await using var server = Start(IPAddress.Loopback,
            requestTimeout: TimeSpan.FromMilliseconds(300));

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        client.ReceiveTimeout = 5000;

        using var stream = client.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        string response = await reader.ReadToEndAsync();

        Assert.Equal("", response);
    }

    [Fact]
    public async Task Stopping_releases_the_port()
    {
        var server = Start(IPAddress.Loopback);
        int port = server.Port;

        await server.DisposeAsync();

        // If the port were still held, a second listener on it would fail.
        var again = new TcpListener(IPAddress.Loopback, port);
        again.Start();
        again.Stop();
    }

    [Fact]
    public void The_page_is_ascii_only()
    {
        string html = WebStatusPage.Html(Sample(call: "W1ABC-7", alias: "Café"));

        Assert.All(html, c => Assert.True(c < 128, $"non-ASCII character U+{(int)c:X4}"));
    }

    /// <summary>A server on a chosen bind, with the sample snapshot behind it.</summary>
    private static WebStatusServer Start(
        IPAddress bind, string? token = null, TimeSpan? requestTimeout = null)
    {
        var server = new WebStatusServer(bind, 0, () => Sample(), token, requestTimeout: requestTimeout);
        server.Start();
        return server;
    }

    /// <summary>
    /// Sends one request and reads the answer. Returns "" when the server says
    /// nothing and closes.
    /// </summary>
    private static async Task<string> Request(
        int port, string path, string? header = null, string method = "GET", bool complete = true)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);
        client.ReceiveTimeout = 5000;

        using var stream = client.GetStream();

        var text = new StringBuilder();
        text.Append(method).Append(' ').Append(path).Append(" HTTP/1.1\r\n");
        text.Append("Host: localhost\r\n");
        if (header is not null) text.Append(header).Append("\r\n");
        if (complete) text.Append("\r\n");

        await stream.WriteAsync(Encoding.ASCII.GetBytes(text.ToString()));

        using var reader = new StreamReader(stream, Encoding.ASCII);
        return await reader.ReadToEndAsync();
    }

    [Fact]
    public void The_address_is_the_one_a_browser_can_open()
    {
        Assert.Equal("", WebStatusServer.Url("127.0.0.1", 0));
        Assert.Equal("http://127.0.0.1:8090/", WebStatusServer.Url("127.0.0.1", 8090));
        Assert.Equal("http://192.0.2.10:8090/", WebStatusServer.Url("192.0.2.10", 8090));

        // A wildcard bind is not openable, and on this machine the page is on
        // loopback, so that is what the address says.
        Assert.Equal("http://127.0.0.1:8090/", WebStatusServer.Url("0.0.0.0", 8090));
        Assert.Equal("http://127.0.0.1:8090/", WebStatusServer.Url("", 8090));

        // An IPv6 literal needs its brackets in a URL.
        Assert.Equal("http://[::1]:8090/", WebStatusServer.Url("::1", 8090));
    }

    [Fact]
    public void A_bind_beyond_this_machine_is_not_loopback()
    {
        Assert.True(WebStatusServer.IsLoopbackBind(""));
        Assert.True(WebStatusServer.IsLoopbackBind("127.0.0.1"));
        Assert.True(WebStatusServer.IsLoopbackBind("localhost"));
        Assert.True(WebStatusServer.IsLoopbackBind("::1"));

        Assert.False(WebStatusServer.IsLoopbackBind("0.0.0.0"));
        Assert.False(WebStatusServer.IsLoopbackBind("192.0.2.10"));
        Assert.False(WebStatusServer.IsLoopbackBind("shack.example.net"));
    }
}
