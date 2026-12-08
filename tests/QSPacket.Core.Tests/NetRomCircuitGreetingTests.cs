using System.Text;
using Packet.Core;
using Packet.NetRom.Transport;
using Packet.NetRom.Wire;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A station that reached the node over NET/ROM instead of dialling it on
/// AX.25. It must be greeted and answered exactly like a local one: silence is
/// the failure this exists to prevent.
/// <para>
/// The circuit is minted by the library's own <see cref="CircuitManager"/> from
/// a real Connect Request, so what is tested is the path a remote station would
/// actually take, not a hand-built stand-in.
/// </para>
/// </summary>
public sealed class NetRomCircuitGreetingTests : IAsyncDisposable
{
    private const string NodeCall = "GB7TST";

    private readonly NodeRuntime _runtime = new();
    private readonly QspacketConfig _config = new();
    private readonly List<string> _sent = [];
    private readonly List<string> _log = [];
    private PortConfig _port = null!;
    private SessionManager? _sessions;
    private NodeCommandServer? _server;

    public async ValueTask DisposeAsync()
    {
        if (_server is not null) await _server.DisposeAsync();
        if (_sessions is not null) await _sessions.DisposeAsync();
        await Task.CompletedTask;
    }

    private static NetRomPacket ConnectRequest() => new()
    {
        Network = new NetRomNetworkHeader
        {
            Origin = Callsign.Parse("M0ABC"),
            Destination = Callsign.Parse(NodeCall),
            TimeToLive = 10,
        },
        Transport = new NetRomTransportHeader
        {
            CircuitIndex = 2,
            CircuitId = 2,
            TxSequence = 0,
            RxSequence = 0,
            Opcode = NetRomOpcode.ConnectRequest,
            Flags = NetRomTransportFlags.None,
        },
        Payload = ConnectRequestInfo.Build(4, Callsign.Parse("M0ABC"), Callsign.Parse(NodeCall)),
    };

    /// <summary>
    /// Builds the node and a circuit as a remote station's connect produces it.
    /// </summary>
    private NetRomCircuit Start()
    {
        _port = new PortConfig
        {
            PortNum = 1, Id = "9600", Type = "INTERNAL", Band = PortBand.VhfUhf, Quality = 200,
        };

        _runtime.ApplyPortConfig([_port]);
        _runtime.Identity.NodeCall = NodeCall;
        _runtime.Identity.NodeAlias = "TSTNOD";

        _sessions = new SessionManager(_runtime, null, num => num == 1 ? _port : null);
        _server = new NodeCommandServer(_runtime, _sessions, () => _config);
        _server.Logged += (_, e) => _log.Add(e.Message);

        var manager = new CircuitManager(
            Callsign.Parse(NodeCall), NetRomCircuitOptions.Default, TimeProvider.System, tickInterval: null);

        manager.SendPacket = _ => { };

        NetRomCircuit? circuit = null;

        manager.IncomingCircuit += (_, e) =>
        {
            circuit = e.Circuit;
            circuit.SendPacket = packet => _sent.Add(Encoding.ASCII.GetString(packet.Payload.Span));
            CircuitManager.AcceptIncoming(e);
        };

        manager.OnPacket(ConnectRequest());

        Assert.NotNull(circuit);
        Assert.Equal(NetRomCircuitState.Connected, circuit!.State);

        _sent.Clear();
        _server.AttachCircuit(circuit, 1, _port.Id, "M0ABC");

        return circuit;
    }

    private string Received() => string.Concat(_sent);

    [Fact]
    public void AnInboundCircuitIsGreeted()
    {
        Start();

        string greeting = Received();

        Assert.Contains(NodeCall, greeting);
        Assert.Contains("welcome", greeting);
        Assert.Contains("> ", greeting);
    }

    [Fact]
    public void TheStationIsAnsweredOverTheCircuit()
    {
        Start();
        _sent.Clear();

        _server!.ReceiveText(1, "M0ABC", "NODES\r");

        Assert.Contains("No nodes known.", Received());
        Assert.Contains("> ", Received());
    }

    [Fact]
    public void AReplyToAClosedCircuitDoesNotThrow()
    {
        var circuit = Start();
        circuit.Disconnect();
        _sent.Clear();

        // The station's last line arrived just as the circuit went: the reply
        // has nowhere to go, and that is the end of a session, not a crash.
        var failure = Record.Exception(() => _server!.ReceiveText(1, "M0ABC", "NODES\r"));

        Assert.Null(failure);
    }
}
