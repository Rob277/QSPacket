using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The VARA row in Setup: what it shows about the live channel, and which row
/// is marked as the one outbound work prefers.
/// </summary>
public sealed class VaraChannelRowTests
{
    [Fact]
    public void TheActiveRow_IsMarkedAsPreferred()
    {
        var active = new PortEditRow { Kind = PortKind.VARA, VaraRole = "ACTIVE" };
        var standby = new PortEditRow { Kind = PortKind.VARA, VaraRole = "STANDBY" };

        Assert.True(active.IsPreferredOutbound);
        Assert.False(standby.IsPreferredOutbound);
    }

    [Fact]
    public void ASoundCardRow_IsNeverPreferred()
    {
        var row = new PortEditRow { Kind = PortKind.SoundCard, VaraRole = "ACTIVE" };

        Assert.False(row.IsPreferredOutbound);
    }

    [Fact]
    public void AStateLine_ShowsOnlyWhenThereIsOne()
    {
        var row = new PortEditRow { Kind = PortKind.VARA };

        Assert.False(row.HasVaraState);

        row.VaraState = "Mercury HF (port 5, ACTIVE): busy on a session";

        Assert.True(row.HasVaraState);
    }
}
