using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The telnet console, exercised over real TCP sockets with a stand-in for the
/// node. What the console promises is narrow and testable: a caller logs in
/// with a callsign, its lines arrive at the node, the node's replies arrive at
/// the socket, and leaving detaches it. The command surface itself is the same
/// one the RF tests already cover.
/// </summary>
public sealed class TelnetServerTests : IDisposable
{
    private readonly FakeConsole _console = new();
    private TelnetServer? _server;

    private async Task<TelnetServer> StartAsync(int maximumSessions = 4)
    {
        _server = new TelnetServer(
            _console, IPAddress.Loopback, 0, maximumSessions,
            idleTimeout: TimeSpan.FromSeconds(30));

        _server.Start();
        await Task.Yield();
        return _server;
    }

    private static async Task<TcpClient> ConnectAsync(TelnetServer server)
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, server.Port);
        return client;
    }

    private static async Task<string> ReadUntilAsync(
        NetworkStream stream, string marker, int timeoutMs = 5000)
    {
        var text = new StringBuilder();
        var one = new byte[1];

        using var timeout = new CancellationTokenSource(timeoutMs);

        while (!text.ToString().Contains(marker, StringComparison.Ordinal))
        {
            int read;
            try
            {
                read = await stream.ReadAsync(one, timeout.Token);
            }
            catch (OperationCanceledException)
            {
                break;
            }

            if (read == 0) break;
            text.Append((char)one[0]);
        }

        return text.ToString();
    }

    private static async Task<string> WaitForTextAsync(Task<string> read, string what)
    {
        string text = await read;

        Assert.True(text.Contains(what, StringComparison.Ordinal),
            $"expected '{what}' but the console sent '{text}'");

        return text;
    }

    [Fact]
    public async Task ACallerIsGreeted_AndAskedForACallsign()
    {
        var server = await StartAsync();

        using var client = await ConnectAsync(server);
        using var stream = client.GetStream();

        string greeting = await ReadUntilAsync(stream, "Callsign :");

        Assert.Contains("QSPacket node console", greeting);
        Assert.Contains("Callsign :", greeting);
        Assert.Empty(_console.Stations);
    }

    [Fact]
    public async Task ALoggedInCaller_BecomesAStation_AndHearsTheNodesReply()
    {
        var server = await StartAsync();

        using var client = await ConnectAsync(server);
        using var stream = client.GetStream();

        await ReadUntilAsync(stream, "Callsign :");

        await stream.WriteAsync(Encoding.ASCII.GetBytes("W1ABC\r"));

        var station = await WaitForStationAsync();

        Assert.Equal("W1ABC", station.Callsign);
        Assert.True(station.PortNum >= NodeTelnetConsolePortFloor,
            $"console port {station.PortNum} could collide with a radio port");

        station.Send("Welcome to GB7TST");

        string reply = await WaitForTextAsync(ReadUntilAsync(stream, "GB7TST"), "GB7TST");

        Assert.Contains("Welcome to GB7TST", reply);
    }

    /// <summary>The node numbers real ports from 1, so a console must not.</summary>
    private const int NodeTelnetConsolePortFloor = 10_000;

    [Fact]
    public async Task TypedLines_ReachTheStation()
    {
        var server = await StartAsync();

        using var client = await ConnectAsync(server);
        using var stream = client.GetStream();

        await ReadUntilAsync(stream, "Callsign :");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("W1ABC\r"));

        var station = await WaitForStationAsync();

        await stream.WriteAsync(Encoding.ASCII.GetBytes("NODES\r"));
        await WaitForAsync(() => station.Typed.Any(line => line.Contains("NODES", StringComparison.Ordinal)));

        Assert.Contains(station.Typed, line => line.Contains("NODES", StringComparison.Ordinal));
    }

    [Fact]
    public async Task AnInvalidCallsign_IsRefused_AndNoStationIsAttached()
    {
        var server = await StartAsync();

        using var client = await ConnectAsync(server);
        using var stream = client.GetStream();

        await ReadUntilAsync(stream, "Callsign :");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("NOTACALL\r"));

        string refusal = await ReadUntilAsync(stream, "not a callsign");

        Assert.Contains("not a callsign", refusal);
        Assert.Empty(_console.Stations);
    }

    [Fact]
    public async Task Disconnecting_DetachesTheStation()
    {
        var server = await StartAsync();

        var client = await ConnectAsync(server);
        var stream = client.GetStream();

        await ReadUntilAsync(stream, "Callsign :");
        await stream.WriteAsync(Encoding.ASCII.GetBytes("W1ABC\r"));

        var station = await WaitForStationAsync();

        stream.Dispose();
        client.Dispose();

        await WaitForAsync(() => station.Detached);
        Assert.True(station.Detached);
    }

    [Fact]
    public async Task TheSessionLimit_IsEnforced()
    {
        var server = await StartAsync(maximumSessions: 1);

        using var first = await ConnectAsync(server);
        using var firstStream = first.GetStream();
        await ReadUntilAsync(firstStream, "Callsign :");
        await firstStream.WriteAsync(Encoding.ASCII.GetBytes("W1ABC\r"));
        await WaitForStationAsync();

        using var second = await ConnectAsync(server);
        using var secondStream = second.GetStream();

        string refusal = await ReadUntilAsync(secondStream, "Busy");

        Assert.Contains("Busy", refusal);
        Assert.Single(_console.Stations);
    }

    /// <summary>The server answers asynchronously, so a test waits rather than assumes.</summary>
    private static async Task WaitForAsync(Func<bool> condition, int timeoutMs = 5000)
    {
        using var timeout = new CancellationTokenSource(timeoutMs);

        while (!condition())
        {
            if (timeout.IsCancellationRequested) break;
            try { await Task.Delay(20, timeout.Token); }
            catch (OperationCanceledException) { break; }
        }
    }

    private async Task<FakeConsole.Station> WaitForStationAsync()
    {
        using var timeout = new CancellationTokenSource(5000);

        while (_console.Stations.Count == 0)
        {
            if (timeout.IsCancellationRequested) break;
            try { await Task.Delay(20, timeout.Token); }
            catch (OperationCanceledException) { break; }
        }

        Assert.NotEmpty(_console.Stations);
        return _console.Stations[0];
    }

    public void Dispose()
    {
        try { _server?.StopAsync().GetAwaiter().GetResult(); } catch { /* best effort */ }
    }

    /// <summary>A stand-in node: records what it was told and writes on demand.</summary>
    private sealed class FakeConsole : ITelnetConsole
    {
        public List<Station> Stations { get; } = [];

        public ITelnetStation Attach(string callsign, Action<string> send)
        {
            var station = new Station(callsign, send);
            Stations.Add(station);
            return station;
        }

        public sealed class Station : ITelnetStation
        {
            private readonly Action<string> _send;

            public Station(string callsign, Action<string> send)
            {
                Callsign = callsign;
                _send = send;
            }

            public string Callsign { get; }

            /// <summary>Synthetic port, as the real adapter would allocate.</summary>
            public int PortNum { get; } = 10_001;

            public List<string> Typed { get; } = [];

            public bool Detached { get; private set; }

            public void Send(string text) => _send(text + "\r\n");

            public void Receive(string line) => Typed.Add(line);

            public void Detach() => Detached = true;
        }
    }

    /// <summary>
    /// One address must not open connections in a loop. The third connection in
    /// the same minute is refused, and the refusal says what happened.
    /// </summary>
    [Fact]
    public async Task TooManyConnectionsFromOneAddress_AreRefused()
    {
        _server = new TelnetServer(
            _console, IPAddress.Loopback, 0, maximumSessions: 4,
            idleTimeout: TimeSpan.FromSeconds(30), maximumConnectsPerMinute: 2);

        _server.Start();
        await Task.Yield();

        var first = await ConnectAsync(_server);
        using var firstStream = first.GetStream();
        await ReadUntilAsync(firstStream, "Callsign :");

        var second = await ConnectAsync(_server);
        using var secondStream = second.GetStream();
        await ReadUntilAsync(secondStream, "Callsign :");

        using var third = await ConnectAsync(_server);
        using var thirdStream = third.GetStream();

        string refusal = await ReadUntilAsync(thirdStream, "too many connections");

        Assert.Contains("too many connections", refusal);

        first.Dispose();
        second.Dispose();
    }

}
