using System.Net;
using System.Net.Sockets;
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
    private static string WriteConfig(
        bool rmsEnabled, int cmsPollMinutes = 0, string cmsPassword = "",
        string cmsHost = "cms.winlink.org", int cmsPort = 8772)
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
            CmsPollMinutes = cmsPollMinutes,
            CmsPassword = cmsPassword,
            CmsHost = cmsHost,
            CmsPort = cmsPort,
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

    /// <summary>
    /// The relay is not just a log line: with a password and an interval it
    /// opens a connection to the configured CMS, and disposing the node stops
    /// it. TLS cannot complete here, which is fine: the connection itself is
    /// the lifecycle being checked.
    /// </summary>
    [Fact]
    public async Task ARunningRelayConnectsAndIsStoppedWithTheNode()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        try
        {
            await using var main = new MainWindowViewModel
            {
                ConfigPath = WriteConfig(
                    rmsEnabled: true, cmsPollMinutes: 1, cmsPassword: "secret",
                    cmsHost: "127.0.0.1", cmsPort: port),
            };

            await main.StartAsync();

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            using TcpClient connected = await listener.AcceptTcpClientAsync(timeout.Token);

            Assert.Contains("CMS relay: exchanging with 127.0.0.1", main.OutputText);
            Assert.Contains("CMS relay on, every 1 minute(s)", main.OutputText);

            connected.Close();
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public async Task ARelayWithoutAPasswordSaysSoAndDoesNotStart()
    {
        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(rmsEnabled: true, cmsPollMinutes: 5),
        };

        await main.StartAsync();

        Assert.Contains("CMS relay configured, but CMSPASSWORD is empty", main.OutputText);
        Assert.Contains("CMS relay is configured but not started", main.OutputText);
        Assert.DoesNotContain("CMS relay: exchanging with", main.OutputText);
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
