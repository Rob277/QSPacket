using Packet.Core;
using Packet.NetRom.Routing;
using Packet.NetRom.Wire;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Two nodes on a loopback pair, both running INP3, over the real AX.25 and
/// NET/ROM session path. Proves the exchange works between two stacks rather
/// than inside one: a probe comes back measured, and a RIF teaches the
/// neighbour a route with a time on it.
/// </summary>
public sealed class NetRomInp3ExchangeTests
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

    /// <summary>
    /// Fast pacing so a probe round trip completes inside a test. Production
    /// uses the library's own intervals.
    /// </summary>
    private static NetRomInp3Options FastProbes() => NetRomInp3Options.Default with
    {
        L3RttInterval = TimeSpan.FromMilliseconds(200),
        L3RttResetWindow = TimeSpan.FromSeconds(3),
        PositiveDebounce = TimeSpan.FromMilliseconds(20),
        ProbeUnknownCapability = true,
        RifInterval = TimeSpan.FromMilliseconds(500),
    };

    [Fact]
    public async Task TwoNodes_MeasureEachOtherAndExchangeRifMetrics()
    {
        await using var pair = new CrossedPairTransport();

        // ---- Node A ----
        var configA = new QspacketConfig { NodeCall = NodeACall, NodeAlias = NodeAAlias, Inp3Enabled = true };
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
            PortNum = PortNum, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio,
        });

        await using var netRomA = new NetRomService(runtimeA, portsA, () => configA, FastProbes);
        netRomA.AttachSessions(sessionsA);

        var commandServerA = new NodeCommandServer(runtimeA, sessionsA, () => configA);
        commandServerA.NetRom = netRomA;

        var logs = new List<string>();
        netRomA.Logged += (_, e) => logs.Add("A: " + e.Message);

        netRomA.Start();

        // ---- Node B ----
        var configB = new QspacketConfig { NodeCall = NodeBCall, NodeAlias = NodeBAlias, Inp3Enabled = true };
        configB.Ports.Add(NodePort());

        var runtimeB = new NodeRuntime();
        runtimeB.ApplyPortConfig(configB.Ports);

        var sessionsB = new SessionManager(runtimeB, policy: null, num => configB.FindPort(num));
        await sessionsB.AttachAsync(PortNum, pair.StationB, NodeBCall);

        var commandServerB = new NodeCommandServer(runtimeB, sessionsB, () => configB);

        await using var portsB = new PortManager(runtimeB);
        await portsB.OpenPortAsync(new PortConfig
        {
            PortNum = PortNum, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio,
        });

        await using var netRomB = new NetRomService(runtimeB, portsB, () => configB, FastProbes);
        netRomB.AttachSessions(sessionsB);
        commandServerB.NetRom = netRomB;
        netRomB.Logged += (_, e) => logs.Add("B: " + e.Message);
        netRomB.Start();

        // Each node hears the other's NODES broadcast, which makes it a
        // neighbour INP3 will probe.
        netRomA.IngestBroadcast(Callsign.Parse(NodeBCall), PortId, BroadcastFor(NodeBCall, NodeBAlias), PortNum);
        netRomB.IngestBroadcast(Callsign.Parse(NodeACall), PortId, BroadcastFor(NodeACall, NodeAAlias), PortNum);

        // ---- Probes: A measures a round trip through B's reflection ----
        await WaitUntilAsync(
            () => netRomA.NeighbourTimeMs(NodeBCall) is not null, TimeSpan.FromSeconds(15));

        var measured = netRomA.NeighbourTimeMs(NodeBCall);

        if (measured is null)
        {
            string report;
            lock (logs) report = string.Join("\n", logs);

            Assert.Fail("no round trip was measured. Service logs:\n" + report);
            return;
        }

        Assert.InRange(measured.Value, 1u, 5000u);

        // ---- RIFs: B learns a route to A with a measured time ----
        await netRomA.SendRoutingInformationNowAsync();
        await WaitUntilAsync(() => netRomB.Inp3MetricTo(NodeACall) is not null, TimeSpan.FromSeconds(10));

        var metric = netRomB.Inp3MetricTo(NodeACall);

        Assert.NotNull(metric);
        Assert.True(metric!.TargetTimeMs > 0);
        Assert.True(metric.HopCount >= 1);

        await netRomA.StopAsync();
        await netRomB.StopAsync();
        await sessionsA.DisposeAsync();
        await sessionsB.DisposeAsync();
    }

    private static NodesBroadcast BroadcastFor(string call, string alias)
    {
        var info = NodesBroadcastBuilder.Build(alias,
            [new NodesBroadcastBuilder.Entry(Callsign.Parse(call), alias, Callsign.Parse(call), 200)]);

        Assert.True(NodesBroadcast.TryParse(info[0], out var broadcast));
        return broadcast!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout)
    {
        var deadline = DateTimeOffset.UtcNow + timeout;

        while (DateTimeOffset.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
    }
}
