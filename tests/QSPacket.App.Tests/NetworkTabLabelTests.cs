using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Network tabs carry their counts, and say them at most once a second: a
/// label that changed on every frame would read as a counter nobody can use.
/// </summary>
public sealed class NetworkTabLabelTests
{
    [Fact]
    public async Task ATabSaysItsCount_AndLeavesZeroOut()
    {
        await using var shell = new MainWindowViewModel();
        NodeStateViewModel state = shell.State;

        Assert.Equal("Nodes", state.NodesTabLabel);
        Assert.Equal("Warnings", state.WarningsTabLabel);

        state.NodeCount = 42;
        state.WarningCount = 1;

        Assert.Equal("Nodes 42", state.NodesTabLabel);
        Assert.Equal("Warnings 1", state.WarningsTabLabel);
    }

    [Fact]
    public async Task TheLabelsArePublishedAtMostOnceASecond()
    {
        await using var shell = new MainWindowViewModel();
        NodeStateViewModel state = shell.State;

        var published = 0;
        state.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(NodeStateViewModel.NodesTabLabel)) published++;
        };

        // Ahead of the real clock, because the state's own refresh has already
        // stamped a time and a fixed date would fall behind it during the day.
        DateTimeOffset start = DateTimeOffset.Now.AddHours(1);

        state.NodeCount = 1;
        state.PublishTabLabels(start);
        state.NodeCount = 2;
        state.PublishTabLabels(start.AddMilliseconds(400));
        state.NodeCount = 3;
        state.PublishTabLabels(start.AddSeconds(1));

        Assert.Equal(2, published);
    }
}
