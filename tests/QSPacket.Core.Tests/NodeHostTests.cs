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
