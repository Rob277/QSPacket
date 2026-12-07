using Packet.Core;
using Packet.NetRom.Transport;
using Packet.NetRom.Wire;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>Tests the NET/ROM L4 connect state machine through real packets.</summary>
public sealed class NetRomCircuitTests
{
    private static readonly Callsign NodeA = Callsign.Parse("GB7AAA");
    private static readonly Callsign NodeB = Callsign.Parse("GB7BBB");

    [Fact]
    public void CircuitManager_ConnectsAndExchangesData()
    {
        using var a = new CircuitManager(NodeA, NetRomCircuitOptions.Default, TimeProvider.System, tickInterval: null);
        using var b = new CircuitManager(NodeB, NetRomCircuitOptions.Default, TimeProvider.System, tickInterval: null);

        var wire = new List<(bool FromA, byte[] Payload)>();
        a.SendPacket = packet =>
        {
            var bytes = packet.ToBytes();
            wire.Add((true, bytes));
            Assert.True(NetRomPacket.TryParse(bytes, out var parsed));
            b.OnPacket(parsed);
        };
        b.SendPacket = packet =>
        {
            var bytes = packet.ToBytes();
            wire.Add((false, bytes));
            Assert.True(NetRomPacket.TryParse(bytes, out var parsed));
            a.OnPacket(parsed);
        };

        var bData = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        b.IncomingCircuit += (_, e) =>
        {
            e.Circuit.DataReceived += bytes =>
                bData.TrySetResult(System.Text.Encoding.ASCII.GetString(bytes.Span));
            CircuitManager.AcceptIncoming(e);
        };

        var aCircuit = a.OpenCircuit(NodeB);
        bool aConnected = false;
        aCircuit.Connected += () => aConnected = true;
        aCircuit.Connect(NodeA);

        Assert.True(aConnected);
        Assert.Equal(NetRomCircuitState.Connected, aCircuit.State);
        Assert.Equal(NetRomCircuitState.Connected, Assert.Single(b.Circuits).State);

        aCircuit.Send("hello over NET/ROM"u8.ToArray());

        Assert.Equal("hello over NET/ROM", bData.Task.GetAwaiter().GetResult());
        Assert.Contains(wire, w => w.FromA &&
            NetRomPacket.TryParse(w.Payload, out var p) && p.Transport.Opcode == NetRomOpcode.ConnectRequest);
        Assert.Contains(wire, w => !w.FromA &&
            NetRomPacket.TryParse(w.Payload, out var p) && p.Transport.Opcode == NetRomOpcode.ConnectAcknowledge);
    }

    [Fact]
    public void CircuitManager_RefusalClosesOriginatorWithRefusedReason()
    {
        using var a = new CircuitManager(NodeA, NetRomCircuitOptions.Default, TimeProvider.System, tickInterval: null);
        using var b = new CircuitManager(NodeB, NetRomCircuitOptions.Default, TimeProvider.System, tickInterval: null);

        a.SendPacket = packet => b.OnPacket(packet);
        b.SendPacket = packet => a.OnPacket(packet);
        b.IncomingCircuit += (_, e) => b.RefuseIncoming(e);

        var circuit = a.OpenCircuit(NodeB);
        NetRomCircuitCloseReason? reason = null;
        circuit.Closed += r => reason = r;
        circuit.Connect(NodeA);

        Assert.Equal(NetRomCircuitState.Disconnected, circuit.State);
        Assert.Equal(NetRomCircuitCloseReason.Refused, reason);
    }
}
