using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// RMS cannot pass mail without a Winlink access key, so what it says instead
/// has to be exact: the steps an operator follows, and an honest statement of
/// what is still missing.
/// </summary>
public sealed class RmsSetupTests
{
    [Fact]
    public void AConfiguredGatewayThatIsSwitchedOff_SaysWhereTheSwitchIs()
    {
        string page = string.Join("\n", RmsSetup.Status("GB7TST-10", enabled: false, hasAccessKey: false));

        Assert.Contains("GB7TST-10", page);
        Assert.Contains("Setup > Network > Winlink RMS", page);
        Assert.DoesNotContain("Access key:", page);
    }

    [Fact]
    public void ASwitchedOnGatewayWithoutAKey_PrintsTheStepsInOrder()
    {
        string page = string.Join("\n", RmsSetup.Status("GB7TST-10", enabled: true, hasAccessKey: false));

        Assert.Contains("Winlink account for GB7TST-10", page);
        Assert.Contains("Access key from the Winlink Development Team", page);
        Assert.Contains(RmsSetup.AccessKeyDirective, page);
        Assert.Contains("authorise GB7TST-10 as a gateway", page);
        Assert.Contains("Access key: not set", page);
        Assert.Contains("cannot reach the Winlink CMS", page);
    }

    /// <summary>
    /// The point of the packet gateway is that it needs nothing from Winlink:
    /// the page must say so, or every operator assumes it is unusable until a
    /// key arrives.
    /// </summary>
    [Fact]
    public void ARunningPacketGatewaySaysItNeedsNoKey()
    {
        string page = string.Join("\n", RmsSetup.Status(
            "GB7TST-10", enabled: true, hasAccessKey: false, p2pReady: true));

        Assert.Contains("Packet (peer-to-peer) B2F is running", page);
        Assert.Contains("No Winlink key is needed for this", page);
        Assert.Contains("Access key: not set. Packet mail still flows", page);
        Assert.DoesNotContain("Nothing else can happen", page);
        Assert.DoesNotContain("cannot reach the Winlink CMS", page);
    }

    [Fact]
    public void AKeyChangesWhatRemains()
    {
        string page = string.Join("\n", RmsSetup.Status("GB7TST-10", enabled: true, hasAccessKey: true));

        Assert.Contains("Access key: present", page);
        Assert.Contains("CMS transfer itself, which is not built", page);
    }

    [Fact]
    public void NoCallsign_IsAClearConfigurationFault()
    {
        string page = string.Join("\n", RmsSetup.Status("", enabled: true, hasAccessKey: true));

        Assert.Contains("No RMS gateway callsign", page);
        Assert.Contains("File > Applications", page);
    }
}
