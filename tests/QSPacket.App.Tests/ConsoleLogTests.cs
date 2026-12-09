using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The console is a screen, not a record. Every line it shows is also written
/// beside the configuration, so a sysop can send the lines from before a fault
/// instead of retyping them from memory.
/// </summary>
public class ConsoleLogTests
{
    private static (MainWindowViewModel Main, string Dir) Open()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-consolelog-" + Guid.NewGuid().ToString("N"));

        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(dir, "qspacket.cfg"),
        };

        return (main, dir);
    }

    [Fact]
    public async Task AConsoleLineIsWrittenToTheLogBesideTheConfig()
    {
        var (main, dir) = Open();

        try
        {
            main.AppendLine(ConsoleLineKind.Info, "BBS started: GB7TST-1 (BBS)");
            main.AppendLine(ConsoleLineKind.Warning, "Port 2 is down");

            await main.DisposeAsync();

            string log = Path.Combine(dir, "qspacket.log");

            Assert.True(File.Exists(log));

            string text = File.ReadAllText(log);

            Assert.Contains("BBS started: GB7TST-1", text);
            Assert.Contains("WARNING Port 2 is down", text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// A log is sent to other people. The Winlink password must not go with it,
    /// even when a console line repeats it.
    /// </summary>
    /// <summary>
    /// The diagnostics file is made to be sent to someone else. It must carry
    /// the detail that helps and none of the secret.
    /// </summary>
    [Fact]
    public async Task TheDiagnosticsFileHasUsefulDetailAndNoSecret()
    {
        var (main, dir) = Open();

        try
        {
            main.Config.NodeCall = "GB7TST-7";
            main.Config.CmsPassword = "hunter2";

            await main.SaveDiagnosticsCommand.ExecuteAsync(null);

            string text = File.ReadAllText(Path.Combine(dir, "diagnostics.txt"));

            Assert.Contains("QSPacket diagnostics", text);
            Assert.Contains("NODECALL=GB7TST-7", text);
            Assert.Contains("CMSPASSWORD=(hidden)", text);
            Assert.DoesNotContain("hunter2", text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task TheLogNeverHoldsTheWinlinkPassword()
    {
        var (main, dir) = Open();

        try
        {
            main.Config.CmsPassword = "hunter2";

            main.AppendLine(ConsoleLineKind.Error, "CMS login refused for CMSPASSWORD=hunter2");

            await main.DisposeAsync();

            string text = File.ReadAllText(Path.Combine(dir, "qspacket.log"));

            Assert.DoesNotContain("hunter2", text);
            Assert.Contains("CMSPASSWORD=(hidden)", text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// The log follows the configuration path, so a node whose config is moved
    /// writes its log in the new place rather than the old one.
    /// </summary>
    [Fact]
    public async Task TheLogFollowsTheConfigPath()
    {
        var (main, dir) = Open();

        try
        {
            main.AppendLine(ConsoleLineKind.Info, "first place");

            string second = Path.Combine(dir, "second");
            main.ConfigPath = Path.Combine(second, "qspacket.cfg");

            main.AppendLine(ConsoleLineKind.Info, "second place");

            await main.DisposeAsync();

            Assert.Contains("first place", File.ReadAllText(Path.Combine(dir, "qspacket.log")));
            Assert.Contains("second place", File.ReadAllText(Path.Combine(second, "qspacket.log")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
