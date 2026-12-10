using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The VARA rows in the port editor: a point-to-point HF channel through an
/// external modem. The row carries no audio device and no PTT line, because the
/// modem owns the radio, and the band is always HF.
/// </summary>
public sealed class VaraRowTests
{
    [Fact]
    public void AVaraRow_WritesTheTcpPairAndTheRole()
    {
        var row = new PortEditRow
        {
            PortNum = 4,
            Id = "Mercury",
            Kind = PortKind.VARA,
            IpAddress = "192.0.2.5",
            TcpPort = 8300,
            VaraDataPort = 8301,
            VaraProgram = "mercury",
            VaraRole = "ACTIVE",
            Band = PortBand.VhfUhf,
            PttMethod = "RTS",
        };

        PortConfig config = row.ToConfig();

        Assert.Equal("VARA", config.Type);
        Assert.Equal("192.0.2.5", config.IpAddr);
        Assert.Equal(8300, config.TcpPort);
        Assert.Equal(8301, config.VaraDataPort);
        Assert.Equal("MERCURY", config.VaraProgram);
        Assert.Equal("ACTIVE", config.VaraRole);

        // The channel is HF whatever the band box last said, and the port does
        // not try to key the radio itself.
        Assert.Equal(PortBand.Hf, config.Band);
        Assert.Equal("", config.PttMethod);
    }

    [Fact]
    public void AVaraRow_ReadsBackFromTheConfiguration()
    {
        var config = new PortConfig
        {
            PortNum = 5,
            Id = "Data2G",
            Type = "VARA",
            IpAddr = "",
            TcpPort = 8310,
            VaraDataPort = 8311,
            VaraProgram = "DATA2G",
            VaraRole = "STANDBY",
        };

        PortEditRow row = PortEditRow.From(config);

        Assert.Equal(PortKind.VARA, row.Kind);
        Assert.True(row.UsesVara);
        Assert.False(row.UsesSoundCard);
        Assert.Equal(8310, row.TcpPort);
        Assert.Equal(8311, row.VaraDataPort);
        Assert.Equal("DATA2G", row.VaraProgram);
        Assert.Equal("STANDBY", row.VaraRole);
        Assert.Equal("127.0.0.1", row.IpAddress);
    }

    /// <summary>An unknown role must not leave the row half set.</summary>
    [Fact]
    public void AnUnknownRole_BecomesStandby()
    {
        var row = new PortEditRow { Kind = PortKind.VARA, VaraRole = "oops" };

        Assert.Equal("STANDBY", row.ToConfig().VaraRole);
    }

    /// <summary>The connection list shows the word VARA, not a class name.</summary>
    [Fact]
    public void TheKindList_ReadsVara()
    {
        Assert.Contains("VARA", PortEditRow.Kinds.Select(k => k.ToString()));
    }
}
