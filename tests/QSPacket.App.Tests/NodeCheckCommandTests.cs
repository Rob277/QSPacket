using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// "Check this node" writes one line per fact to the console and one sentence
/// under it. It must never open a port or key a radio to answer.
/// </summary>
public class NodeCheckCommandTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-check-" + Guid.NewGuid().ToString("N"));

    private MainWindowViewModel _main = null!;

    public Task InitializeAsync()
    {
        _main = new MainWindowViewModel { ConfigPath = Path.Combine(_dir, "qspacket.cfg") };
        return Task.CompletedTask;
    }

    public async Task DisposeAsync() => await _main.DisposeAsync();

    [Fact]
    public void A_node_with_no_callsign_and_no_port_is_told_what_to_fix()
    {
        _main.CheckNodeCommand.Execute(null);

        Assert.Contains(_main.Lines, line => line.Text.Contains("Node check"));
        Assert.Contains(_main.Lines, line => line.Text.Contains("No callsign"));
        Assert.Contains(_main.Lines, line => line.Text.Contains("No port is configured"));
        Assert.Contains(_main.Lines, line => line.Text.Contains("checks need you"));
    }

    [Fact]
    public void A_configured_node_still_reports_the_licence_gap_as_a_note()
    {
        _main.Config.NodeCall = "N0AAA";
        _main.Config.Ports.Add(new PortConfig { PortNum = 1, Id = "vhf", Type = "KISS", TcpPort = 8001 });

        _main.CheckNodeCommand.Execute(null);

        Assert.Contains(_main.Lines, line => line.Text.Contains("Callsign N0AAA"));
        Assert.Contains(_main.Lines, line => line.Text.Contains("No licence database"));
    }
}
