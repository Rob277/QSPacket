using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The node host runs the node without a window: it opens the ports, starts
/// NET/ROM and the beacons on them, then the session layer and command server,
/// and it stops them in the order each one needs.
/// </summary>
public class NodeHostTests
{
    private static QspacketConfig Config(params PortConfig[] ports) => new()
    {
        NodeCall = "GB7TST",
        NodeAlias = "TSTNOD",
        Ports = [.. ports],
    };

    private static PortConfig InternalPort(int num = 1) => new()
    {
        PortNum = num,
        Id = "LOOP",
        Type = "INTERNAL",
        Protocol = "AX25",
    };

    [Fact]
    public async Task Start_opens_the_ports_and_starts_routing()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => Config(InternalPort()));

        var logs = new List<NodeHostLogEventArgs>();
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.True(host.IsRunning);
        Assert.NotNull(host.Ports);
        Assert.True(host.Ports!.IsPortRunning(1));
        Assert.NotNull(host.NetRom);
        Assert.NotNull(host.Beacons);
        Assert.Contains(logs, line => line.Message.Contains("NET/ROM routing started"));
        Assert.Contains(logs, line => line.Message == "Port 1: up");

        await host.DisposeAsync();

        Assert.False(host.IsRunning);
        Assert.Null(host.Ports);
        Assert.Null(host.NetRom);
        Assert.Null(host.Beacons);
    }

    /// <summary>
    /// A reload tears the session layer down before the ports, but routing has
    /// to let go of the ports first. Stopping routing on its own leaves the
    /// ports open.
    /// </summary>
    [Fact]
    public async Task Stopping_routing_leaves_the_ports_open()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => Config(InternalPort()));

        await host.StartAsync();
        await host.StopRoutingAsync();

        Assert.True(host.Ports!.IsPortRunning(1));
        Assert.Null(host.NetRom);
        Assert.Null(host.Beacons);
    }

    /// <summary>
    /// AXIPUDP is the master switch for internet linking, and a link it holds
    /// back must say so rather than look like broken hardware.
    /// </summary>
    [Fact]
    public async Task A_udp_link_is_held_back_when_axipudp_is_off()
    {
        var runtime = new NodeRuntime();
        var config = Config(new PortConfig
        {
            PortNum = 1,
            Id = "AXUDP",
            Type = "AXUDP",
            IpAddr = "127.0.0.1",
            UdpPort = 10093,
        });
        config.AxipUdpEnabled = false;

        await using var host = new NodeHost(runtime, () => config);

        var logs = new List<NodeHostLogEventArgs>();
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.False(host.Ports!.IsPortRunning(1));
        Assert.False(runtime.FindPort(1)!.IsActive);
        Assert.Contains("AXIPUDP is off", runtime.FindPort(1)!.StatusMessage);
        Assert.Contains(logs, line =>
            line.Severity == DiagnosticSeverity.Warning && line.Message.Contains("AXIPUDP is off"));
    }

    [Fact]
    public async Task Starting_twice_does_not_open_a_second_set_of_ports()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => Config(InternalPort()));

        await host.StartAsync();
        var ports = host.Ports;
        var netRom = host.NetRom;

        await host.StartAsync();

        Assert.Same(ports, host.Ports);
        Assert.Same(netRom, host.NetRom);
    }

    /// <summary>
    /// The session layer and the command server belong to the host, so a node
    /// can be run without a window. Stopping the node lets go of both.
    /// </summary>
    [Fact]
    public async Task Start_creates_the_session_layer_and_command_server()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => Config(InternalPort()));

        await host.StartAsync();

        Assert.NotNull(host.Sessions);
        Assert.NotNull(host.Commands);

        await host.StopAsync();

        Assert.Null(host.Sessions);
        Assert.Null(host.Commands);
    }

    /// <summary>
    /// The RF commands read routing through the command server. The host gives
    /// it the running NET/ROM service, or a NODES table at the prompt would
    /// look empty on a node that is routing.
    /// </summary>
    [Fact]
    public async Task The_command_server_can_see_routing()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => Config(InternalPort()));

        await host.StartAsync();

        Assert.NotNull(host.NetRom);
        Assert.Same(host.NetRom, host.Commands!.NetRom);
    }

    /// <summary>
    /// With no policy every station is admitted, and the node says so instead
    /// of looking licence-checked. Nothing is attached, because there is no
    /// database to check against. The ports are attached either way, so the node
    /// is not silent just because no database has been imported yet.
    /// </summary>
    [Fact]
    public async Task Without_a_policy_stations_are_not_licence_checked()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => Config(InternalPort()));

        var logs = new List<NodeHostLogEventArgs>();
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.False(host.Sessions!.IsEnforcing);
        Assert.Equal(1, host.Sessions.ActivePortCount);
        Assert.Contains(logs, line =>
            line.Severity == DiagnosticSeverity.Warning &&
            line.Message.Contains("not licence-checked"));
    }

    /// <summary>
    /// The mailbox starts with the node and is handed to the command server, so
    /// a station dialling the BBS call is answered without the window's help.
    /// </summary>
    [Fact]
    public async Task The_mailbox_starts_before_any_port_is_attached()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-mailbox-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            ];

            var runtime = new NodeRuntime();
            var order = new List<string>();

            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
                OnSessionsCreated = () =>
                {
                    order.Add("mailbox");
                    return Task.CompletedTask;
                },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            var changes = 0;
            host.MailboxChanged += (_, _) => changes++;

            await host.StartAsync();

            Assert.NotNull(host.Mailbox);
            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.Same(host.Mailbox.Bbs, host.Commands!.Bbs);
            Assert.Same(host.Mailbox.Forwarding, host.Commands.BbsForwarding);
            Assert.Equal("running", host.Mailbox.Status);
            Assert.Equal(0, host.Mailbox.MessageCount);
            Assert.Equal(1, changes);
            Assert.Equal(["mailbox"], order);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// The gateway shares the mailbox the BBS uses. With the switch on it is
    /// reachable through the command server; with it off the node says so and
    /// leaves the prompt without an RMS service.
    /// </summary>
    [Fact]
    public async Task The_rms_gateway_follows_its_switch()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-rms-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
                new ApplicationConfig { Callsign = "GB7TST-10", Alias = "RMS" },
            ];
            config.WinlinkRmsEnabled = true;

            var runtime = new NodeRuntime();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using (var host = new NodeHost(runtime, () => config, options))
            {
                await host.StartAsync();

                Assert.NotNull(host.Commands!.Rms);
                Assert.Same(host.Commands.Rms, host.Mailbox!.Rms);
                Assert.NotNull(host.Mailbox.Store);
                Assert.Equal(0, host.Mailbox.Store!.Count);
            }

            config.WinlinkRmsEnabled = false;

            var second = new NodeRuntime();
            await using (var host = new NodeHost(second, () => config, options))
            {
                await host.StartAsync();

                Assert.Null(host.Commands!.Rms);
                Assert.NotNull(host.Mailbox!.Bbs);
            }
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// Stopping the node lets go of the mailbox and clears the command server's
    /// hooks, so a stopped node cannot answer with a dead service.
    /// </summary>
    [Fact]
    public async Task Stopping_the_node_releases_the_mailbox()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-stop-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            ];

            var runtime = new NodeRuntime();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            await host.StartAsync();

            var commands = host.Commands!;
            await host.StopSessionsAsync();

            Assert.Null(host.Mailbox);
            Assert.Null(commands.Bbs);
            Assert.Null(commands.BbsForwarding);
            Assert.Null(commands.Rms);
            Assert.True(host.Ports!.IsPortRunning(1));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// The chat room and the internet services start with the node and are
    /// handed to the command server, so WX, PROP and CHAT answer without the
    /// window. The DX feed is opened only when its switch is on.
    /// </summary>
    [Fact]
    public async Task The_chat_room_and_internet_services_start_with_the_node()
    {
        var config = Config(InternalPort());
        config.Applications =
        [
            new ApplicationConfig { Callsign = "GB7TST-2", Alias = "CHAT" },
            new ApplicationConfig { Callsign = "GB7TST-3", Alias = "DX" },
        ];

        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => config);

        await host.StartAsync();

        Assert.NotNull(host.Chat);
        Assert.Same(host.Chat, host.Commands!.Chat);
        Assert.Equal("running", host.ChatStatus);
        Assert.NotNull(host.Weather);
        Assert.Same(host.Weather, host.Commands.Weather);
        Assert.NotNull(host.Propagation);
        Assert.Same(host.Propagation, host.Commands.Propagation);
        Assert.Null(host.Dx);
        Assert.Null(host.Commands.Dx);
    }

    /// <summary>
    /// The DX feed holds a TCP connection, so it opens only with its switch on
    /// and a host, and it is closed when the node stops.
    /// </summary>
    [Fact]
    public async Task The_dx_feed_follows_its_switch_and_closes_on_stop()
    {
        var config = Config(InternalPort());
        config.Applications =
        [
            new ApplicationConfig { Callsign = "GB7TST-3", Alias = "DX" },
        ];
        config.DxClusterEnabled = true;
        config.DxClusterHost = "127.0.0.1";
        config.DxClusterPort = 1;

        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => config);

        await host.StartAsync();

        Assert.NotNull(host.Dx);
        Assert.Same(host.Dx, host.Commands!.Dx);

        var commands = host.Commands;
        await host.StopSessionsAsync();

        Assert.Null(host.Dx);
        Assert.Null(host.Chat);
        Assert.Null(host.Weather);
        Assert.Null(host.Propagation);
        Assert.Null(commands.Dx);
        Assert.Null(commands.Chat);
        Assert.Null(commands.Weather);
        Assert.Null(commands.Propagation);
        Assert.True(host.Ports!.IsPortRunning(1));
    }

    // ------------------------------------------------------------ net services

    private static int FreeTcpPort()
    {
        var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        probe.Start();
        int port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static int FreeUdpPort()
    {
        var probe = new System.Net.Sockets.UdpClient(
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        int port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Close();
        return port;
    }

    private sealed class CapturingMapTransport : QSPacket.Core.Internet.INodeMapTransport
    {
        public string Description => "map.test:81";
        public List<byte[]> Datagrams { get; } = [];

        public Task SendAsync(ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken)
        {
            lock (Datagrams) Datagrams.Add(datagram.ToArray());
            return Task.CompletedTask;
        }
    }

    /// <summary>
    /// The telnet console is a socket the host opens, so a caller reaches the
    /// node prompt without a window. Off, it opens nothing.
    /// </summary>
    [Fact]
    public async Task The_telnet_console_follows_its_switch()
    {
        var config = Config(InternalPort());
        config.TelnetEnabled = true;
        config.TelnetBind = "127.0.0.1";
        config.TelnetPort = FreeTcpPort();

        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => config);
        await host.StartAsync();

        Assert.NotNull(host.TelnetConsole);
        Assert.Equal(config.TelnetPort, host.TelnetConsole!.Port);

        using var client = new System.Net.Sockets.TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, host.TelnetConsole.Port);

        await host.StopSessionsAsync();

        Assert.Null(host.TelnetConsole);
        Assert.True(host.Ports!.IsPortRunning(1));

        var off = Config(InternalPort());
        off.TelnetPort = FreeTcpPort();

        await using var second = new NodeHost(new NodeRuntime(), () => off);
        await second.StartAsync();

        Assert.Null(second.TelnetConsole);
    }

    /// <summary>
    /// The APRS gateway is wired by the host: the client logs in to the
    /// configured server, and a frame raised on the port reaches the bridge.
    /// The server here is a local listener, so nothing leaves the machine.
    /// </summary>
    [Fact]
    public async Task The_aprs_gateway_connects_and_hears_port_frames()
    {
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        int serverPort = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;

        var config = Config(InternalPort());
        config.AprsIsGateEnabled = true;
        config.AprsIsHost = "127.0.0.1";
        config.AprsIsPort = serverPort;
        config.AprsRfPort = 1;
        config.AprsIsFilter = "";

        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => config);
        await host.StartAsync();

        Assert.NotNull(host.AprsIs);
        Assert.NotNull(host.AprsBridge);

        using var accepted = await listener
            .AcceptTcpClientAsync()
            .WaitAsync(TimeSpan.FromSeconds(10));
        using var stream = accepted.GetStream();
        using var reader = new System.IO.StreamReader(stream, System.Text.Encoding.ASCII);

        string? login = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("user GB7TST ", login ?? "");

        // A UI frame addressed to APRS on the gated port is handed to the
        // bridge, which sends it up the internet link.
        Assert.True(QSPacket.Core.Aprs.AprsPacket.TryParse(
            "N0CALL>APRS,WIDE1-1:!4903.50N/07201.75W-Test packet", out var packet));
        byte[] frame = packet.ToAx25().ToBytes();

        Task<string?> readLine = reader.ReadLineAsync();
        host.Ports!.RaiseFrameReceivedForTest(1, frame);

        string? gated = await readLine.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("N0CALL>APRS,WIDE1-1:!4903.50N/07201.75W-Test packet", gated);
        Assert.Equal(1, host.AprsBridge!.GatedUp);

        await host.StopSessionsAsync();

        Assert.Null(host.AprsIs);
        Assert.Null(host.AprsBridge);
        listener.Stop();
    }

    /// <summary>
    /// With no call it says so and starts nothing, rather than logging in as
    /// nobody.
    /// </summary>
    [Fact]
    public async Task The_aprs_gateway_needs_a_node_call()
    {
        var config = Config(InternalPort());
        config.NodeCall = "";
        config.AprsIsGateEnabled = true;
        config.AprsIsHost = "127.0.0.1";
        config.AprsIsPort = 1;

        var runtime = new NodeRuntime();
        var logs = new List<NodeHostLogEventArgs>();
        await using var host = new NodeHost(runtime, () => config);
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.Null(host.AprsIs);
        Assert.Null(host.AprsBridge);
        Assert.Contains(logs, line => line.Message.Contains("no callsign"));
    }

    /// <summary>
    /// Node map registration sends through the transport the host is given,
    /// so off-air the report is captured rather than transmitted.
    /// </summary>
    [Fact]
    public async Task The_node_map_reports_through_the_given_transport()
    {
        var transport = new CapturingMapTransport();

        var config = Config(InternalPort());
        config.NodeMapEnabled = true;
        config.Locator = "IO91WM";
        config.MapComment = "test node";
        config.NodeMapIntervalMinutes = 15;

        var runtime = new NodeRuntime();
        var options = new NodeHostOptions { NodeMapTransport = _ => transport, NodeMapStartupDelay = TimeSpan.Zero };
        await using var host = new NodeHost(runtime, () => config, options);

        await host.StartAsync();

        Assert.NotNull(host.NodeMap);

        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            lock (transport.Datagrams)
            {
                if (transport.Datagrams.Count > 0) break;
            }
            await Task.Delay(20);
        }

        lock (transport.Datagrams)
        {
            Assert.True(transport.Datagrams.Count > 0, "no node map report was sent");
            string information = QSPacket.Core.Internet.NodeMapReporter.BuildInformation(
                new QSPacket.Core.Internet.NodeMapReport
                {
                    NodeCall = "GB7TST",
                    Locator = "IO91WM",
                    Comment = "test node",
                });
            Assert.Contains(information, System.Text.Encoding.ASCII.GetString(transport.Datagrams[0]));
        }

        await host.StopSessionsAsync();
        Assert.Null(host.NodeMap);
    }

    /// <summary>
    /// The SNMP agent answers on the configured UDP port with the node's own
    /// snapshot, and stops with the sessions.
    /// </summary>
    [Fact]
    public async Task The_snmp_agent_answers_with_the_node_snapshot()
    {
        var config = Config(InternalPort());
        config.SnmpEnabled = true;
        config.SnmpBind = "127.0.0.1";
        config.SnmpPort = FreeUdpPort();
        config.SnmpCommunity = "qstest";
        config.Locator = "IO91WM";

        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => config);
        await host.StartAsync();

        Assert.NotNull(host.Snmp);
        Assert.Equal(config.SnmpPort, host.Snmp!.Port);

        byte[] request = BuildSnmpGetRequest("qstest", [1, 3, 6, 1, 2, 1, 1, 1, 0]);

        using var client = new System.Net.Sockets.UdpClient(System.Net.Sockets.AddressFamily.InterNetwork);
        var endpoint = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, host.Snmp.Port);
        await client.SendAsync(request, endpoint);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var received = await client.ReceiveAsync(timeout.Token);

        string text = System.Text.Encoding.ASCII.GetString(received.Buffer);
        Assert.Contains("QSPacket node GB7TST", text);
        Assert.True(host.Snmp.RequestsServed >= 1);

        await host.StopSessionsAsync();
        Assert.Null(host.Snmp);
    }

    private static byte[] BuildSnmpGetRequest(string community, int[] oid)
    {
        static byte[] Tlv(byte tag, byte[] body)
        {
            var bytes = new List<byte> { tag, (byte)body.Length };
            bytes.AddRange(body);
            return [.. bytes];
        }

        static byte[] Integer(int value) => Tlv(0x02, [(byte)value]);

        static byte[] OidBytes(int[] arcs)
        {
            var body = new List<byte> { (byte)(arcs[0] * 40 + arcs[1]) };
            foreach (int arc in arcs.Skip(2))
            {
                var stack = new List<byte>();
                int v = arc;
                do
                {
                    stack.Add((byte)(v & 0x7F));
                    v >>= 7;
                }
                while (v > 0);
                stack.Reverse();
                for (int i = 0; i < stack.Count - 1; i++) stack[i] |= 0x80;
                body.AddRange(stack);
            }
            return Tlv(0x06, [.. body]);
        }

        var binds = Tlv(0x30, [.. OidBytes(oid), 0x05, 0x00]);
        var pduBody = new List<byte>();
        pduBody.AddRange(Integer(42));
        pduBody.AddRange(Integer(0));
        pduBody.AddRange(Integer(0));
        pduBody.AddRange(Tlv(0x30, binds));
        var pdu = Tlv(0xA0, [.. pduBody]);

        var messageBody = new List<byte>();
        messageBody.AddRange(Integer(0));
        messageBody.AddRange(Tlv(0x04, System.Text.Encoding.ASCII.GetBytes(community)));
        messageBody.AddRange(pdu);
        return Tlv(0x30, [.. messageBody]);
    }

    // ---------------------------------------------------------------- assistant

    private sealed class StubAssistantProvider : QSPacket.Core.Services.ILlmProvider
    {
        public bool IsAvailable => true;
        public LlmResponse? NextResponse { get; set; }
        public bool Disposed { get; private set; }

        public void Dispose() => Disposed = true;

        Task<LlmResponse> QSPacket.Core.Services.ILlmProvider.AskAsync(
            IReadOnlyList<LlmMessage> messages,
            IReadOnlyList<LlmToolDef>? tools,
            CancellationToken cancellationToken) =>
            Task.FromResult(NextResponse ?? new LlmResponse { Text = "stub answer" });
    }

    /// <summary>
    /// With a remote endpoint configured the host builds the assistant itself
    /// and hands the same service to the command server and to the caller.
    /// Nothing is asked of the endpoint at start, so no network is used.
    /// </summary>
    [Fact]
    public async Task The_assistant_starts_from_a_remote_endpoint()
    {
        var config = Config(InternalPort());
        config.LlmEnabled = true;
        config.LlmModelPath = "http://127.0.0.1:1/v1/chat/completions|test-model";

        var runtime = new NodeRuntime();
        var logs = new List<NodeHostLogEventArgs>();
        LlmCommandService? told = null;
        var toldCount = 0;

        var options = new NodeHostOptions
        {
            AssistantChanged = service =>
            {
                told = service;
                toldCount++;
            },
        };

        await using var host = new NodeHost(runtime, () => config, options);
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.NotNull(host.Llm);
        Assert.True(host.Llm!.IsAvailable);
        Assert.False(host.Llm.UseConcisePrompt);
        Assert.Same(host.Llm, host.Commands!.Llm);
        Assert.Same(host.Llm, told);
        Assert.Contains(logs, line => line.Message.Contains("LLM assistant ready (remote: test-model)"));

        var telling = toldCount;
        await host.StopSessionsAsync();

        Assert.Null(host.Llm);
        Assert.Null(told);
        Assert.True(toldCount > telling);
        Assert.True(host.Ports!.IsPortRunning(1));
    }

    /// <summary>
    /// The other case: the old hook hands in a service, and the host serves
    /// that one and does not own it. Stopping the host leaves it alone.
    /// </summary>
    [Fact]
    public async Task A_supplied_assistant_is_served_and_left_alone()
    {
        var provider = new StubAssistantProvider();
        var supplied = new LlmCommandService(provider, () => Config(InternalPort()), new NodeRuntime(), _ => null);

        var config = Config(InternalPort());
        config.LlmEnabled = false;

        var runtime = new NodeRuntime();
        var options = new NodeHostOptions { Llm = () => supplied };
        await using var host = new NodeHost(runtime, () => config, options);

        await host.StartAsync();

        Assert.Same(supplied, host.Commands!.Llm);
        Assert.Same(supplied, host.Llm);

        await host.StopSessionsAsync();

        Assert.False(provider.Disposed);
    }

    /// <summary>
    /// A local model path that is not there is said once, and the node runs
    /// without an assistant. The explicit path wins over the models folder,
    /// so an empty folder cannot hide the fault.
    /// </summary>
    [Fact]
    public async Task A_missing_local_model_is_reported_and_the_node_runs()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-llm-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.LlmEnabled = true;
            config.LlmModelPath = Path.Combine(dir, "no-such-model.gguf");

            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions { AssistantDataDirectory = dir };
            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.Null(host.Llm);
            Assert.Null(host.Commands!.Llm);
            Assert.True(host.IsRunning);
            Assert.Contains(logs, line =>
                line.Severity == DiagnosticSeverity.Info &&
                line.Message.Contains("No assistant model is installed"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// With the switch off the host starts nothing and says nothing about a
    /// model, even when one is named.
    /// </summary>
    [Fact]
    public async Task The_assistant_stays_off_when_its_switch_is_off()
    {
        var config = Config(InternalPort());
        config.LlmEnabled = false;
        config.LlmModelPath = "http://127.0.0.1:1/v1/chat/completions|test-model";

        var runtime = new NodeRuntime();
        var logs = new List<NodeHostLogEventArgs>();
        await using var host = new NodeHost(runtime, () => config);
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.Null(host.Llm);
        Assert.Null(host.Commands!.Llm);
        Assert.DoesNotContain(logs, line => line.Message.Contains("LLM assistant"));
        Assert.DoesNotContain(logs, line => line.Message.Contains("assistant model"));
    }

    /// <summary>
    /// The greeting is answered without the model, and a resolved command
    /// runs through the runner the caller gave the host. That is the path the
    /// desktop uses, so the test proves the hook reaches the service.
    /// </summary>
    [Fact]
    public async Task The_assistant_runs_commands_through_the_given_runner()
    {
        var config = Config(InternalPort());
        config.LlmEnabled = true;
        config.LlmModelPath = "http://127.0.0.1:1/v1/chat/completions|test-model";

        var runtime = new NodeRuntime();
        string? ran = null;

        var options = new NodeHostOptions
        {
            AssistantExecute = cmd =>
            {
                ran = cmd;
                return "Port 1 (2m)  UP";
            },
        };

        await using var host = new NodeHost(runtime, () => config, options);
        await host.StartAsync();

        Assert.NotNull(host.Llm);

        var greeting = await host.Llm!.ProcessAsync("hello");
        Assert.False(greeting.RequiresConfirmation);
        Assert.Contains("node assistant", greeting.Explanation);

        var ports = await host.Llm!.ProcessAsync("give me details about the ports");
        Assert.Equal("PORTS", ran);
        Assert.Equal("PORTS", ports.Command);
        Assert.Contains("Port 1 (2m)", ports.CommandResult ?? "");
    }

    /// <summary>
    /// A policy turns licence checking on, and the port hook runs once per
    /// attached port so the application can register its own callsigns.
    /// The mailbox hook runs before that, so a caller finds it ready.
    /// </summary>
    [Fact]
    public async Task A_policy_enforces_and_the_hooks_run_in_order()
    {
        var runtime = new NodeRuntime();
        var order = new List<string>();

        var options = new NodeHostOptions
        {
            Policy = () => new AccessPolicy(new LicenseDatabase()),
            OnSessionsCreated = () =>
            {
                order.Add("mailbox");
                return Task.CompletedTask;
            },
            PortAttached = portNum => order.Add($"port {portNum}"),
        };

        await using var host = new NodeHost(runtime, () => Config(InternalPort()), options);

        await host.StartAsync();

        Assert.True(host.Sessions!.IsEnforcing);
        Assert.Equal(1, host.Sessions.ActivePortCount);
        Assert.Equal(["mailbox", "port 1"], order);
    }

    // ------------------------------------------------------- HF gateway (ARDOP)

    /// <summary>
    /// The HF gateway starts with the node when ARDOP is on, against an
    /// external modem. Nothing here needs a radio: a fake ardopcf on loopback
    /// answers the host interface, and the gateway must speak first.
    /// </summary>
    [Fact]
    public async Task The_hf_gateway_starts_with_the_node()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-hf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            await using var modem = new QSPacket.Core.Tests.FakeLoopbackModem();
            modem.Start();

            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
                new ApplicationConfig { Callsign = "GB7TST-10", Alias = "RMS" },
            ];
            config.WinlinkRmsEnabled = true;
            config.ArdopEnabled = true;
            config.ArdopCallsign = "GB7TST-10";
            config.ArdopModem = "EXTERNAL";
            config.ArdopHost = "127.0.0.1";
            config.ArdopCommandPort = modem.CommandPort;
            config.ArdopDataPort = modem.DataPort;

            var runtime = new NodeRuntime();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            await host.StartAsync();

            Assert.NotNull(host.HfGateway);
            Assert.True(host.HfGateway!.IsRunning);
            Assert.NotNull(host.Commands.Ardop);

            Assert.Equal("INITIALIZE", await modem.NextCommandAsync());
            Assert.Equal("PROTOCOLMODE ARQ", await modem.NextCommandAsync());
            Assert.Equal("MYCALL GB7TST-10", await modem.NextCommandAsync());

            await host.StopSessionsAsync();

            Assert.Null(host.HfGateway);
            Assert.Null(host.Commands?.Ardop);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// With ARDOP off the node starts no HF gateway and says nothing about
    /// one. The mailbox still runs: an absent modem is not a mailbox fault.
    /// </summary>
    [Fact]
    public async Task The_hf_gateway_stays_off_when_its_switch_is_off()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-hfoff-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
                new ApplicationConfig { Callsign = "GB7TST-10", Alias = "RMS" },
            ];
            config.WinlinkRmsEnabled = true;
            config.ArdopEnabled = false;

            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.NotNull(host.HfGateway);
            Assert.False(host.HfGateway!.IsRunning);
            Assert.Null(host.Commands!.Ardop);
            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.DoesNotContain(logs, line => line.Message.Contains("ARDOP HF"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// A modem that is not there is reported once and the node carries on.
    /// The HF gateway is a cabling fault, not a reason to lose the packet
    /// gateway that is already running.
    /// </summary>
    [Fact]
    public async Task A_missing_modem_is_reported_and_the_node_carries_on()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-hfdead-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
                new ApplicationConfig { Callsign = "GB7TST-10", Alias = "RMS" },
            ];
            config.WinlinkRmsEnabled = true;
            config.ArdopEnabled = true;
            config.ArdopCallsign = "GB7TST-10";
            config.ArdopModem = "EXTERNAL";
            config.ArdopHost = "127.0.0.1";
            config.ArdopCommandPort = FreeTcpPort();
            config.ArdopDataPort = FreeTcpPort();

            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.True(host.IsRunning);
            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.False(host.HfGateway!.IsRunning);
            Assert.Null(host.Commands!.Ardop);
            Assert.Contains(logs, line =>
                line.Severity == DiagnosticSeverity.Error &&
                line.Message.Contains("ARDOP HF gateway could not start"));

            // The screen says why, so the panel is not left claiming it runs.
            Assert.StartsWith("Failed:", host.HfGateway.State);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// A soundcard that cannot be opened is a cabling fault, not a reason to
    /// stop the node. The start hook throws as a real audio device does, and
    /// the node still starts: ports up, mailbox up, and one error line that
    /// says the HF gateway could not start. Nothing is held: no gateway, and
    /// the HFCALL client is not handed to the command server.
    /// </summary>
    [Fact]
    public async Task A_soundcard_that_cannot_open_does_not_stop_the_node()
    {
        string dir = TempDir("soundcard");

        try
        {
            var config = ArdopConfig(external: false);
            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
                HfGateway = new HfGatewayOptions
                {
                    StartSoundcard = _ => throw new InvalidOperationException(
                        "No such soundcard device."),
                },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.True(host.IsRunning);
            Assert.True(host.Ports!.IsPortRunning(1));
            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.Equal("running", host.Mailbox.Status);
            Assert.False(host.HfGateway!.IsRunning);
            Assert.Null(host.HfGateway.Gateway);
            Assert.Null(host.Commands!.Ardop);
            Assert.Contains(logs, line =>
                line.Severity == DiagnosticSeverity.Error &&
                line.Message.Contains("ARDOP HF gateway could not start") &&
                line.Message.Contains("No such soundcard device"));
            Assert.DoesNotContain(logs, line =>
                line.Message.Contains("message store could not start"));
        }
        finally
        {
            DeleteDir(dir);
        }
    }

    /// <summary>
    /// A station the hook does start, whose ports then refuse the gateway,
    /// is released. The hook is given real loopback ports here, so the
    /// failure comes from the modem link, and the test can see that the
    /// station was disposed rather than left holding its devices.
    /// </summary>
    [Fact]
    public async Task A_soundcard_station_is_released_when_the_modem_link_fails()
    {
        string dir = TempDir("soundcarddead");

        try
        {
            var station = new FakeSoundcardModem(FreeTcpPort(), FreeTcpPort());
            var config = ArdopConfig(external: false);
            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
                HfGateway = new HfGatewayOptions { StartSoundcard = _ => station },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.True(host.IsRunning);
            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.False(host.HfGateway!.IsRunning);
            Assert.Null(host.Commands!.Ardop);
            Assert.True(station.Disposed);
            Assert.Contains(logs, line =>
                line.Severity == DiagnosticSeverity.Error &&
                line.Message.Contains("ARDOP HF gateway could not start"));
        }
        finally
        {
            DeleteDir(dir);
        }
    }

    /// <summary>
    /// An internal modem with no hook to start it is reported and the node
    /// carries on. This is the headless case: no desktop program owns the
    /// soundcard, so the node must say that rather than fail to start.
    /// </summary>
    [Fact]
    public async Task An_internal_modem_with_no_soundcard_hook_is_reported_and_the_node_carries_on()
    {
        string dir = TempDir("nosoundcard");

        try
        {
            var config = ArdopConfig(external: false);
            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.True(host.IsRunning);
            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.False(host.HfGateway!.IsRunning);
            Assert.Null(host.Commands!.Ardop);
            Assert.Contains(logs, line =>
                line.Severity == DiagnosticSeverity.Error &&
                line.Message.Contains("does not provide"));
        }
        finally
        {
            DeleteDir(dir);
        }
    }

    /// <summary>
    /// The soundcard station is released even when closing the ARDOP gateway
    /// throws. The soundcard is this program's hardware, so a stop must give
    /// it back: if it does not, the next start finds the devices held. The
    /// fault is returned, not swallowed, so the caller can log it.
    /// </summary>
    [Fact]
    public async Task The_station_is_released_even_when_the_gateway_throws_on_stop()
    {
        var station = new FakeSoundcardModem(commandPort: 1, dataPort: 2);
        var fault = new InvalidOperationException("The modem link refused to close.");

        Exception? reported = await HfGatewayHost.ReleaseAsync(
            new ThrowingDisposable(fault), station);

        Assert.True(station.Disposed);
        Assert.Same(fault, reported);
    }

    /// <summary>
    /// A station that also fails to release does not hide the gateway's fault,
    /// and the gateway's fault does not stop the station being released. The
    /// first fault is the one reported, so the operator reads the cause.
    /// </summary>
    [Fact]
    public async Task A_fault_in_both_the_gateway_and_the_station_still_releases_the_station()
    {
        var station = new FakeSoundcardModem(commandPort: 1, dataPort: 2, throwOnDispose: true);
        var fault = new InvalidOperationException("The modem link refused to close.");

        Exception? reported = await HfGatewayHost.ReleaseAsync(
            new ThrowingDisposable(fault), station);

        Assert.True(station.Disposed);
        Assert.Same(fault, reported);
    }

    // --------------------------------------------------- forwarding stop waits

    /// <summary>
    /// Stopping the sessions while a forwarding run is in progress waits for
    /// that run. The run is in progress when the stop cancels it: IsForwarding
    /// goes false, no further peer is contacted, and a second stop is a
    /// no-op. Before this wait, the sessions the run sends through could be
    /// disposed under it, and the sources were disposed while the run still
    /// held their token. The exit prompt reads IsForwarding, so a stuck
    /// counter would ask the operator forever.
    /// </summary>
    [Fact]
    public async Task A_second_stop_after_a_forwarding_run_leaves_no_trace()
    {
        string dir = TempDir("fwdstop2");

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            ];
            config.ForwardPeers =
            [
                new() { Callsign = "W1PER", PortNum = 1 },
            ];

            var runtime = new NodeRuntime();
            var options = new NodeHostOptions
            {
                Policy = () => new AccessPolicy(new LicenseDatabase()),
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
                ForwardInterval = () => TimeSpan.FromMilliseconds(20),
            };

            await using var host = new NodeHost(runtime, () => config, options);

            await host.StartAsync();
            await WaitUntilAsync(() => host.IsForwarding, "a forwarding run to start");

            await host.StopSessionsAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(host.IsForwarding);

            await host.StopSessionsAsync().WaitAsync(TimeSpan.FromSeconds(30));
            Assert.False(host.IsForwarding);
            Assert.Null(host.Sessions);
        }
        finally
        {
            DeleteDir(dir);
        }
    }

    /// <summary>
    /// The window shows the HF gateway's state, so the state has to be true:
    /// "Off" when the switch is off, "Running" with its address when it
    /// answers, and "Failed" with the reason when it cannot start.
    /// </summary>
    [Fact]
    public async Task The_hf_gateway_state_says_what_it_is_doing()
    {
        string dir = TempDir("hfstate");

        try
        {
            await using var modem = new FakeLoopbackModem();
            modem.Start();

            var config = ArdopConfig(external: true);
            config.ArdopCommandPort = modem.CommandPort;
            config.ArdopDataPort = modem.DataPort;

            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(new NodeRuntime(), () => config, options);

            await host.StartAsync();

            Assert.Equal(
                $"Running: GB7TST-10 on 127.0.0.1:{modem.CommandPort}",
                host.HfGateway!.State);
            Assert.True(host.HfGateway.IsRunning);
        }
        finally
        {
            DeleteDir(dir);
        }

        // With the switch off the gateway never starts, and says so rather
        // than looking like a fault.
        string offDir = TempDir("hfstateoff");

        try
        {
            var off = ArdopConfig(external: true);
            off.ArdopEnabled = false;

            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = offDir },
            };

            await using var host = new NodeHost(new NodeRuntime(), () => off, options);

            await host.StartAsync();

            Assert.False(host.HfGateway!.IsRunning);
            Assert.Equal("Off", host.HfGateway.State);
        }
        finally
        {
            DeleteDir(offDir);
        }
    }

    // -------------------------------------------------- application callsigns

    /// <summary>
    /// A station dialling an application's own call must be answered by that
    /// application. The host registers the calls it can answer on each
    /// attached port itself, so no caller has to remember to do it.
    /// </summary>
    [Fact]
    public async Task Application_calls_are_registered_on_each_attached_port()
    {
        var config = Config(InternalPort());
        config.Applications =
        [
            new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            new ApplicationConfig { Callsign = "GB7TST-4", Alias = "CHAT", AnswersOnSsid = false },
            new ApplicationConfig { Callsign = "GB7TST", Alias = "NODE" },
        ];

        var runtime = new NodeRuntime();
        var options = new NodeHostOptions
        {
            Policy = () => new AccessPolicy(new LicenseDatabase()),
        };

        await using var host = new NodeHost(runtime, () => config, options);
        var logs = new List<NodeHostLogEventArgs>();
        host.Logged += (_, e) => logs.Add(e);

        await host.StartAsync();

        Assert.True(host.Sessions!.IsEnforcing);
        Assert.Equal(1, host.Sessions.ActivePortCount);
        Assert.DoesNotContain(logs, line => line.Message.Contains("Could not answer"));
    }

    // ------------------------------------------------------- forwarding timer

    /// <summary>
    /// With an interval the host runs one timer and says so. No peer is
    /// configured, so a cycle forwards nothing and touches no radio.
    /// </summary>
    [Fact]
    public async Task The_forwarding_timer_starts_when_an_interval_is_given()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-fwd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            ];

            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Policy = () => new AccessPolicy(new LicenseDatabase()),
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
                ForwardInterval = () => TimeSpan.FromMinutes(30),
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.Contains(logs, line => line.Message.Contains("BBS forwarding scheduled"));
            Assert.False(host.IsForwarding);

            await host.StopSessionsAsync();
            Assert.True(host.IsRunning);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// Without an interval the host starts no timer and says nothing about
    /// forwarding. The mailbox still runs.
    /// </summary>
    [Fact]
    public async Task No_timer_runs_without_a_forwarding_interval()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-nofwd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            ];

            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Policy = () => new AccessPolicy(new LicenseDatabase()),
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.DoesNotContain(logs, line => line.Message.Contains("forwarding scheduled"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    // ------------------------------------------------------------ test helpers

    private static string TempDir(string tag) =>
        Path.Combine(Path.GetTempPath(), $"qspacket-{tag}-" + Guid.NewGuid().ToString("N"));

    private static void DeleteDir(string dir)
    {
        try { Directory.Delete(dir, recursive: true); }
        catch { /* best effort */ }
    }

    /// <summary>An enabled HF gateway on the BBS and RMS slots, external or internal.</summary>
    private QspacketConfig ArdopConfig(bool external)
    {
        var config = Config(InternalPort());
        config.Applications =
        [
            new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            new ApplicationConfig { Callsign = "GB7TST-10", Alias = "RMS" },
        ];
        config.WinlinkRmsEnabled = true;
        config.ArdopEnabled = true;
        config.ArdopCallsign = "GB7TST-10";
        config.ArdopModem = external ? "EXTERNAL" : "INTERNAL";
        config.ArdopHost = "127.0.0.1";
        return config;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);

        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out waiting for {what}.");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// A soundcard station the test does not run: it reports two closed
    /// loopback ports, so the gateway fails to reach it, and it records
    /// whether it was disposed. That is the release the failure path owes.
    /// </summary>
    private sealed class FakeSoundcardModem(
        int commandPort, int dataPort, bool throwOnDispose = false) : ISoundcardModem
    {
        public int CommandPort => commandPort;

        public int DataPort => dataPort;

        public bool Disposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            Disposed = true;

            if (throwOnDispose)
                throw new IOException("The soundcard was already released by another program.");

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>A part whose release throws, as a modem link can when it is cut.</summary>
    private sealed class ThrowingDisposable(Exception fault) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => ValueTask.FromException(fault);
    }

    /// <summary>
    /// A user list that cannot be read must not stop the mailbox, and must not
    /// pass in silence either: the sysop sees a warning and the BBS still runs.
    /// </summary>
    [Fact]
    public async Task A_corrupt_user_list_is_reported_and_the_bbs_still_starts()
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-badusers-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            File.WriteAllText(Path.Combine(dir, "bbs-users.json"), "{ this is not json }");

            var config = Config(InternalPort());
            config.Applications =
            [
                new ApplicationConfig { Callsign = "GB7TST-1", Alias = "BBS" },
            ];

            var runtime = new NodeRuntime();
            var logs = new List<NodeHostLogEventArgs>();
            var options = new NodeHostOptions
            {
                Mailbox = new MailboxHostOptions { DataDirectory = dir },
            };

            await using var host = new NodeHost(runtime, () => config, options);
            host.Logged += (_, e) => logs.Add(e);

            await host.StartAsync();

            Assert.NotNull(host.Mailbox!.Bbs);
            Assert.Contains(logs, line =>
                line.Severity == DiagnosticSeverity.Warning &&
                line.Message.Contains("user list"));

            // The same fault is in the runtime feed, with a time, so it is still
            // there after the console has scrolled past it.
            Assert.Contains(host.Events.Snapshot(), entry =>
                entry.Severity == DiagnosticSeverity.Warning &&
                entry.Message.Contains("user list"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }
}
