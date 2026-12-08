using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Starting the node with only an RMS slot.
/// <para>
/// A gateway must not need a BBS command or a Winlink access key to run: the
/// key belongs to the CMS link, and nothing may be baked into the build. These
/// start a real node from a real config file and read its log.
/// </para>
/// </summary>
public class RmsStartupTests
{
    private static string WriteConfig(bool rmsEnabled)
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-rmsstart-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        string path = Path.Combine(dir, "qspacket.cfg");

        var config = new QspacketConfig
        {
            NodeCall = "GB7TST-7",
            WinlinkRmsEnabled = rmsEnabled,
            RmsAccessKey = "",
        };

        config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 3,
            Alias = "RMS",
            Callsign = "GB7TST-10",
            AnswersOnSsid = true,
        });

        File.WriteAllText(path, new ConfigParser().Serialize(config));
        return path;
    }

    [Fact]
    public async Task AnRmsSlotWithoutABbsOrKey_StartsTheGateway()
    {
        await using var main = new MainWindowViewModel { ConfigPath = WriteConfig(rmsEnabled: true) };

        await main.StartAsync();

        Assert.Contains("RMS gateway: packet B2F on GB7TST-10", main.OutputText);
        Assert.Contains("no key needed", main.OutputText);
        Assert.DoesNotContain("switched off", main.OutputText);
        Assert.DoesNotContain("could not start", main.OutputText);
    }

    [Fact]
    public async Task WithTheSwitchOff_TheGatewayDoesNotStart()
    {
        await using var main = new MainWindowViewModel { ConfigPath = WriteConfig(rmsEnabled: false) };

        await main.StartAsync();

        Assert.Contains("RMS gateway is switched off", main.OutputText);
        Assert.DoesNotContain("RMS gateway: packet B2F", main.OutputText);
    }
}
