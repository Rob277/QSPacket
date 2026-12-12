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

    /// <summary>
    /// Safe mode is true for the whole run, so its note and its row stay while
    /// the run lasts. Nothing on screen can dismiss a condition.
    /// </summary>
    [Fact]
    public async Task TheSafeModeNoteAndRowStayWhileTheRunIsInSafeMode()
    {
        await using var main = new MainWindowViewModel { ConfigPath = WriteConfigAndLeaveMarker() };

        await main.StartAsync();
        main.RefreshDashboard();

        Assert.Contains("did not stop cleanly",
            main.Notes.Single(note => note.Id == "safe-mode").Text);

        main.RefreshDashboard();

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
