using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The CMS login needs the gateway account's Winlink password, so what the
/// application says has to be exact: the steps an operator follows, what the
/// packet gateway can already do without one, and what is still missing.
/// </summary>
public sealed class RmsSetupTests
{
    [Fact]
    public void AConfiguredGatewayThatIsSwitchedOff_SaysWhereTheSwitchIs()
    {
        string page = string.Join("\n", RmsSetup.Status("GB7TST-10", enabled: false, hasCmsPassword: false));

        Assert.Contains("GB7TST-10", page);
        Assert.Contains("Setup > Network > Winlink RMS", page);
        Assert.DoesNotContain("CMS password:", page);
    }

    [Fact]
    public void ASwitchedOnGatewayWithoutAKey_PrintsTheStepsInOrder()
    {
        string page = string.Join("\n", RmsSetup.Status("GB7TST-10", enabled: true, hasCmsPassword: false));

        Assert.Contains("Winlink account for GB7TST-10", page);
        Assert.Contains("Winlink password", page);
        Assert.Contains(RmsSetup.CmsPasswordDirective, page);
        Assert.Contains("authorise GB7TST-10 as a gateway", page);
        Assert.Contains("CMS password: not set", page);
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
            "GB7TST-10", enabled: true, hasCmsPassword: false, p2pReady: true));

        Assert.Contains("Packet (peer-to-peer) B2F is running", page);
        Assert.Contains("No Winlink password is needed for this", page);
        Assert.Contains("CMS password: not set. Packet mail still flows", page);
        Assert.DoesNotContain("Nothing else can happen", page);
        Assert.DoesNotContain("cannot reach the Winlink CMS", page);
    }

    [Fact]
    public void AKeyWithoutAPollInterval_SaysWhatStillNeedsSetting()
    {
        string page = string.Join("\n", RmsSetup.Status("GB7TST-10", enabled: true, hasCmsPassword: true));

        Assert.Contains("CMS password: present", page);
        Assert.Contains("Set CMSPOLL", page);
        Assert.DoesNotContain("CMS transfer itself, which is not built", page);
    }

    [Fact]
    public void AKeyWithARunningRelay_SaysSo()
    {
        string page = string.Join("\n", RmsSetup.Status(
            "GB7TST-10", enabled: true, hasCmsPassword: true, p2pReady: true, cmsReady: true));

        Assert.Contains("The CMS relay is running", page);
        Assert.Contains("exchanged with the CMS", page);
    }

    [Fact]
    public void NoCallsign_IsAClearConfigurationFault()
    {
        string page = string.Join("\n", RmsSetup.Status("", enabled: true, hasCmsPassword: true));

        Assert.Contains("No RMS gateway callsign", page);
        Assert.Contains("File > Applications", page);
    }
}
