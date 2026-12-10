using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Ports page must say who owns the radio settings for each kind of port.
/// A sysop who thinks QSPacket keys a VARA modem looks for a PTT field that is
/// not there, and a sysop who thinks Dire Wolf needs a frequency is lost.
/// </summary>
public class PortOwnershipTests
{
    [Theory]
    [InlineData(PortKind.Serial, "TNC")]
    [InlineData(PortKind.Tcp, "modem program")]
    [InlineData(PortKind.SoundCard, "Dire Wolf")]
    [InlineData(PortKind.VARA, "Mercury")]
    [InlineData(PortKind.Axudp, "no radio")]
    [InlineData(PortKind.Internal, "loopback")]
    public void Each_kind_names_the_owner(PortKind kind, string word)
    {
        var row = new PortEditRow { Kind = kind };

        Assert.False(string.IsNullOrWhiteSpace(row.Ownership));
        Assert.Contains(word, row.Ownership, StringComparison.OrdinalIgnoreCase);
    }
}
