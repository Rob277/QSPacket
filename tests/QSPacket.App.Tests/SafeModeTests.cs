using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Safe mode, as the window says it: a qualifier beside the node's state, and
/// one Attention row that stays for as long as the run is in safe mode.
/// <para>
/// The state comes from the marker the last run left, which is how a real start
/// finds it; nothing here sets a flag by hand.
/// </para>
/// </summary>
public class SafeModeTests
{
    private static string WriteConfigAndLeaveMarker()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-safemode-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(dir);

        var config = new QspacketConfig { NodeCall = "GB7TST-7", NodeAlias = "TSTNODE" };

        string path = Path.Combine(dir, "qspacket.cfg");
        File.WriteAllText(path, new ConfigParser().Serialize(config));

        // The marker a run leaves behind when it does not stop cleanly.
        SafeModeMarker.Set(dir);
        return path;
    }

    private static ActivityRow SafeModeRow(MainWindowViewModel main) =>
        Assert.Single(main.Dashboard.Faults, row => row.Title == "Safe mode is on");

    [Fact]
    public async Task SafeModeIsSaidBesideTheNodeStateAndInAttention()
    {
        await using var main = new MainWindowViewModel { ConfigPath = WriteConfigAndLeaveMarker() };

        await main.StartAsync();
        main.RefreshDashboard();

        Assert.True(main.IsSafeMode);
        Assert.Equal("Running · Safe mode", main.NodeStatusWord);

        ActivityRow row = SafeModeRow(main);

        Assert.Equal("warning", row.Severity);
        Assert.Contains("did not stop cleanly", row.Text);
        Assert.Equal("Show warnings", row.ActionLabel);
        Assert.Equal("table:5", row.ActionKey);
    }

    [Fact]
    public async Task DismissingTheBannerKeepsTheAttentionRow()
    {
        await using var main = new MainWindowViewModel { ConfigPath = WriteConfigAndLeaveMarker() };

        await main.StartAsync();
        main.RefreshDashboard();

        Assert.Contains("did not stop cleanly", main.NoteText);

        main.DismissNoteCommand.Execute(null);
        main.RefreshDashboard();

        // The banner no longer carries the safe-mode note. Another note may
        // take its place, which is the banner's own queue. Safe mode is still
        // on, so its Attention row is still there.
        Assert.DoesNotContain("did not stop cleanly", main.NoteText);
        Assert.True(main.IsSafeMode);
        SafeModeRow(main);
    }

    [Fact]
    public async Task ARunThatDidNotUseSafeModeHasNoRowAndNoQualifier()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-safemode-ok-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        string path = Path.Combine(dir, "qspacket.cfg");
        File.WriteAllText(path, new ConfigParser().Serialize(
            new QspacketConfig { NodeCall = "GB7TST-7", NodeAlias = "TSTNODE" }));

        await using var main = new MainWindowViewModel { ConfigPath = path };

        await main.StartAsync();
        main.RefreshDashboard();

        Assert.False(main.IsSafeMode);
        Assert.Equal("Running", main.NodeStatusWord);
        Assert.DoesNotContain(main.Dashboard.Faults, row => row.Title == "Safe mode is on");
    }
}
