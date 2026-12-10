using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The three whole-port-list starting points: two VHF ports, four HF channels,
/// or all six. The numbers follow the sysop's layout, so the VHF set is ports 1
/// and 2 whatever else is chosen.
/// </summary>
public sealed class PortSetPresetTests
{
    private static StartPreset Named(string name) =>
        Assert.Single(StartPreset.All.Where(preset => preset.Name == name));

    [Fact]
    public void TheVhfSetIsTwoPortsWithFx25AndIl2p()
    {
        var config = new QspacketConfig();

        Named("VHF set: two Dire Wolf ports").Apply(config);

        Assert.Equal(new[] { 1, 2 }, config.Ports.Select(port => port.PortNum).ToArray());

        var ax25 = config.Ports[0];
        Assert.Equal("SOUNDCARD", ax25.Type);
        Assert.Equal(1200, ax25.ModemSpeed);
        Assert.Equal(PortBand.VhfUhf, ax25.Band);
        Assert.Equal(1, ax25.Fx25Tx);
        Assert.Equal(0, ax25.Il2pTx);

        var il2p = config.Ports[1];
        Assert.Equal("SOUNDCARD", il2p.Type);
        Assert.Equal(1200, il2p.ModemSpeed);
        Assert.Equal(PortBand.VhfUhf, il2p.Band);
        Assert.Equal(0, il2p.Fx25Tx);
        Assert.Equal(1, il2p.Il2pTx);

        // Two Dire Wolf instances cannot share one KISS TCP port.
        Assert.NotEqual(ax25.TcpPort, il2p.TcpPort);
    }

    [Fact]
    public void TheHfSetIsPortsThreeToSix()
    {
        var config = new QspacketConfig();

        Named("HF set: packet, Mercury and Data2G").Apply(config);

        Assert.Equal(new[] { 3, 4, 5, 6 }, config.Ports.Select(port => port.PortNum).ToArray());

        var hfAx25 = config.Ports[0];
        Assert.Equal("SOUNDCARD", hfAx25.Type);
        Assert.Equal(300, hfAx25.ModemSpeed);
        Assert.Equal(PortBand.Hf, hfAx25.Band);
        Assert.Equal(1, hfAx25.Fx25Tx);
        Assert.Equal(0, hfAx25.Il2pTx);
        Assert.Contains("+1000", hfAx25.Id);

        var hfIl2p = config.Ports[1];
        Assert.Equal("SOUNDCARD", hfIl2p.Type);
        Assert.Equal(300, hfIl2p.ModemSpeed);
        Assert.Equal(PortBand.Hf, hfIl2p.Band);
        Assert.Equal(0, hfIl2p.Fx25Tx);
        Assert.Equal(1, hfIl2p.Il2pTx);
        Assert.Contains("+2000", hfIl2p.Id);

        var mercury = config.Ports[2];
        Assert.Equal("VARA", mercury.Type);
        Assert.Equal("MERCURY", mercury.VaraProgram);
        Assert.Equal("127.0.0.1", mercury.IpAddr);
        Assert.Equal(8300, mercury.TcpPort);
        Assert.Equal(8301, mercury.VaraDataPort);
        Assert.Equal("ACTIVE", mercury.VaraRole);
        Assert.Equal(PortBand.Hf, mercury.Band);
        Assert.Contains("+1500", mercury.Id);

        var data2g = config.Ports[3];
        Assert.Equal("VARA", data2g.Type);
        Assert.Equal("DATA2G", data2g.VaraProgram);
        Assert.Equal(8310, data2g.TcpPort);
        Assert.Equal(8311, data2g.VaraDataPort);
        Assert.Equal("STANDBY", data2g.VaraRole);
        Assert.Equal(PortBand.Hf, data2g.Band);
        Assert.Contains("+1500", data2g.Id);

        // The modem owns the radio: a VARA port sets no PTT and no audio.
        Assert.Equal("", mercury.PttMethod);
        Assert.Equal("", mercury.AudioDevice);
    }

    [Fact]
    public void TheBothSetIsAllSixPortsInOrder()
    {
        var config = new QspacketConfig();

        Named("Both sets: VHF and HF").Apply(config);

        Assert.Equal(
            new[] { 1, 2, 3, 4, 5, 6 },
            config.Ports.Select(port => port.PortNum).ToArray());

        Assert.Equal(
            new[] { "SOUNDCARD", "SOUNDCARD", "SOUNDCARD", "SOUNDCARD", "VARA", "VARA" },
            config.Ports.Select(port => port.Type).ToArray());

        Assert.Equal(new[] { 1, 0, 1, 0 }, config.Ports.Take(4).Select(port => port.Fx25Tx));
        Assert.Equal(new[] { 0, 1, 0, 1 }, config.Ports.Take(4).Select(port => port.Il2pTx));
    }

    [Fact]
    public void APortSetNeverSetsACallsign()
    {
        var config = new QspacketConfig { NodeCall = "W1XYZ", Locator = "FN20" };

        Named("Both sets: VHF and HF").Apply(config);

        Assert.Equal("W1XYZ", config.NodeCall);
        Assert.Equal("FN20", config.Locator);
        Assert.Equal("", config.SysopPassword);
        Assert.Empty(config.Applications);
    }
}
