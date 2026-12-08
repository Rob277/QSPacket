using Packet.Core;
using Packet.NetRom.Routing;
using Packet.NetRom.Transport;
using Packet.NetRom.Wire;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// End-to-end NET/ROM routed connect: two independent nodes with their own
/// session layers and routing tables, exchanging real NODES broadcasts and
/// establishing an L4 circuit over a crossed-pair channel.
/// <para>
/// The port manager wrapping a loopback transport exists only to satisfy the
/// <see cref="NetRomService"/> constructor; NODES broadcasts are injected
/// directly via <see cref="NetRomService.IngestBroadcast"/> and transmitted
/// through the session layer, not the port layer.
/// </para>
/// </summary>
public sealed class NetRomRoutedConnectTests
{
    private const string NodeACall = "GB7AAA";
    private const string NodeAAlias = "AAANOD";
    private const string NodeBCall = "GB7BBB";
    private const string NodeBAlias = "BBBNOD";
    private const string PortId = "2m";
    private const int PortNum = 1;

    private static PortConfig NodePort() => new()
    {
        PortNum = PortNum,
        Id = PortId,
        Type = "INTERNAL",
        Protocol = "KISS",
        Band = PortBand.VhfUhf,
        Quality = 200,
    };

    [Fact]
    public async Task NodeB_ConnectsToNodeA_OverRoutedNetRom()
    {
        await using var pair = new CrossedPairTransport();

        // ---- Node A ----
        var configA = new QspacketConfig { NodeCall = NodeACall, NodeAlias = NodeAAlias };
        configA.Ports.Add(NodePort());

        var runtimeA = new NodeRuntime();
        runtimeA.ApplyPortConfig(configA.Ports);

        await pair.StationA.OpenAsync();
        await pair.StationB.OpenAsync();

        var sessionsA = new SessionManager(runtimeA, policy: null, num => configA.FindPort(num));
        await sessionsA.AttachAsync(PortNum, pair.StationA, NodeACall);

        await using var portsA = new PortManager(runtimeA);
        await portsA.OpenPortAsync(new PortConfig
        {
            PortNum = 1, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio,
        });

        var netRomA = new NetRomService(runtimeA, portsA, () => configA);
        netRomA.AttachSessions(sessionsA);
        netRomA.Start();

        // ---- Node B ----
        var configB = new QspacketConfig { NodeCall = NodeBCall, NodeAlias = NodeBAlias };
        configB.Ports.Add(NodePort());

        var runtimeB = new NodeRuntime();
        runtimeB.ApplyPortConfig(configB.Ports);

        var sessionsB = new SessionManager(runtimeB, policy: null, num => configB.FindPort(num));
        await sessionsB.AttachAsync(PortNum, pair.StationB, NodeBCall);

        await using var portsB = new PortManager(runtimeB);
        await portsB.OpenPortAsync(new PortConfig
        {
            PortNum = 1, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio,
        });

        var netRomB = new NetRomService(runtimeB, portsB, () => configB);
        netRomB.AttachSessions(sessionsB);
        netRomB.Start();

        // ---- A announces itself by injecting a broadcast into B's table ----
        var aCall = Callsign.Parse(NodeACall);
        var broadcastInfo = NodesBroadcastBuilder.Build(NodeAAlias,
        [
            new NodesBroadcastBuilder.Entry(aCall, NodeAAlias, aCall, (byte)NetRomQuality.Max),
        ]);
        Assert.True(NodesBroadcast.TryParse(broadcastInfo[0], out var aBc));

        netRomB.IngestBroadcast(aCall, PortId, aBc, PortNum);

        Assert.NotNull(runtimeB.RoutingTable.FindNode(NodeACall));

        // ---- B connects to A via NET/ROM -------
        var connectLog = new List<string>();
        netRomB.Logged += (_, e) => connectLog.Add($"[B] {e.Message}");
        netRomA.Logged += (_, e) => connectLog.Add($"[A] {e.Message}");

        NetRomCircuit? circuit = null;
        string? error = null;

        try
        {
            circuit = await netRomB.ConnectAsync(NodeACall, NodeBCall, CancellationToken.None);
        }
        catch (Exception ex)
        {
            error = ex.Message;
        }

        if (circuit is null)
        {
            Assert.Fail($"NET/ROM connect from B to A failed: {error}\nLog:\n{string.Join("\n", connectLog)}");
        }
        Assert.Equal(NetRomCircuitState.Connected, circuit.State);
        Assert.Equal(1, netRomB.Circuits.Count);
        Assert.Equal(1, netRomA.Circuits.Count);

        // ---- Send data over the circuit ----
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var aCircuit = netRomA.Circuits.First();
        aCircuit.DataReceived += data =>
            received.TrySetResult(System.Text.Encoding.ASCII.GetString(data.Span));

        Assert.True(netRomB.SendCircuitData(circuit!, "hello from B"u8.ToArray()));
        var dataResult = await received.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("hello from B", dataResult);

        // ---- Cleanup ----
        // Closing a circuit is asynchronous: the other node has to acknowledge
        // the request before the circuit leaves its list. Stopping the services
        // while that is in flight is what a real node does on shutdown, so the
        // close is awaited for as long as it takes and the ordering is left to
        // StopAsync rather than to a sleep chosen here.
        netRomB.CloseCircuit(circuit!);
        await netRomA.StopAsync();
        await netRomB.StopAsync();
        await sessionsA.DisposeAsync();
        await sessionsB.DisposeAsync();
    }
}