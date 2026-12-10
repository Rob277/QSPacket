using QSPacket.Core.Config;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Which VARA channel an outbound call uses, and the words its state is shown
/// in. No modem is opened: the rule is decided from the configured ports and a
/// state for each one.
/// </summary>
public sealed class VaraChannelChoiceTests
{
    private static PortConfig Channel(
        int portNum, string program, string role, int controlPort) => new()
    {
        PortNum = portNum,
        Id = $"{program} HF",
        Type = "VARA",
        VaraProgram = program,
        VaraRole = role,
        IpAddr = "127.0.0.1",
        TcpPort = controlPort,
        VaraDataPort = controlPort + 1,
        Band = PortBand.Hf,
    };

    private static List<PortConfig> Pair() =>
    [
        Channel(5, "MERCURY", "ACTIVE", 8300),
        Channel(6, "DATA2G", "STANDBY", 8310),
    ];

    [Fact]
    public void TheActiveChannel_IsChosenWhenBothAreListening()
    {
        var ports = Pair();

        PortConfig? chosen = VaraChannels.ChooseForOutbound(
            ports, _ => VaraChannelStatus.Listening, out string reason);

        Assert.Equal(5, chosen?.PortNum);
        Assert.Contains("ACTIVE", reason);
    }

    [Fact]
    public void ABusyActiveChannel_HandsOverToTheListeningStandby()
    {
        var ports = Pair();

        PortConfig? chosen = VaraChannels.ChooseForOutbound(
            ports,
            port => port == 5 ? VaraChannelStatus.Busy : VaraChannelStatus.Listening,
            out string reason);

        Assert.Equal(6, chosen?.PortNum);
        Assert.Contains("ACTIVE channel cannot take the call", reason);
    }

    [Fact]
    public void WithNoListeningChannel_NothingIsChosen()
    {
        var ports = Pair();

        PortConfig? chosen = VaraChannels.ChooseForOutbound(
            ports, port => port == 5 ? VaraChannelStatus.Busy : VaraChannelStatus.Down,
            out string reason);

        Assert.Null(chosen);
        Assert.Contains("busy", reason);
    }

    [Fact]
    public void WithNoVaraPort_NothingIsChosen()
    {
        var ports = new List<PortConfig>
        {
            new() { PortNum = 1, Id = "VHF", Type = "SOUNDCARD" },
        };

        Assert.Null(VaraChannels.ChooseForOutbound(
            ports, _ => VaraChannelStatus.Listening, out string reason));
        Assert.Contains("no VARA channel", reason);
    }

    [Theory]
    [InlineData(VaraChannelStatus.Listening, "listening")]
    [InlineData(VaraChannelStatus.Busy, "busy on a session")]
    [InlineData(VaraChannelStatus.Faulted, "faulted")]
    [InlineData(VaraChannelStatus.Down, "down")]
    public void EachState_HasWords(VaraChannelStatus status, string word)
    {
        Assert.Equal(word, VaraChannels.StateWord(status));
    }

    [Fact]
    public void TheStateLine_NamesTheChannelItsRoleAndItsState()
    {
        var port = Channel(5, "MERCURY", "ACTIVE", 8300);

        string line = VaraChannels.StateLine(port, VaraChannelStatus.Listening);

        Assert.Equal("MERCURY HF (port 5, ACTIVE): listening", line);
    }
}
