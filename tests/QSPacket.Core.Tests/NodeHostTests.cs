using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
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
    /// database to check against.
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
        Assert.Equal(0, host.Sessions.ActivePortCount);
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
}
