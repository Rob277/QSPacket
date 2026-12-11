using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A node with a call sign and no ports: it runs, the call sign is what decides
/// that, so the Dashboard shows the running card and puts the missing port in
/// Attention with the one action that adds one.
/// </summary>
public class NoPortsAttentionTests
{
    private static string WriteConfig()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-noports-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(dir);

        var config = new QspacketConfig { NodeCall = "GB7TST-7", NodeAlias = "TSTNODE" };

        string path = Path.Combine(dir, "qspacket.cfg");
        File.WriteAllText(path, new ConfigParser().Serialize(config));
        return path;
    }

    [Fact]
    public async Task AConfiguredNodeWithNoPortsRunsAndWarnsInAttention()
    {
        await using var main = new MainWindowViewModel { ConfigPath = WriteConfig() };

        await main.StartAsync();
        main.RefreshDashboard();

        // The call sign is what decides whether the node runs.
        Assert.True(main.IsRunning);
        Assert.False(main.IsFirstRun);

        ActivityRow row = Assert.Single(
            main.Dashboard.Faults,
            fault => fault.Text.Contains("ports", StringComparison.OrdinalIgnoreCase));

        Assert.Equal("warning", row.Severity);
        Assert.Equal(ActivityEntry.Warning, row.Level);
        Assert.Equal("Set up a port", row.ActionLabel);
        Assert.Equal("setup:Ports", row.ActionKey);
    }

    [Fact]
    public void TheReadinessRowNamesTheSameAction()
    {
        var config = new QspacketConfig { NodeCall = "GB7TST-7" };

        ReadinessRow ports = NodeReadiness.Build(config).Single(row => row.Key == "ports");

        Assert.False(ports.IsMet);
        Assert.Equal("setup:Ports", ports.FixKey);
        Assert.Equal("Set up a port", ports.FixLabel);
    }
}
