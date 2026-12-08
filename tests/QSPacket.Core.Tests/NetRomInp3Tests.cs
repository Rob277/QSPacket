using System.Threading.Channels;
using Packet.Ax25;
using Packet.Ax25.Transport;
using Packet.Core;
using Packet.NetRom.Routing;
using Packet.NetRom.Wire;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// INP3 is an extension: measured neighbour times that may override the
/// quality ordering the rest of NET/ROM uses. These cover the parts QSPacket
/// owns — the switch, the engine's lifetime, and which route gets chosen.
/// </summary>
public sealed class NetRomInp3Tests
{
    private readonly NodeRuntime _runtime = new();
    private readonly QspacketConfig _config = new()
    {
        NodeCall = "GB7TST",
        NodeAlias = "TSTNOD",
    };

    private readonly NetRomService _service;

    public NetRomInp3Tests()
    {
        _config.Ports.Add(new PortConfig { PortNum = 1, Id = "2m", Band = PortBand.VhfUhf });
        _runtime.ApplyPortConfig(_config.Ports);

        _service = BuildService();
    }

    private NetRomService BuildService() =>
        new(_runtime, new PortManager(_runtime, _ => new SilentTransport()), () => _config);

    [Fact]
    public async Task TheEngineRuns_OnlyWhenInp3IsEnabled()
    {
        Assert.False(_service.Inp3Enabled);

        _config.Inp3Enabled = true;

        await using var enabled = BuildService();

        Assert.True(enabled.Inp3Enabled);
    }

    [Fact]
    public async Task Stopping_StopsTheEngine()
    {
        _config.Inp3Enabled = true;

        var service = BuildService();

        Assert.True(service.Inp3Enabled);

        await service.DisposeAsync();

        Assert.False(service.Inp3Enabled);
    }

    /// <summary>
    /// The whole point of INP3: a route with a measured time beats a route with
    /// a better quality figure only when time routing is switched on.
    /// </summary>
    /// <summary>
    /// A classic NET/ROM node understands NODES and nothing else. Enabling
    /// INP3 here must not start sending it routing information it cannot read.
    /// </summary>
    [Fact]
    public async Task AClassicNeighbour_IsNotSentRifTraffic()
    {
        _config.Inp3Enabled = true;

        var logs = new List<string>();

        await using var ports = new PortManager(_runtime);
        await ports.OpenPortAsync(new PortConfig
        {
            PortNum = 1, Id = "2m", Type = "INTERNAL", Band = PortBand.NonRadio,
        });

        await using var service = new NetRomService(_runtime, ports, () => _config,
            () => NetRomInp3Options.Default with
            {
                RifInterval = TimeSpan.FromMilliseconds(200),
                PositiveDebounce = TimeSpan.FromMilliseconds(20),
            });

        service.Logged += (_, e) => { lock (logs) logs.Add(e.Message); };

        service.Start();

        var info = NodesBroadcastBuilder.Build("RMNNOD",
        [
            new NodesBroadcastBuilder.Entry(
                Callsign.Parse("GB7RMN"), "RMNNOD", Callsign.Parse("GB7RMN"), 200),
        ]);

        Assert.True(NodesBroadcast.TryParse(info[0], out var broadcast));

        service.IngestBroadcast(Callsign.Parse("GB7RMN"), "2m", broadcast!, 1);

        // Several advertisement rounds pass without the neighbour ever showing
        // itself as INP3-capable.
        await Task.Delay(1200);
        await service.StopAsync();

        lock (logs)
        {
            Assert.DoesNotContain(logs, message => message.Contains("INP3 routing information"));
        }
    }

    [Fact]
    public void TheActiveRoute_FollowsTimeOnlyWhenInp3IsOn()
    {
        var quickButLowerQuality = new NetRomRoute(
            Callsign.Parse("GB7AAA"), "2m", 120, 6, new Inp3RouteMetric(900, 2));

        var slowButHigherQuality = new NetRomRoute(
            Callsign.Parse("GB7BBB"), "2m", 200, 6, new Inp3RouteMetric(4000, 4));

        var destination = new NetRomDestination(
            Callsign.Parse("GB7XYZ"), "XYZNOD", [slowButHigherQuality, quickButLowerQuality]);

        Assert.Equal(slowButHigherQuality,
            Inp3RouteSelector.SelectActiveRoute(destination, preferInp3Routes: false));

        Assert.Equal(quickButLowerQuality,
            Inp3RouteSelector.SelectActiveRoute(destination, preferInp3Routes: true));
    }

    /// <summary>
    /// Peers can only prefer our measured routes if we advertise them, so the
    /// RIF we build must parse back as routing information addressed to the
    /// neighbour and naming this node.
    /// </summary>
    [Fact]
    public async Task TheRifWeAdvertise_IsAddressedToTheNeighbour()
    {
        _config.Inp3Enabled = true;

        await using var service = BuildService();

        var info = NodesBroadcastBuilder.Build("RMNNOD",
        [
            new NodesBroadcastBuilder.Entry(
                Callsign.Parse("GB7RMN"), "RMNNOD", Callsign.Parse("GB7RMN"), 200),
        ]);

        Assert.True(NodesBroadcast.TryParse(info[0], out var broadcast));

        service.IngestBroadcast(Callsign.Parse("GB7RMN"), "2m", broadcast!, 1);

        var rif = service.BuildRifFor(Callsign.Parse("GB7RMN"));

        Assert.NotNull(rif);
        Assert.Equal("GB7RMN", rif!.Network.Destination.ToString());

        Assert.True(Inp3Rif.TryParse(rif.Payload.Span, out var parsed));

        // Ourselves is the entry the library always advertises; a route we
        // learned by quality alone carries no time to advertise yet.
        Assert.Contains(parsed!.Rips, r => r.Destination.ToString() == "GB7TST");
    }

    /// <summary>
    /// A route we have lost must be advertised as gone, or a neighbour keeps
    /// sending traffic to a destination we can no longer reach until its own
    /// route times out.
    /// </summary>
    [Fact]
    public async Task AWithdrawnDestination_IsAdvertisedAsAHorizon()
    {
        _config.Inp3Enabled = true;

        await using var service = BuildService();

        var packet = service.BuildRifFor(
            Callsign.Parse("GB7RMN"), [Callsign.Parse("GB7GON")]);

        Assert.NotNull(packet);
        Assert.True(Inp3Rif.TryParse(packet!.Payload.Span, out var parsed));

        var horizon = Assert.Single(parsed!.Rips, r => r.Destination.ToString() == "GB7GON");
        Assert.True(horizon.IsHorizon);
    }

    /// <summary>
    /// A neighbour that stops answering must be given up on rather than kept
    /// in the table and dialled forever. The engine decides when silence has
    /// gone on too long; the node's job is to act on that decision and say so.
    /// </summary>
    [Fact]
    public void ANeighbourThatStopsAnswering_IsWithdrawnAndReported()
    {
        _config.Inp3Enabled = true;

        var logs = new List<string>();

        _service.Logged += (_, e) => { lock (logs) logs.Add(e.Message); };

        var info = NodesBroadcastBuilder.Build("RMNNOD",
        [
            new NodesBroadcastBuilder.Entry(
                Callsign.Parse("GB7RMN"), "RMNNOD", Callsign.Parse("GB7RMN"), 200),
        ]);

        Assert.True(NodesBroadcast.TryParse(info[0], out var broadcast));

        _service.IngestBroadcast(Callsign.Parse("GB7RMN"), "2m", broadcast!, 1);

        Assert.Equal(1, _service.DestinationCount);

        _service.NeighbourStoppedAnswering(Callsign.Parse("GB7RMN"), silentMs: 90_000);

        Assert.Equal(0, _service.DestinationCount);

        lock (logs)
        {
            Assert.Contains(logs, message => message.Contains("stopped answering INP3 probes"));
        }
    }

    [Fact]
    public void AConfigThatSaysInp3_SurvivesARoundTrip()
    {
        var parser = new ConfigParser();

        var parsed = parser.Parse("NODECALL=GB7TST\nINP3=1\n");

        Assert.True(parsed.Inp3Enabled);
        Assert.Contains("INP3=1", parser.Serialize(parsed));
    }

    [Fact]
    public void Inp3IsOffByDefault()
    {
        var parser = new ConfigParser();

        var parsed = parser.Parse("NODECALL=GB7TST\n");

        Assert.False(parsed.Inp3Enabled);
    }

    /// <summary>
    /// An ideal channel: nothing is ever heard, and anything sent is recorded
    /// and forgotten. Enough for lifetime and preference tests, which do not
    /// put frames on the air.
    /// </summary>
    private sealed class SilentTransport : IPortTransport
    {
        private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>();

        public string Description => "Silent transport";
        public bool IsOpen { get; private set; }
        public bool ModemStripsFcs => true;

#pragma warning disable CS0067
        public event EventHandler<FrameErrorEventArgs>? FrameError;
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

        public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public async IAsyncEnumerable<byte[]> ReceiveAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var frame in _inbound.Reader.ReadAllAsync(cancellationToken))
                yield return frame;
        }

        public IAx25Transport AsAx25Transport() => new Ax25TransportAdapter(this);

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            _inbound.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
