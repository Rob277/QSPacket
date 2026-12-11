using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The port rows, the sessions strip and the status chips, from the window's
/// side: the arithmetic is covered in Core, so these tests check the wiring
/// that only the window can see.
/// </summary>
public class PortsPanelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static QspacketConfig Config()
    {
        var config = new QspacketConfig();
        config.Ports.Add(new PortConfig { PortNum = 1, Id = "VHF", Type = "KISS", TcpPort = 8001 });
        config.Ports.Add(new PortConfig { PortNum = 2, Id = "UHF", Type = "KISS", TcpPort = 8002 });
        return config;
    }

    private static (NodeRuntime Runtime, NodeStateViewModel State) Build()
    {
        var runtime = new NodeRuntime();
        var config = Config();
        runtime.ApplyPortConfig(config.Ports);
        runtime.SetPortState(1, active: true);
        runtime.SetPortState(2, active: false, reason: "KISS host did not answer");

        var state = new NodeStateViewModel(runtime);
        state.ApplyConfig(config);
        state.Refresh();

        return (runtime, state);
    }

    [Fact]
    public void ADeadPortRowCarriesItsReason()
    {
        var (_, state) = Build();

        var uhf = Assert.Single(state.Ports.Where(p => p.PortNum == 2));
        Assert.False(uhf.IsActive);
        Assert.Equal("KISS host did not answer", uhf.StatusMessage);
    }

    [Fact]
    public void TheChipsSayOnePortIsDownAndWarn()
    {
        var (_, state) = Build();

        Assert.Equal("1 of 2 down", state.StatusBar.PortsChip);
        Assert.True(state.StatusBar.PortsChipWarning);
        Assert.Equal("no stations", state.StatusBar.SessionsChip);
        Assert.Equal("no mail waiting", state.StatusBar.MailChip);
    }

    [Fact]
    public void TheMailChipFollowsThePendingCount()
    {
        var (_, state) = Build();

        state.StatusBar.PendingMail = 2;

        Assert.Equal("2 messages waiting", state.StatusBar.MailChip);
    }

    [Fact]
    public void TheDetailsPanelOpensAndCloses()
    {
        var (_, state) = Build();

        state.TogglePortDetailsCommand.Execute(1);

        Assert.True(Assert.Single(state.Ports.Where(p => p.PortNum == 1)).IsDetailsOpen);

        state.TogglePortDetailsCommand.Execute(1);

        Assert.False(Assert.Single(state.Ports.Where(p => p.PortNum == 1)).IsDetailsOpen);
    }

    [Fact]
    public void ARowShowsTheDiagnosticsTheWindowSupplies()
    {
        var (runtime, state) = Build();

        state.DiagnosticsProvider = portNum =>
        {
            var status = runtime.FindPort(portNum);
            return status is null ? null : PortDiagnostics.Build(status, null, [], 0, 0);
        };

        state.Refresh();

        var uhf = Assert.Single(state.Ports.Where(p => p.PortNum == 2));
        Assert.True(uhf.HasDiagnostics);
        Assert.Equal("KISS host did not answer", uhf.Diagnostics!.DownReason);
        Assert.NotEmpty(uhf.Diagnostics.Lines);
    }

    [Fact]
    public void RestartIsDisabledWhenTheNodeIsNotRunning()
    {
        var (_, state) = Build();

        var row = Assert.Single(state.Ports.Where(p => p.PortNum == 1));
        Assert.False(row.CanRestart);
        Assert.Contains("not running", row.RestartHint);
    }

    [Fact]
    public async Task TheRestartActionReachesTheWindow()
    {
        var (_, state) = Build();
        int asked = 0;

        state.RestartPortAsync = portNum =>
        {
            asked = portNum;
            return Task.CompletedTask;
        };

        state.Refresh();
        Assert.True(Assert.Single(state.Ports.Where(p => p.PortNum == 1)).CanRestart);

        await state.RestartPortCommand.ExecuteAsync(2);

        Assert.Equal(2, asked);
    }

    [Fact]
    public void TheTrafficActionOpensThePortFilter()
    {
        var (_, state) = Build();
        int shown = 0;

        state.ShowTrafficForPort = portNum => shown = portNum;

        state.ShowPortTrafficCommand.Execute(2);

        Assert.Equal(2, shown);
    }

    [Fact]
    public void TheStripNamesEachConnectedStation()
    {
        var (runtime, state) = Build();
        runtime.AddUser(new UserSession
        {
            Call = "N0AAA",
            Port = 1,
            Mode = "BBS",
            ConnectedAt = Now.AddMinutes(-4),
        });

        state.TickSessions(Now);

        var line = Assert.Single(state.Strips);
        Assert.Equal("N0AAA", line.Call);
        Assert.Equal("BBS", line.Application);
        Assert.Equal("VHF", line.PortId);
        Assert.Equal("4m 00s", line.Duration);
        Assert.Equal("1 station connected.", state.SessionsText);
    }

    /// <summary>
    /// The class word comes through one hook, which the window wires to the
    /// cache. The strip asks for it by call and writes what it gets.
    /// </summary>
    [Fact]
    public void TheStripAddsTheLicenceWordItIsGiven()
    {
        var (runtime, state) = Build();
        runtime.AddUser(new UserSession
        {
            Call = "N0AAA",
            Port = 1,
            Mode = "BBS",
            ConnectedAt = Now.AddMinutes(-4),
        });

        var asked = new List<string>();
        state.LicenceWordFor = call => { asked.Add(call); return "General"; };

        state.TickSessions(Now);

        Assert.Equal(["N0AAA"], asked);
        Assert.Contains("N0AAA (General)", Assert.Single(state.Strips).Text);
    }

    [Fact]
    public void TheEmptyStripReadsAsASentence()
    {
        var (_, state) = Build();

        state.TickSessions(Now);

        Assert.Empty(state.Strips);
        Assert.Equal("No sessions.", state.SessionsText);
    }

    // The window itself is not drawn in this class: a second headless session
    // cannot start while another test class holds one, so a UI test here fails
    // the full suite instead of the code. The bindings are compiled, so a wrong
    // path would not build.
}
