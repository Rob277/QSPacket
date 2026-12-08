using System.Text;
using System.Threading.Channels;
using Packet.Ax25;
using Packet.Core;
using Packet.NetRom.Wire;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Tests for NET/ROM level-3 routing: hearing other nodes' NODES broadcasts,
/// learning routes with the correct quality arithmetic, expiring them when they
/// stop being heard, and advertising our own.
/// <para>
/// Frames are built and parsed through the real codec and fed through the real
/// port manager, so these exercise the path a frame actually takes off the air
/// rather than a stand-in for it.
/// </para>
/// </summary>
public class NetRomServiceTests
{
    private const string OurCall = "GB7TST";
    private const string OurAlias = "TSTNOD";
    private const int PortNum = 1;
    private const string PortId = "2m";

    private readonly NodeRuntime _runtime = new();
    private readonly QspacketConfig _config = new()
    {
        NodeCall = OurCall,
        NodeAlias = OurAlias,
    };

    private readonly RecordingTransport _transport = new();
    private readonly PortManager _ports;
    private readonly NetRomService _service;
    private readonly List<string> _logged = [];

    public NetRomServiceTests()
    {
        _config.Ports.Add(new PortConfig { PortNum = PortNum, Id = PortId, Band = PortBand.VhfUhf });

        _runtime.ApplyPortConfig(_config.Ports);

        _ports = new PortManager(_runtime, _ => _transport);
        _service = new NetRomService(_runtime, _ports, () => _config);

        _service.Logged += (_, e) => _logged.Add(e.Message);
    }

    /// <summary>
    /// Frames the service has transmitted, in order.
    /// </summary>
    private IReadOnlyList<byte[]> Transmitted => _transport.Sent;

    // -------------------------------------------------------------- utilities

    /// <summary>
    /// Builds a NODES broadcast as another node would transmit it, and returns
    /// the raw AX.25 wire bytes.
    /// </summary>
    private static byte[] BroadcastFrom(
        string senderCall,
        string senderAlias,
        params (string Call, string Alias, string Via, byte Quality)[] entries)
    {
        var builderEntries = entries
            .Select(e => new NodesBroadcastBuilder.Entry(
                Callsign.Parse(e.Call), e.Alias, Callsign.Parse(e.Via), e.Quality))
            .ToList();

        var info = NodesBroadcastBuilder.Build(senderAlias, builderEntries);

        var frame = Ax25Frame.Ui(
            new Callsign(NodesBroadcast.NodesDestination, 0),
            Callsign.Parse(senderCall),
            info[0],
            Ax25Pid.NetRom,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        return frame.ToBytes();
    }

    /// <summary>Feeds a frame in as if it had just been heard on the air.</summary>
    private bool Hear(byte[] wireFrame, int portNum = PortNum)
    {
        bool handled = _service.IngestFrame(portNum, wireFrame);
        return handled;
    }

    // ---------------------------------------------------------------- hearing

    [Fact]
    public void ANodesBroadcastIsRecognisedAndLearned()
    {
        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD",
            ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        Assert.Equal(1, _service.BroadcastsHeard);

        // We learn the sender itself, plus the destination it advertised.
        var nodes = _runtime.RoutingTable.Nodes.Select(n => n.Callsign).ToList();
        Assert.Contains("GB7ZZZ", nodes);
        Assert.Contains("GB7AAA", nodes);
    }

    /// <summary>
    /// The advertised quality is the sender's own view; what we store is
    /// degraded by the quality of the path to the sender. The canonical formula
    /// is (broadcast x path + 128) / 256, so 200 via a 200 path is 156 — never
    /// the raw advertised 200, which would make a two-hop route look as good as
    /// a direct one.
    /// </summary>
    [Fact]
    public void QualityIsDegradedByThePathToTheAdvertisingNeighbour()
    {
        _config.Ports[0].Quality = 200;

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD",
            ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        var route = _runtime.RoutingTable.AllRoutes
            .Single(r => r.DestinationCall == "GB7AAA");

        Assert.Equal(156, route.Quality);
    }

    [Fact]
    public void TheNeighbourItselfIsLearnedAtTheFullPathQuality()
    {
        _config.Ports[0].Quality = 200;

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD",
            ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        var direct = _runtime.RoutingTable.AllRoutes
            .Single(r => r.DestinationCall == "GB7ZZZ");

        // The sender is one hop away, so it keeps the path quality in full.
        Assert.Equal(200, direct.Quality);
    }

    [Fact]
    public void TheSendersAliasIsRecorded()
    {
        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD",
            ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        var node = _runtime.RoutingTable.FindNode("GB7AAA");
        Assert.NotNull(node);
        Assert.Equal("AAA", node.Alias);
    }

    /// <summary>
    /// A node must never learn a route to itself. Doing so would make it
    /// advertise a path back to the node that taught it the route, which every
    /// neighbour would read as a loop.
    /// </summary>
    [Fact]
    public void ARouteToOurselvesIsNeverLearned()
    {
        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD",
            (OurCall, OurAlias, "GB7ZZZ", 200)));

        Assert.Null(_runtime.RoutingTable.FindNode(OurCall));
        Assert.Equal(1, _runtime.RoutingTable.NodeCount);
        Assert.NotNull(_runtime.RoutingTable.FindNode("GB7ZZZ"));
    }

    // -------------------------------------------------------------- rejection

    /// <summary>
    /// Only a UI frame addressed to NODES with the NET/ROM PID is a routing
    /// broadcast. Anything else on the port is somebody's traffic and must be
    /// left alone.
    /// </summary>
    [Theory]
    [InlineData(0xF0, "NODES")]   // right destination, wrong PID
    [InlineData(0xCF, "GB7TST")]  // right PID, addressed to us instead
    [InlineData(0xF0, "GB7TST")]  // ordinary UI frame
    public void OnlyAGenuineNodesBroadcastIsIngested(int pid, string destination)
    {
        var info = NodesBroadcastBuilder.Build("ZZZNOD",
            [new NodesBroadcastBuilder.Entry(new Callsign("GB7AAA", 0), "AAA", new Callsign("GB7ZZZ", 0), 200)])[0];

        var frame = Ax25Frame.Ui(
            new Callsign(destination, 0), new Callsign("GB7ZZZ", 0),
            info, (byte)pid, isCommand: true, pollFinal: false, digipeaters: []);

        Assert.False(Hear(frame.ToBytes()));
        Assert.Equal(0, _service.BroadcastsHeard);
        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
    }

    /// <summary>
    /// RF is an untrusted input: a corrupt or truncated frame will eventually
    /// arrive, and it must be ignored rather than crash the node.
    /// </summary>
    [Fact]
    public void GarbageFromTheAirIsIgnoredRatherThanThrowing()
    {
        byte[] garbage = [0x01, 0x02, 0x03, 0x04, 0x05];

        Assert.False(Hear(garbage));
        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
    }

    /// <summary>
    /// A frame that is a NODES broadcast by address and PID but whose payload
    /// is malformed is counted, so the sysop can see that something is wrong on
    /// the port rather than the node silently learning nothing.
    /// </summary>
    [Fact]
    public void AMalformedBroadcastIsCounted()
    {
        var frame = Ax25Frame.Ui(
            new Callsign(NodesBroadcast.NodesDestination, 0), new Callsign("GB7ZZZ", 0),
            "not a nodes broadcast"u8.ToArray(), Ax25Pid.NetRom,
            isCommand: true, pollFinal: false, digipeaters: []);

        Assert.True(Hear(frame.ToBytes()));
        Assert.Equal(1, _service.MalformedBroadcasts);
        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
    }

    /// <summary>
    /// Without our own callsign the engine cannot tell a loop from a route, so
    /// nothing is learned. Learning routes with a broken loop guard would
    /// poison the whole network, so refusing is the safe failure.
    /// </summary>
    [Fact]
    public void WithNoNodeCallNothingIsLearned()
    {
        _config.NodeCall = "";

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
        Assert.Contains(_logged, m => m.Contains("no valid NODECALL"));
    }

    // ------------------------------------------------------------- expiry

    /// <summary>
    /// A route that stops being advertised must eventually expire. OBSINIT is
    /// how many broadcast intervals it survives without being refreshed.
    /// </summary>
    [Fact]
    public void RoutesExpireAfterTheConfiguredNumberOfSweeps()
    {
        _config.NetRomObsInit = 3;
        _service.ApplyOptions();

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        Assert.Equal(2, _runtime.RoutingTable.NodeCount);

        // Three sweeps take obsolescence 3 -> 0, at which point it is purged.
        Assert.Equal(0, _service.Sweep());
        Assert.Equal(0, _service.Sweep());
        Assert.Equal(2, _service.Sweep());

        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
    }

    /// <summary>
    /// Hearing the broadcast again must reset the countdown, or a healthy
    /// network would see its routes expire between broadcasts.
    /// </summary>
    [Fact]
    public void RehearingABroadcastRefreshesTheRoute()
    {
        _config.NetRomObsInit = 3;
        _service.ApplyOptions();

        var broadcast = BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200));
        Hear(broadcast);

        _service.Sweep();
        _service.Sweep();

        Hear(broadcast);
        _service.Sweep();
        _service.Sweep();

        // Refreshed in the middle, so it is still here.
        Assert.Equal(2, _runtime.RoutingTable.NodeCount);
    }

    [Fact]
    public void ExpiringRoutesAreReported()
    {
        _config.NetRomObsInit = 1;
        _service.ApplyOptions();

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));
        _service.Sweep();

        Assert.Contains(_logged, m => m.Contains("expired"));
    }

    // ------------------------------------------------------------ quality floor

    /// <summary>
    /// MINQUAL is a floor on learned routes. A route below it is dropped rather
    /// than stored, which keeps low-quality multi-hop paths out of the table.
    /// </summary>
    [Fact]
    public void RoutesBelowMinQualityAreNotLearned()
    {
        _config.Ports[0].Quality = 100;
        _config.NetRomMinQuality = 200;
        _service.ApplyOptions();

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 255)));

        // 255 x 100 / 256 is well below the 200 floor, so GB7AAA is not kept.
        Assert.Null(_runtime.RoutingTable.FindNode("GB7AAA"));
    }

    [Fact]
    public void RoutesAboveMinQualityAreLearned()
    {
        _config.Ports[0].Quality = 200;
        _config.NetRomMinQuality = 100;
        _service.ApplyOptions();

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        Assert.NotNull(_runtime.RoutingTable.FindNode("GB7AAA"));
    }

    // ------------------------------------------------------------- best route

    /// <summary>
    /// When the same destination is reachable through two neighbours, the
    /// higher-quality route must win.
    /// </summary>
    [Fact]
    public void TheBestQualityRouteIsPreferred()
    {
        _config.Ports[0].Quality = 255;

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));
        Hear(BroadcastFrom("GB7YYY", "YYYNOD", ("GB7AAA", "AAA", "GB7YYY", 100)));

        var best = _runtime.RoutingTable.FindBestRoute("GB7AAA");

        Assert.NotNull(best);
        Assert.Equal("GB7ZZZ", best.NeighbourCall);
    }

    // ----------------------------------------------------------- broadcasting

    /// <summary>
    /// A node must advertise itself. Without this no other node ever learns it
    /// exists, and it would be able to reach out but never be reachable.
    /// </summary>
    [Fact]
    public async Task OurOwnNodeIsAlwaysAdvertised()
    {
        await _ports.OpenPortAsync(_config.Ports[0]);

        await _service.BroadcastAsync();

        var frame = Assert.Single(Transmitted);
        Assert.True(Ax25Frame.TryParse(frame, Ax25ParseOptions.Strict, out var parsed));
        Assert.Equal(NodesBroadcast.NodesDestination, parsed.Destination.Callsign.Base);
        Assert.Equal(OurCall, parsed.Source.Callsign.Base);
        Assert.Equal(Ax25Pid.NetRom, parsed.Pid);

        Assert.True(NodesBroadcast.TryParse(parsed.Info.Span, out var broadcast));
        Assert.Equal(OurAlias, broadcast.SenderAlias);

        var self = Assert.Single(broadcast.Entries);
        Assert.Equal(OurCall, self.Destination.Base);
        Assert.Equal(OurAlias, self.DestinationAlias);
    }

    [Fact]
    public async Task LearnedDestinationsAreAdvertisedOnward()
    {
        _config.Ports[0].Quality = 200;
        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        await _ports.OpenPortAsync(_config.Ports[0]);
        await _service.BroadcastAsync();

        var frame = Assert.Single(Transmitted);
        Assert.True(Ax25Frame.TryParse(frame, Ax25ParseOptions.Strict, out var parsed));
        Assert.True(NodesBroadcast.TryParse(parsed.Info.Span, out var broadcast));

        var calls = broadcast.Entries.Select(e => e.Destination.Base).ToList();

        Assert.Contains(OurCall, calls);
        Assert.Contains("GB7AAA", calls);
    }

    /// <summary>
    /// A route that forwards through us is a loop and must never be advertised,
    /// whatever the engine's table contains.
    /// <para>
    /// Our own entry is exempt: a node advertises <i>itself</i> as reachable via
    /// itself, which is the convention for a directly-reachable destination and
    /// is how every other node learns we exist. What must never appear is a
    /// third-party destination advertised as reachable through us.
    /// </para>
    /// </summary>
    [Fact]
    public async Task ARouteThroughOurselvesIsNeverAdvertised()
    {
        // GB7ZZZ claims GB7TST is reachable via GB7ZZZ. We already refuse to
        // learn it, so it can never be re-advertised onward.
        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", (OurCall, OurAlias, "GB7ZZZ", 200)));

        await _ports.OpenPortAsync(_config.Ports[0]);
        await _service.BroadcastAsync();

        var frame = Assert.Single(Transmitted);
        Assert.True(Ax25Frame.TryParse(frame, Ax25ParseOptions.Strict, out var parsed));
        Assert.True(NodesBroadcast.TryParse(parsed.Info.Span, out var broadcast));

        var loops = broadcast.Entries
            .Where(e => e.Destination.Base != OurCall && e.BestNeighbour.Base == OurCall)
            .ToList();

        Assert.Empty(loops);
    }

    /// <summary>
    /// NET/ROM on HF is off by default because NODES broadcasts repeat forever
    /// on a band where airtime is scarce. The sysop's opt-in is what turns it on.
    /// </summary>
    [Fact]
    public async Task HfPortsAreNotBroadcastOnByDefault()
    {
        _config.Ports[0].Band = PortBand.Hf;
        _config.NetRomOnHfEnabled = false;

        await _ports.OpenPortAsync(_config.Ports[0]);
        await _service.BroadcastAsync();

        Assert.Empty(Transmitted);
        Assert.Contains(_logged, m => m.Contains("NETROMONHF"));
    }

    [Fact]
    public async Task HfPortsAreBroadcastOnWhenTheSysopEnablesIt()
    {
        _config.Ports[0].Band = PortBand.Hf;
        _config.NetRomOnHfEnabled = true;

        await _ports.OpenPortAsync(_config.Ports[0]);
        await _service.BroadcastAsync();

        Assert.Single(Transmitted);
    }

    [Fact]
    public async Task PortsThatAreNotRunningAreNotBroadcastOn()
    {
        // Deliberately not opened.
        await _service.BroadcastAsync();

        Assert.Empty(Transmitted);
    }

    [Fact]
    public async Task BroadcastingCountsWhatItSent()
    {
        await _ports.OpenPortAsync(_config.Ports[0]);

        await _service.BroadcastAsync();

        Assert.Equal(1, _service.BroadcastsSent);
        Assert.NotNull(_service.LastBroadcastAt);
    }

    // -------------------------------------------------------------- fragmenting

    /// <summary>
    /// A routing table larger than one frame is dumped across several, each of
    /// which must be a valid broadcast in its own right.
    /// </summary>
    [Fact]
    public async Task ALargeTableIsAdvertisedAcrossSeveralFrames()
    {
        // 15 destinations through one neighbour exceeds the 11-per-frame cap.
        for (int i = 0; i < 15; i++)
        {
            Hear(BroadcastFrom($"GB7X{i:D2}", "XNOD",
                ($"GB7D{i:D2}", "D", $"GB7X{i:D2}", 200)));
        }

        await _ports.OpenPortAsync(_config.Ports[0]);
        await _service.BroadcastAsync();

        Assert.True(Transmitted.Count > 1, "expected the table to span several frames");

        foreach (var frame in Transmitted)
        {
            Assert.True(Ax25Frame.TryParse(frame, Ax25ParseOptions.Strict, out var parsed));
            Assert.True(NodesBroadcast.TryParse(parsed.Info.Span, out _),
                "every frame of a fragmented broadcast must parse on its own");
        }
    }

    // ------------------------------------------------------------- integration

    /// <summary>
    /// End to end through the port manager: a broadcast arriving on the
    /// transport is learned, which is the path a real frame takes.
    /// </summary>
    [Fact]
    public async Task ABroadcastArrivingOnThePortIsLearned()
    {
        await _ports.OpenPortAsync(_config.Ports[0]);

        _service.Start();

        _transport.Inject(BroadcastFrom("GB7ZZZ", "ZZZNOD",
            ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        await WaitUntilAsync(() => _runtime.RoutingTable.NodeCount > 0,
            "the injected broadcast to be learned as a route");

        Assert.NotNull(_runtime.RoutingTable.FindNode("GB7AAA"));

        await _service.StopAsync();
    }

    [Fact]
    public async Task StoppingDetachesFromThePort()
    {
        await _ports.OpenPortAsync(_config.Ports[0]);

        _service.Start();
        Assert.True(_service.IsRunning);

        await _service.StopAsync();
        Assert.False(_service.IsRunning);

        // A broadcast after stopping must not be learned. The check has to be
        // given the same window a running service would have had: a frame the
        // port had already read is still in the channel, and asserting
        // immediately would pass even with the detach missing.
        _transport.Inject(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));
        await Task.Delay(300);

        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
    }

    [Fact]
    public void SummaryReportsWhatIsKnown()
    {
        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        string summary = _service.Summary();

        Assert.Contains("2 destinations", summary);
        Assert.Contains("1 neighbours", summary);
    }

    // -------------------------------------------------------------- diagnostics

    /// <summary>
    /// Learning a route must announce it. The Nodes and Routes displays bind to
    /// the runtime, and the routing table cannot raise an event itself — so
    /// without this notification the tables would populate in the data and stay
    /// empty on screen, which is exactly the bug this pins shut.
    /// </summary>
    [Fact]
    public void LearningARouteAnnouncesTheChange()
    {
        int notifications = 0;
        _runtime.StateChanged += (_, _) => notifications++;

        Hear(BroadcastFrom("GB7ZZZ", "ZZZNOD", ("GB7AAA", "AAA", "GB7ZZZ", 200)));

        Assert.True(notifications > 0, "learning a route must raise StateChanged");
    }

    /// <summary>
    /// The synthetic broadcast a sysop can inject must go through the real
    /// ingest path, or it would prove nothing about the code that handles a
    /// frame off the air.
    /// </summary>
    [Fact]
    public void InjectingATestBroadcastGoesThroughTheRealIngestPath()
    {
        string report = _service.InjectTestBroadcast("GB7ZZZ", "ZZZNOD", "GB7AAA", 200);

        // Two destinations are learned: the sender itself, and what it advertised.
        Assert.Contains("2 new destination", report);
        Assert.NotNull(_runtime.RoutingTable.FindNode("GB7AAA"));
        Assert.NotNull(_runtime.RoutingTable.FindNode("GB7ZZZ"));
        Assert.Equal(1, _service.BroadcastsHeard);

        // Nothing was transmitted: the diagnostic reports, it does not radiate.
        Assert.Empty(Transmitted);
        Assert.Equal(0, _service.BroadcastsSent);
    }

    [Fact]
    public void InjectingOurOwnCallsignIsRefusedByTheSelfGuard()
    {
        string report = _service.InjectTestBroadcast(OurCall, OurAlias, OurCall, 255);

        // Recognised as a broadcast, but the self-guard drops it, so the report
        // must not claim a successful injection.
        Assert.Contains("taught us nothing", report);
        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
    }

    // ----------------------------------------------------------- two real nodes

    /// <summary>
    /// Two independent nodes on one virtual channel, exchanging genuine NODES
    /// broadcasts, each learning the other and then re-advertising it.
    /// <para>
    /// This is the property the whole feature exists for: a frame built by one
    /// node's broadcaster is parsed by the other node's ingester, and the
    /// resulting route is real enough to be passed on again. Anything less than
    /// two nodes would not exercise the wire format at all.
    /// </para>
    /// </summary>
    [Fact]
    public async Task TwoNodesLearnEachOtherOverARealChannel()
    {
        await using var pair = new CrossedPairTransport();

        // Node A: GB7AAA on the left of the channel.
        var configA = new QspacketConfig { NodeCall = "GB7AAA", NodeAlias = "AAANOD" };
        configA.Ports.Add(new PortConfig { PortNum = 1, Id = "2m", Band = PortBand.VhfUhf, Quality = 200 });

        var runtimeA = new NodeRuntime();
        runtimeA.ApplyPortConfig(configA.Ports);
        await using var portsA = new PortManager(runtimeA, _ => pair.StationA);
        await portsA.OpenPortAsync(configA.Ports[0]);
        await using var serviceA = new NetRomService(runtimeA, portsA, () => configA);
        serviceA.Start();

        // Node B: GB7BBB on the right.
        var configB = new QspacketConfig { NodeCall = "GB7BBB", NodeAlias = "BBBNOD" };
        configB.Ports.Add(new PortConfig { PortNum = 1, Id = "2m", Band = PortBand.VhfUhf, Quality = 200 });

        var runtimeB = new NodeRuntime();
        runtimeB.ApplyPortConfig(configB.Ports);
        await using var portsB = new PortManager(runtimeB, _ => pair.StationB);
        await portsB.OpenPortAsync(configB.Ports[0]);
        await using var serviceB = new NetRomService(runtimeB, portsB, () => configB);
        serviceB.Start();

        // A announces itself; B should hear it and learn a route to A.
        await serviceA.BroadcastAsync();
        await WaitUntilAsync(() => runtimeB.RoutingTable.FindNode("GB7AAA") is not null,
            "B to learn A's broadcast");

        Assert.NotNull(runtimeB.RoutingTable.FindNode("GB7AAA"));
        Assert.Equal(1, serviceB.BroadcastsHeard);
        Assert.Equal(0, serviceB.MalformedBroadcasts);

        // The route B learned is one hop away. Quality is the path quality
        // degraded by the advertised 255, which the canonical formula truncates
        // to 199: (255 x 200 + 128) / 256 = 199.7.
        var learned = runtimeB.RoutingTable.FindBestRoute("GB7AAA");
        Assert.NotNull(learned);
        Assert.Equal(199, learned.Quality);

        // And the reverse direction.
        await serviceB.BroadcastAsync();
        await WaitUntilAsync(() => runtimeA.RoutingTable.FindNode("GB7BBB") is not null,
            "A to learn B's broadcast");

        Assert.NotNull(runtimeA.RoutingTable.FindNode("GB7BBB"));

        // Neither node ever learns a route to itself, however many times the
        // two exchange broadcasts. Inbound frames are read off the port one
        // call further down the chain, so waiting on a condition would pass
        // before the frame was even read; a bounded settle is the honest way to
        // say "have had ample chance to go wrong".
        await serviceA.BroadcastAsync();
        await serviceB.BroadcastAsync();
        await Task.Delay(300);

        Assert.Null(runtimeA.RoutingTable.FindNode("GB7AAA"));
        Assert.Null(runtimeB.RoutingTable.FindNode("GB7BBB"));
    }

    /// <summary>
    /// A node must never hold a route to itself, even if it hears its own
    /// broadcast back — which happens on a channel with a repeater, or through
    /// a loopback. The engine guards advertised entries, but the broadcast's
    /// originator is learned separately, so this needs its own guard.
    /// </summary>
    [Fact]
    public void HearingOurOwnBroadcastDoesNotCreateARouteToOurselves()
    {
        // A frame from us, advertising us, heard as though it came off the air.
        Hear(BroadcastFrom(OurCall, OurAlias, (OurCall, OurAlias, OurCall, 255)));

        Assert.Null(_runtime.RoutingTable.FindNode(OurCall));
        Assert.DoesNotContain(_runtime.RoutingTable.AllRoutes,
            r => r.DestinationCall == OurCall);
        Assert.Equal(0, _runtime.RoutingTable.NodeCount);
        Assert.Contains(_logged, m => m.Contains("claiming to come from us"));
    }

    /// <summary>
    /// A broadcast from our callsign with a different SSID is a different
    /// station and must be learned normally. The guard is on the node's own
    /// identity, not on the base callsign.
    /// </summary>
    [Fact]
    public void ABroadcastFromADifferentSsidIsLearnedNormally()
    {
        Hear(BroadcastFrom($"{OurCall}-7", "OTHER", ("GB7AAA", "AAA", $"{OurCall}-7", 200)));

        Assert.NotNull(_runtime.RoutingTable.FindNode("GB7AAA"));
        Assert.NotNull(_runtime.RoutingTable.FindNode($"{OurCall}-7"));
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>
    /// Waits for a condition and fails if it never holds.
    /// <para>
    /// This used to return silently on timeout, leaving the following assertion
    /// to report a bare "was null" with no hint that the route had not arrived
    /// in three seconds. Failing here says which condition was being waited for.
    /// </para>
    /// </summary>
    private Task WaitUntilAsync(Func<bool> condition, string what, int timeoutMs = 3000) =>
        TestWait.UntilAsync(condition, what, TimeSpan.FromMilliseconds(timeoutMs),
            Describe, pollMs: 20);

    /// <summary>State to report when a wait times out.</summary>
    private string Describe()
    {
        return $"Nodes: {_runtime.RoutingTable.NodeCount}, " +
               $"routes: {_runtime.RoutingTable.RouteCount}, " +
               $"log: {string.Join(" | ", _logged)}";
    }

    /// <summary>
    /// A transport that records what the node sends and lets a test inject
    /// frames as though they had arrived from the air.
    /// <para>
    /// This is not <see cref="LoopbackTransport"/> because the port manager
    /// already consumes that transport's receive stream, and a test reading the
    /// same stream would race it for frames. Recording on the way out avoids
    /// that entirely and gives an exact, ordered record of what went on air.
    /// </para>
    /// </summary>
    private sealed class RecordingTransport : IPortTransport
    {
        private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>();
        private readonly List<byte[]> _sent = [];
        private readonly object _gate = new();

        public IReadOnlyList<byte[]> Sent { get { lock (_gate) return _sent.ToList(); } }

        public string Description => "Recording transport";
        public bool IsOpen { get; private set; }
        public bool ModemStripsFcs => true;

        /// <summary>
        /// Never raised: this transport does not examine frames, so it has
        /// nothing to report as faulty. The interface requires the event.
        /// </summary>
#pragma warning disable CS0067
        public event EventHandler<FrameErrorEventArgs>? FrameError;
#pragma warning restore CS0067

        /// <summary>
        /// Never raised: this transport is an ideal channel and cannot fault.
        /// Stated explicitly rather than left to look like an oversight.
        /// </summary>
#pragma warning disable CS0067
        public event EventHandler<TransportFaultedEventArgs>? Faulted;
#pragma warning restore CS0067

        public Task OpenAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync()
        {
            IsOpen = false;
            _inbound.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
        {
            lock (_gate) _sent.Add(frame.ToArray());
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<byte[]> ReceiveAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var frame in _inbound.Reader.ReadAllAsync(cancellationToken))
                yield return frame;
        }

        /// <summary>Delivers a frame as though it had been heard on the air.</summary>
        public void Inject(byte[] frame) => _inbound.Writer.TryWrite(frame);

        public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
            new Ax25TransportAdapter(this);

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            _inbound.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
