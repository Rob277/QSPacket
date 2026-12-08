using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The ARDOP station against a fake ardopcf: two sockets, CR-terminated command
/// lines, and a byte stream. What is checked here is the host side of the
/// protocol - the modem's own ARQ behaviour needs a radio and is not something a
/// test can honestly claim.
/// </summary>
public class ArdopTests : IAsyncLifetime
{
    private const string Gateway = "GB7TST-10";
    private const string Local = "GB7TST-1";

    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-ardop-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { /* a held handle is not worth failing a test over */ }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task InitialisesTheModemAndAnswersAnInboundConnect()
    {
        await using var modem = new FakeModem();
        modem.Start();

        var log = new List<string>();
        Action<string> record = message => { lock (log) log.Add(message); };

        await using ArdopGateway gateway = CreateGateway(modem, log);

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        // ardopcf has accepted a station; the gateway must speak first.
        await modem.SendLineAsync("CONNECTED N0CALL 2000");

        string greeting = await modem.ReadDataUntilAsync("\r");
        Assert.StartsWith("[PDN", greeting);
        Assert.True(gateway.IsInSession);

        // A Winlink client identifies itself and asks for forwarding. With an
        // empty mailbox the gateway has nothing to offer and closes with FQ.
        await modem.SendDataAsync("[Pat-0.13-B2FHM$]\rFF\r");
        string session = await modem.ReadDataUntilAsync("FQ");
        Assert.Contains("FQ", session);

        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());

        await modem.SendLineAsync("DISCONNECTED");
        await WaitForAsync(() => log.Any(line => line.Contains("with N0CALL")));
        await WaitForAsync(() => !gateway.IsInSession);
    }

    [Fact]
    public async Task IgnoresModemNoiseAndStillAcceptsTheNextConnect()
    {
        await using var modem = new FakeModem();
        modem.Start();

        await using ArdopGateway gateway = CreateGateway(modem);

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        // ardopcf chatters: faults, status prose, buffer levels and rejected
        // attempts all share the command socket. None of it may stop the
        // gateway from answering the station that does get through.
        await modem.SendLineAsync("BUFFER 0");
        await modem.SendLineAsync("STATUS CONNECT FAILED N0CALL");
        await modem.SendLineAsync("REJECTEDBUSY N0CALL");
        await modem.SendLineAsync("SOMETHINGNEW 1 2 3");

        await modem.SendLineAsync("CONNECTED N0CALL 500");

        string greeting = await modem.ReadDataUntilAsync("\r");
        Assert.StartsWith("[PDN", greeting);
        Assert.True(gateway.IsInSession);
    }

    [Fact]
    public async Task AModemDisconnectEndsTheSessionAndTheNextStationIsAnswered()
    {
        await using var modem = new FakeModem();
        modem.Start();

        await using ArdopGateway gateway = CreateGateway(modem, sessionIdle: TimeSpan.FromMinutes(3));

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        await modem.SendLineAsync("CONNECTED N0CALL 2000");
        await modem.ReadDataUntilAsync("\r");

        // The modem gives up on the link itself. The session must end then,
        // not three minutes later on the idle timer, or the next station waits.
        await modem.SendLineAsync("DISCONNECTED");
        await WaitForAsync(() => !gateway.IsInSession, 2000);

        modem.ResetReceived();
        await modem.SendLineAsync("CONNECTED W1ABC 500");

        string greeting = await modem.ReadDataUntilAsync("\r");
        Assert.StartsWith("[PDN", greeting);
    }

    [Fact]
    public async Task CallsOutAndReturnsTheLiveLink()
    {
        await using var modem = new FakeModem();
        modem.Start();

        await using ArdopGateway gateway = CreateGateway(modem);

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        Task<ArdopLink> call = gateway.CallAsync("N0CALL");

        Assert.Equal("ARQCALL N0CALL 2000", await modem.NextCommandAsync());

        await modem.SendLineAsync("CONNECTED N0CALL 2000");

        await using ArdopLink link = await call.WaitAsync(TimeSpan.FromSeconds(10));

        await link.WriteAsync(Encoding.ASCII.GetBytes("hello"));

        Assert.Equal("hello", await modem.ReadDataChunkAsync());

        await modem.SendDataAsync("world");

        var buffer = new byte[16];
        int read = await link.ReadAsync(buffer).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("world", Encoding.ASCII.GetString(buffer, 0, read));

        Task close = link.CloseAsync();
        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());
        await modem.SendLineAsync("DISCONNECTED");
        await close.WaitAsync(TimeSpan.FromSeconds(10));

        await WaitForAsync(() => !gateway.IsInSession);
    }

    [Fact]
    public async Task ReportsAFailedCallAndReleasesTheModem()
    {
        await using var modem = new FakeModem();
        modem.Start();

        await using ArdopGateway gateway = CreateGateway(modem);

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        Task<ArdopLink> call = gateway.CallAsync("N0CALL");

        Assert.Equal("ARQCALL N0CALL 2000", await modem.NextCommandAsync());
        await modem.SendLineAsync("STATUS CONNECT FAILED N0CALL");

        var error = await Assert.ThrowsAsync<IOException>(
            () => call.WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.Contains("N0CALL", error.Message);
        await WaitForAsync(() => !gateway.IsInSession);
    }

    [Fact]
    public async Task ReconnectsToTheModemAfterItDrops()
    {
        await using var modem = new FakeModem();
        modem.Start();

        await using ArdopGateway gateway = CreateGateway(
            modem, reconnectDelay: TimeSpan.FromMilliseconds(100));

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);
        Assert.True(gateway.IsRunning);

        // ardopcf is restarted: both sockets go away, and a new pair appears.
        await modem.DropAsync();
        await modem.WaitForConnectionAsync(2);

        await ExpectInitialisationAsync(modem);
        Assert.True(gateway.IsRunning);

        await modem.SendLineAsync("CONNECTED N0CALL 2000");
        string greeting = await modem.ReadDataUntilAsync("\r");
        Assert.StartsWith("[PDN", greeting);
    }

    [Fact]
    public async Task PollsAnotherWinlinkStationOverArdop()
    {
        await using var modem = new FakeModem();
        modem.Start();

        var log = new List<string>();
        Action<string> record = message => { lock (log) log.Add(message); };

        var local = new BbsStore(Path.Combine(_dir, "local.json"), Local);
        var remote = new BbsStore(Path.Combine(_dir, "remote.json"), Gateway);

        await using ArdopGateway gateway = CreateGateway(modem, log);

        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        var forwarding = new BbsForwardingService(local, Local);
        var client = new ArdopClient(gateway, forwarding, record);

        Task<BbsForwardResult> poll = client.PollAsync(Gateway);

        Assert.Equal($"ARQCALL {Gateway} 2000", await modem.NextCommandAsync());
        await modem.SendLineAsync($"CONNECTED {Gateway} 2000");

        // The far end is another QSPacket station: its gateway exchange plays
        // the answerer while our client plays the Winlink caller.
        var answerer = new RmsExchange(remote, Gateway, Local);
        var update = await answerer.StartAsync();
        await modem.SendDataAsync(ArdopLink.Describe(update.Chunks));

        var buffer = new byte[4096];

        while (!update.Complete)
        {
            string incoming = await modem.ReadDataChunkAsync();

            if (incoming.Length == 0)
            {
                throw new TimeoutException(
                    "The caller stopped before the B2F exchange finished. Log: " +
                    string.Join(" | ", log));
            }

            update = await answerer.ReceiveAsync(Encoding.ASCII.GetBytes(incoming));
            await modem.SendDataAsync(ArdopLink.Describe(update.Chunks));
        }

        // The caller closes only after its own B2F exchange finished, so this
        // is the moment to confirm the disconnect - not before, or the final
        // frame would be cancelled with the link.
        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());
        await modem.SendLineAsync("DISCONNECTED");

        BbsForwardResult result = await poll.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Null(result.Failure);
        Assert.True(result.Graceful);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Received);
    }

    [Fact]
    public async Task MailCrossesTheArdopBearerIntact()
    {
        await using var modem = new FakeModem();
        modem.Start();

        var local = new BbsStore(Path.Combine(_dir, "local.json"), Local);
        var remote = new BbsStore(Path.Combine(_dir, "remote.json"), Gateway);

        BbsMessage outgoing = await local.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "M0ABC",
            To = [Gateway],
            AtBbs = Gateway,
            Subject = "Over the air",
            Body = "line one\rline two",
            Attachments = [new BbsAttachment("note.txt", Encoding.ASCII.GetBytes("attached"))],
        });

        var log = new List<string>();
        await using ArdopGateway gateway = CreateGateway(modem, log);
        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        var client = new ArdopClient(
            gateway, new BbsForwardingService(local, Local),
            message => { lock (log) log.Add(message); });
        Task<BbsForwardResult> poll = client.PollAsync(Gateway);

        Assert.Equal($"ARQCALL {Gateway} 2000", await modem.NextCommandAsync());
        await modem.SendLineAsync($"CONNECTED {Gateway} 2000");

        // The far end is a real QSPacket gateway with its own mailbox.
        await DriveAnswererAsync(modem, new RmsExchange(remote, Gateway, Local));

        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());
        await modem.SendLineAsync("DISCONNECTED");

        BbsForwardResult result = await poll.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Null(result.Failure);
        Assert.True(result.Sent == 1,
            $"Sent={result.Sent} Received={result.Received} Graceful={result.Graceful}; " +
            string.Join(" | ", log));

        BbsMessage stored = Assert.Single(remote.All);
        Assert.Equal(outgoing.Mid, stored.Mid);
        Assert.Equal("Over the air", stored.Subject);
        Assert.Equal(outgoing.Body, stored.Body);
        Assert.Equal("attached",
            Encoding.ASCII.GetString(Assert.Single(stored.Attachments).Content));
    }

    [Fact]
    public async Task MailArrivesFromTheCalledStationOverArdop()
    {
        await using var modem = new FakeModem();
        modem.Start();

        var local = new BbsStore(Path.Combine(_dir, "local.json"), Local);
        var remote = new BbsStore(Path.Combine(_dir, "remote.json"), Gateway);

        await remote.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "M0ABC",
            To = [Local],
            Subject = "For you",
            Body = "answer body",
        });

        await using ArdopGateway gateway = CreateGateway(modem);
        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        var client = new ArdopClient(gateway, new BbsForwardingService(local, Local));
        Task<BbsForwardResult> poll = client.PollAsync(Gateway);

        Assert.Equal($"ARQCALL {Gateway} 2000", await modem.NextCommandAsync());
        await modem.SendLineAsync($"CONNECTED {Gateway} 2000");

        await DriveAnswererAsync(modem, new RmsExchange(remote, Gateway, Local));

        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());
        await modem.SendLineAsync("DISCONNECTED");

        BbsForwardResult result = await poll.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Null(result.Failure);
        Assert.Equal(0, result.Sent);
        Assert.Equal(1, result.Received);

        BbsMessage stored = Assert.Single(local.All);
        Assert.Equal("answer body", stored.Body);
        Assert.Equal("M0ABC", stored.From);
    }

    [Fact]
    public async Task AMessageAlreadyHeldIsNotStoredTwiceOverArdop()
    {
        await using var modem = new FakeModem();
        modem.Start();

        var local = new BbsStore(Path.Combine(_dir, "local.json"), Local);
        var remote = new BbsStore(Path.Combine(_dir, "remote.json"), Gateway);

        var held = new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "M0ABC",
            To = [Local],
            Mid = "1_GB7TST",
            Subject = "Already here",
            Body = "body",
        };

        await local.StoreAsync(held);

        await remote.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "M0ABC",
            To = [Local],
            Mid = "1_GB7TST",
            Subject = "Already here",
            Body = "body",
        });

        await using ArdopGateway gateway = CreateGateway(modem);
        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        var client = new ArdopClient(gateway, new BbsForwardingService(local, Local));
        Task<BbsForwardResult> poll = client.PollAsync(Gateway);

        Assert.Equal($"ARQCALL {Gateway} 2000", await modem.NextCommandAsync());
        await modem.SendLineAsync($"CONNECTED {Gateway} 2000");

        await DriveAnswererAsync(modem, new RmsExchange(remote, Gateway, Local));

        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());
        await modem.SendLineAsync("DISCONNECTED");

        BbsForwardResult result = await poll.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Null(result.Failure);
        Assert.Equal(0, result.Received);
        Assert.Single(local.All);
    }

    [Fact]
    public async Task ADroppedArdopSessionNeverClaimsMailWasDelivered()
    {
        await using var modem = new FakeModem();
        modem.Start();

        var local = new BbsStore(Path.Combine(_dir, "local.json"), Local);
        var remote = new BbsStore(Path.Combine(_dir, "remote.json"), Gateway);

        await local.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "M0ABC",
            To = [Gateway],
            AtBbs = Gateway,
            Subject = "Must not vanish",
            Body = "body",
        });

        await using ArdopGateway gateway = CreateGateway(modem);
        await gateway.StartAsync();
        await ExpectInitialisationAsync(modem);

        var log = new List<string>();
        var client = new ArdopClient(gateway, new BbsForwardingService(local, Local),
            message => { lock (log) log.Add(message); });
        Task<BbsForwardResult> poll = client.PollAsync(Gateway);

        Assert.Equal($"ARQCALL {Gateway} 2000", await modem.NextCommandAsync());
        await modem.SendLineAsync($"CONNECTED {Gateway} 2000");

        // The link dies before any of the B2F exchange finishes.
        await modem.SendLineAsync("DISCONNECTED");

        BbsForwardResult result = await poll.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(0, result.Sent);
        Assert.Empty(remote.All);
        Assert.Single(local.All);

        // Mail still queued means the next call must be able to deliver it.
        await WaitForAsync(() => !gateway.IsInSession);

        Task<BbsForwardResult> retry = client.PollAsync(Gateway);
        string next = await modem.NextCommandAsync();
        Assert.True(next == $"ARQCALL {Gateway} 2000",
            $"Expected ARQCALL, got {next}. Log: {string.Join(" | ", log)}");
        await modem.SendLineAsync($"CONNECTED {Gateway} 2000");

        await DriveAnswererAsync(modem, new RmsExchange(remote, Gateway, Local));

        Assert.Equal("DISCONNECT", await modem.NextCommandAsync());
        await modem.SendLineAsync("DISCONNECTED");

        BbsForwardResult second = await retry.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Null(second.Failure);
        Assert.Equal(1, second.Sent);
        Assert.Single(remote.All);
    }

    [Fact]
    public void RefusesToStartWithoutItsCallsign()
    {
        var service = new RmsService(
            new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway), Gateway, () => []);

        Assert.Throws<ArgumentException>(() => new ArdopGateway(
            service, " ", "127.0.0.1", 8515, 8516, 2000, busyBlock: true));
    }

    [Fact]
    public async Task ReportsAnUnreachableModemClearly()
    {
        var service = new RmsService(
            new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway), Gateway, () => []);

        // Nothing is listening on this port, so start-up must fail with a
        // message naming the socket rather than hanging or crashing the node.
        int commandPort = FreePort();
        int dataPort = FreePort();

        await using var gateway = new ArdopGateway(
            service, Gateway, "127.0.0.1", commandPort, dataPort, 2000, busyBlock: true);

        var error = await Assert.ThrowsAsync<IOException>(() => gateway.StartAsync());
        Assert.Contains(commandPort.ToString(), error.Message);
    }

    private ArdopGateway CreateGateway(
        FakeModem modem,
        List<string>? log = null,
        TimeSpan? sessionIdle = null,
        TimeSpan? reconnectDelay = null)
    {
        var service = new RmsService(
            new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway),
            Gateway,
            () => ["This is the gateway page."],
            log is null ? null : message => { lock (log) log.Add(message); });

        return new ArdopGateway(
            service, Gateway, "127.0.0.1", modem.CommandPort, modem.DataPort,
            bandwidth: 2000, busyBlock: true,
            log: log is null ? null : message => { lock (log) log.Add(message); },
            sessionIdle: sessionIdle ?? TimeSpan.FromSeconds(5),
            reconnectDelay: reconnectDelay);
    }

    /// <summary>
    /// Plays the far station: feeds the caller's bytes into a real gateway
    /// exchange and writes its replies back. This is what makes the mail tests
    /// end-to-end rather than a rehearsal of the modem.
    /// </summary>
    private static async Task DriveAnswererAsync(FakeModem modem, RmsExchange answerer)
    {
        RmsUpdate update = await answerer.StartAsync();
        await modem.SendDataAsync(ArdopLink.Concat(update.Chunks));

        int rounds = 0;

        while (!update.Complete)
        {
            byte[] incoming = await modem.ReadDataChunkBytesAsync();

            if (incoming.Length == 0)
                throw new TimeoutException("The caller went quiet before B2F finished.");

            update = await answerer.ReceiveAsync(incoming);
            await modem.SendDataAsync(ArdopLink.Concat(update.Chunks));

            if (++rounds > 500)
                throw new InvalidOperationException("The B2F exchange did not terminate.");
        }
    }

    private static async Task ExpectInitialisationAsync(FakeModem modem)
    {
        Assert.Equal("INITIALIZE", await modem.NextCommandAsync());
        Assert.Equal("PROTOCOLMODE ARQ", await modem.NextCommandAsync());
        Assert.Equal($"MYCALL {Gateway}", await modem.NextCommandAsync());
        Assert.Equal("ARQBW 2000MAX", await modem.NextCommandAsync());
        Assert.Equal("ARQTIMEOUT 120", await modem.NextCommandAsync());
        Assert.Equal("BUSYBLOCK TRUE", await modem.NextCommandAsync());
        Assert.Equal("LISTEN TRUE", await modem.NextCommandAsync());
    }

    private static int FreePort()
    {
        using var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }

    private static async Task WaitForAsync(Func<bool> condition, int milliseconds = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                Assert.Fail("Timed out waiting for the ARDOP station.");
            await Task.Delay(20);
        }
    }

    /// <summary>
    /// ardopcf's host interface, minimised: accept a command and a data socket,
    /// record the CR-terminated commands, let the test inject lines and data,
    /// and accept again if the node reconnects.
    /// </summary>
    private sealed class FakeModem : IAsyncDisposable
    {
        private readonly TcpListener _commandListener = new(IPAddress.Loopback, 0);
        private readonly TcpListener _dataListener = new(IPAddress.Loopback, 0);
        private readonly Channel<string> _commands = Channel.CreateUnbounded<string>();
        private readonly CancellationTokenSource _cts = new();
        private readonly StringBuilder _received = new();
        private readonly object _gate = new();

        private TaskCompletionSource _connectionChanged =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TcpClient? _commandClient;
        private TcpClient? _dataClient;
        private NetworkStream? _commandStream;
        private NetworkStream? _dataStream;
        private Task? _accept;
        private int _connections;

        public int CommandPort => ((IPEndPoint)_commandListener.LocalEndpoint).Port;

        public int DataPort => ((IPEndPoint)_dataListener.LocalEndpoint).Port;

        public void Start()
        {
            _commandListener.Start();
            _dataListener.Start();
            _accept = Task.Run(AcceptLoopAsync);
        }

        private async Task AcceptLoopAsync()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient command;
                TcpClient data;

                try
                {
                    command = await _commandListener.AcceptTcpClientAsync(_cts.Token);
                    data = await _dataListener.AcceptTcpClientAsync(_cts.Token);
                }
                catch (Exception) when (_cts.IsCancellationRequested)
                {
                    return;
                }

                lock (_gate)
                {
                    _commandClient = command;
                    _dataClient = data;
                    _commandStream = command.GetStream();
                    _dataStream = data.GetStream();
                    _connections++;
                    _connectionChanged.TrySetResult();
                    _connectionChanged = new TaskCompletionSource(
                        TaskCreationOptions.RunContinuationsAsynchronously);
                }

                await ReadCommandsAsync(command).ConfigureAwait(false);

                lock (_gate)
                {
                    _commandClient?.Dispose();
                    _dataClient?.Dispose();
                    _commandClient = null;
                    _dataClient = null;
                    _commandStream = null;
                    _dataStream = null;
                }
            }
        }

        private async Task ReadCommandsAsync(TcpClient client)
        {
            var buffer = new byte[256];
            var line = new StringBuilder();

            try
            {
                NetworkStream stream = client.GetStream();

                while (!_cts.IsCancellationRequested)
                {
                    int read = await stream.ReadAsync(buffer, _cts.Token);
                    if (read == 0) return;

                    for (int i = 0; i < read; i++)
                    {
                        if (buffer[i] == (byte)'\r')
                        {
                            if (line.Length > 0) await _commands.Writer.WriteAsync(line.ToString());
                            line.Clear();
                        }
                        else if (buffer[i] != (byte)'\n')
                        {
                            line.Append((char)buffer[i]);
                        }
                    }
                }
            }
            catch (Exception) when (_cts.IsCancellationRequested)
            {
                // Shutting down.
            }
            catch (Exception)
            {
                // This connection was dropped; the accept loop takes the next.
            }
        }

        /// <summary>Closes both sockets, as restarting ardopcf would.</summary>
        public async Task DropAsync()
        {
            TcpClient? command;
            TcpClient? data;

            lock (_gate)
            {
                command = _commandClient;
                data = _dataClient;
            }

            command?.Dispose();
            data?.Dispose();

            await Task.Delay(50);
        }

        public async Task WaitForConnectionAsync(int count, int milliseconds = 10000)
        {
            DateTime deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);

            while (true)
            {
                Task changed;

                lock (_gate)
                {
                    if (_connections >= count) return;
                    changed = _connectionChanged.Task;
                }

                TimeSpan left = deadline - DateTime.UtcNow;
                if (left <= TimeSpan.Zero)
                    throw new TimeoutException($"The fake modem never saw connection {count}.");

                await Task.WhenAny(changed, Task.Delay(left));
            }
        }

        public async Task<string> NextCommandAsync()
        {
            return await _commands.Reader.ReadAsync().AsTask()
                .WaitAsync(TimeSpan.FromSeconds(10));
        }

        public async Task SendLineAsync(string line)
        {
            NetworkStream stream = CurrentCommandStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes(line + "\r"));
            await stream.FlushAsync();
        }

        public Task SendDataAsync(string text) =>
            SendDataAsync(Encoding.ASCII.GetBytes(text));

        /// <summary>
        /// Sends session data the way ardopcf does: a 2-byte big-endian length,
        /// a three-character tag and the payload.
        /// </summary>
        public async Task SendDataAsync(ReadOnlyMemory<byte> data)
        {
            NetworkStream stream = CurrentDataStream();

            int length = data.Length + 3;
            byte[] framed = new byte[length + 2];
            framed[0] = (byte)(length >> 8);
            framed[1] = (byte)length;
            framed[2] = (byte)'A';
            framed[3] = (byte)'R';
            framed[4] = (byte)'Q';
            data.CopyTo(framed.AsMemory(5));

            await stream.WriteAsync(framed);
            await stream.FlushAsync();
        }

        public void ResetReceived()
        {
            lock (_gate) _received.Clear();
        }

        /// <summary>Reads everything the station sends until the marker appears.</summary>
        public async Task<string> ReadDataUntilAsync(string marker)
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var buffer = new byte[1024];

            while (!CurrentReceived().Contains(marker, StringComparison.Ordinal))
            {
                int read = await ReadChunkAsync(buffer, timeout.Token);

                if (read == 0) break;

                lock (_gate)
                    _received.Append(Encoding.ASCII.GetString(buffer, 0, read));
            }

            return CurrentReceived();
        }

        /// <summary>Reads one chunk of what the station sent, as text.</summary>
        public async Task<string> ReadDataChunkAsync()
        {
            byte[] bytes = await ReadDataChunkBytesAsync();
            string text = Encoding.ASCII.GetString(bytes);

            lock (_gate) _received.Append(text);
            return text;
        }

        /// <summary>
        /// Reads one chunk exactly as it arrived. B2F carries LZHUF-compressed
        /// objects with bytes above 127, so a text round trip would maul them.
        /// </summary>
        public async Task<byte[]> ReadDataChunkBytesAsync()
        {
            var buffer = new byte[8192];
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

            int read = await ReadChunkAsync(buffer, timeout.Token);
            return buffer.AsSpan(0, read).ToArray();
        }

        private readonly List<byte> _pendingHostData = new();

        private async Task<int> ReadChunkAsync(byte[] buffer, CancellationToken cancellationToken)
        {
            try
            {
                NetworkStream stream = CurrentDataStream();

                while (_pendingHostData.Count == 0)
                {
                    byte[] header = new byte[2];
                    await ReadExactlyAsync(stream, header, cancellationToken);

                    int length = (header[0] << 8) | header[1];
                    byte[] payload = new byte[length];
                    await ReadExactlyAsync(stream, payload, cancellationToken);

                    _pendingHostData.AddRange(payload);
                }

                int take = Math.Min(buffer.Length, _pendingHostData.Count);
                for (int i = 0; i < take; i++) buffer[i] = _pendingHostData[i];
                _pendingHostData.RemoveRange(0, take);

                return take;
            }
            catch (OperationCanceledException)
            {
                throw new TimeoutException(
                    $"The station sent nothing. It had sent: {CurrentReceived()}");
            }
        }

        private static async Task ReadExactlyAsync(
            NetworkStream stream, Memory<byte> buffer, CancellationToken cancellationToken)
        {
            int offset = 0;

            while (offset < buffer.Length)
            {
                int read = await stream.ReadAsync(buffer[offset..], cancellationToken);
                if (read == 0)
                    throw new IOException("The host closed the data socket.");

                offset += read;
            }
        }

        private string CurrentReceived()
        {
            lock (_gate) return _received.ToString();
        }

        private NetworkStream CurrentCommandStream()
        {
            lock (_gate)
            {
                return _commandStream
                    ?? throw new InvalidOperationException("The fake modem has no command connection.");
            }
        }

        private NetworkStream CurrentDataStream()
        {
            lock (_gate)
            {
                return _dataStream
                    ?? throw new InvalidOperationException("The fake modem has no data connection.");
            }
        }

        public async ValueTask DisposeAsync()
        {
            await _cts.CancelAsync();

            lock (_gate)
            {
                _commandClient?.Dispose();
                _dataClient?.Dispose();
            }

            _commandListener.Stop();
            _dataListener.Stop();

            if (_accept is not null)
            {
                try { await _accept.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception) { /* shutting down */ }
            }

            _cts.Dispose();
        }
    }
}
