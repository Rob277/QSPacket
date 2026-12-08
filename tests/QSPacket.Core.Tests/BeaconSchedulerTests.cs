using QSPacket.Core.Config;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

public class BeaconSchedulerTests
{
    private static PortConfig Port(int num, bool enabled, int interval, string group) => new()
    {
        PortNum = num,
        BeaconEnabled = enabled,
        BeaconIntervalMinutes = interval,
        BeaconRadioGroup = group,
    };

    [Fact]
    public void PortsOnOwnRadio_AreNotStaggered()
    {
        var ports = new[]
        {
            Port(1, true, 10, ""),
            Port(2, true, 10, ""),
        };

        var stagger = BeaconScheduler.ComputeStagger(ports);

        Assert.Equal(0, stagger[1]);
        Assert.Equal(0, stagger[2]);
    }

    [Fact]
    public void PortsSharingARadio_AreStaggered()
    {
        var ports = new[]
        {
            Port(1, true, 10, "rig1"),
            Port(2, true, 10, "rig1"),
        };

        var stagger = BeaconScheduler.ComputeStagger(ports);

        Assert.Equal(0, stagger[1]);
        Assert.Equal(BeaconScheduler.DefaultStaggerSeconds, stagger[2]);
    }

    [Fact]
    public void DisabledBeacons_AreNotScheduled()
    {
        var ports = new[]
        {
            Port(1, false, 10, "rig1"),
            Port(2, true, 10, "rig1"),
        };

        var stagger = BeaconScheduler.ComputeStagger(ports);

        Assert.False(stagger.ContainsKey(1));
        Assert.Equal(0, stagger[2]);
    }

    [Fact]
    public void ShareRadio_RequiresSameNonEmptyGroup()
    {
        var a = Port(1, true, 10, "rig1");
        var b = Port(2, true, 10, "rig1");
        var c = Port(3, true, 10, "");

        Assert.True(BeaconScheduler.ShareRadio(a, b));
        Assert.False(BeaconScheduler.ShareRadio(a, c));
    }
}