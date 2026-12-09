using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// An application box with a green lamp says the service is there. The RMS
/// alias answers on air only while the Winlink gateway runs, so its lamp has to
/// follow the gateway, not the alias.
/// </summary>
public class RmsLampTests
{
    [Fact]
    public async Task TheRmsLampIsOutWhenTheGatewayIsNotRunning()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-rmslamp-" + Guid.NewGuid().ToString("N"));

        var main = new MainWindowViewModel { ConfigPath = Path.Combine(dir, "qspacket.cfg") };

        try
        {
            main.Config.Applications.Add(new ApplicationConfig
            {
                ApplNum = 1,
                Alias = "RMS",
                Callsign = "GB7TST-10",
                AnswersOnSsid = true,
                ShowsOnMainScreen = true,
            });

            main.State.ApplyConfig(main.Config);

            AppRow row = Assert.Single(main.State.Apps);

            Assert.Equal("RMS", row.Alias);
            Assert.Equal("not running", row.Status);
            Assert.False(row.IsLive);
        }
        finally
        {
            await main.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
