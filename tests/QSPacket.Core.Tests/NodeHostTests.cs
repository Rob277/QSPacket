using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The node host runs the link layer without a window: it opens the ports, then
/// starts NET/ROM and the beacons, and it stops them in the order the port
/// manager needs.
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
}
