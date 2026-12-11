using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Dashboard decides whether to draw the "no ports" card from HasPorts, so
/// the notice has to follow the port list itself and not only the refresh path.
/// </summary>
public sealed class HasPortsTests
{
    private static PortRow Row(int portNum) =>
        new(portNum, "VHF", "Serial KISS", "AX.25", "UP", "1200 baud",
            0, 0, 0, 0, 0, 0, []);

    [Fact]
    public async Task AddingAndRemovingAPortRaisesHasPorts()
    {
        await using var shell = new MainWindowViewModel();
        NodeStateViewModel state = shell.State;

        var notices = new List<string?>();
        state.PropertyChanged += (_, e) => notices.Add(e.PropertyName);

        Assert.False(state.HasPorts);

        state.Ports.Add(Row(1));

        Assert.Contains(nameof(NodeStateViewModel.HasPorts), notices);
        Assert.True(state.HasPorts);

        notices.Clear();
        state.Ports.RemoveAt(0);

        Assert.Contains(nameof(NodeStateViewModel.HasPorts), notices);
        Assert.False(state.HasPorts);
    }
}
