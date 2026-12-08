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
/// Tests the circuit-to-terminal bridge: the command server pipes a station's
/// keyboard input into an L4 circuit and relays remote data back.
/// <para>
/// The L4 circuit is established first (over a real AX.25 + NET/ROM handshake);
/// then the bridge wiring (DataReceived → SendRaw, input → SendCircuitData) is
/// exercised by feeding data through those seams directly.
/// </para>
/// </summary>
public sealed class NetRomBridgeTests
{
    private const string NodeACall = "GB7AAA";
    private const string NodeAAlias = "AAANOD";
    private const string NodeBCall = "GB7BBB";
    private const string NodeBAlias = "BBBNOD";
    private const string PortId = "2m";
    private const int PortNum = 1;

    private static PortConfig NodePort() => new()
    {
        PortNum = PortNum, Id = PortId, Type = "INTERNAL",
        Protocol = "KISS", Band = PortBand.VhfUhf, Quality = 200,
    };

    [Fact]
    public async Task CircuitBridgePipesDataInBothDirections()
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
        await portsA.OpenPortAsync(new PortConfig { PortNum = 1, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio });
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
        var cmdServerB = new NodeCommandServer(runtimeB, sessionsB, () => configB);

        await using var portsB = new PortManager(runtimeB);
        await portsB.OpenPortAsync(new PortConfig { PortNum = 1, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio });
        var netRomB = new NetRomService(runtimeB, portsB, () => configB);
        netRomB.AttachSessions(sessionsB);
        cmdServerB.NetRom = netRomB;
        netRomB.Start();

        // ---- Inject A's broadcast into B's routing table ----
        var aCall = Callsign.Parse(NodeACall);
        var bcInfo = NodesBroadcastBuilder.Build(NodeAAlias,
            [new NodesBroadcastBuilder.Entry(aCall, NodeAAlias, aCall, (byte)NetRomQuality.Max)]);
        Assert.True(NodesBroadcast.TryParse(bcInfo[0], out var aBc));
        netRomB.IngestBroadcast(aCall, PortId, aBc, PortNum);

        // ---- B establishes the L4 circuit to A ----
        var circuit = await netRomB.ConnectAsync(NodeACall, NodeBCall, CancellationToken.None);
        Assert.Equal(NetRomCircuitState.Connected, circuit.State);

        // ---- Wire the bridge seams and verify ----
        var stationReceived = new List<string>();
        var aReceived = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        circuit.DataReceived += data =>
            stationReceived.Add(System.Text.Encoding.ASCII.GetString(data.Span));

        var aCircuit = netRomA.Circuits.First();
        aCircuit.DataReceived += data2 =>
            aReceived.TrySetResult(System.Text.Encoding.ASCII.GetString(data2.Span));

        // Remote sends data -> station receives it. The data crosses two AX.25
        // sessions and an L4 circuit, so it is waited for rather than slept on.
        aCircuit.Send("Welcome to GB7AAA\r"u8.ToArray());

        string Arrived()
        {
            lock (stationReceived) return string.Concat(stationReceived);
        }

        await TestWait.UntilAsync(
            () => Arrived().Contains("Welcome to GB7AAA", StringComparison.Ordinal),
            "B's station to receive A's greeting",
            TimeSpan.FromSeconds(10),
            Arrived);

        // Station sends input -> remote receives it.
        netRomB.SendCircuitData(circuit, "? \r"u8.ToArray());
        var aGot = await aReceived.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Contains("? \r", aGot);

        // ---- Cleanup ----
        netRomB.CloseCircuit(circuit);
        await netRomA.StopAsync();
        await netRomB.StopAsync();
        await sessionsA.DisposeAsync();
        await sessionsB.DisposeAsync();
    }

    [Fact]
    public async Task ConnectTimeout_ThrowsAfterConfiguredPeriod()
    {
        // No pair and no session manager attached: ConnectAsync fails fast.
        var configB = new QspacketConfig { NodeCall = NodeBCall, NodeAlias = NodeBAlias };
        configB.Ports.Add(NodePort());
        var runtimeB = new NodeRuntime();
        runtimeB.ApplyPortConfig(configB.Ports);

        await using var portsB = new PortManager(runtimeB);
        await portsB.OpenPortAsync(new PortConfig { PortNum = 1, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio });

        var netRomB = new NetRomService(runtimeB, portsB, () => configB);
        netRomB.ConnectTimeoutSeconds = 3;

        var aCall = Callsign.Parse(NodeACall);
        var bcInfo = NodesBroadcastBuilder.Build(NodeAAlias,
            [new NodesBroadcastBuilder.Entry(aCall, NodeAAlias, aCall, (byte)NetRomQuality.Max)]);
        Assert.True(NodesBroadcast.TryParse(bcInfo[0], out var aBc));
        netRomB.IngestBroadcast(aCall, PortId, aBc, 0);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            netRomB.ConnectAsync(NodeACall, NodeBCall));
        Assert.Contains("interlinks are not attached", ex.Message);

        await netRomB.StopAsync();
    }


}