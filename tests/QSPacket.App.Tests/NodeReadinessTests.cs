using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The two checks that decide whether the node can go on the air, as the
/// Dashboard's readiness checklist shows them. They come from the same notes
/// the console and the Warnings table use, so the words match.
/// </summary>
public class NodeReadinessTests
{
    private static QspacketConfig Configured(string call = "GB7TST")
    {
        var config = new QspacketConfig { NodeCall = call };

        config.Ports.Add(new PortConfig
        {
            PortNum = 1, Id = "VHF", Type = "KISS", Protocol = "AX.25",
        });

        return config;
    }

    [Fact]
    public void AnEmptyConfigNeedsBothALabelAndAPort()
    {
        IReadOnlyList<ReadinessRow> rows = NodeReadiness.Build(new QspacketConfig());

        Assert.Equal(2, rows.Count);

        Assert.Equal("A call sign", rows[0].Title);
        Assert.False(rows[0].IsMet);
        Assert.Equal("To do", rows[0].StateWord);
        Assert.Contains("no callsign", rows[0].Sentence, StringComparison.OrdinalIgnoreCase);

        Assert.Equal("A radio port", rows[1].Title);
        Assert.False(rows[1].IsMet);
    }

    [Fact]
    public void AConfiguredNodePassesBoth()
    {
        IReadOnlyList<ReadinessRow> rows = NodeReadiness.Build(Configured());

        Assert.All(rows, row => Assert.True(row.IsMet, row.Title));
        Assert.All(rows, row => Assert.Equal("Done", row.StateWord));

        // Neutral in both states: a step not taken is not a fault.
        Assert.All(rows, row => Assert.Equal("MutedText", row.StateBrush));
    }

    [Fact]
    public void ANodeWithALabelAndNoPortIsHalfway()
    {
        var config = new QspacketConfig { NodeCall = "GB7TST" };

        IReadOnlyList<ReadinessRow> rows = NodeReadiness.Build(config);

        Assert.True(rows[0].IsMet);
        Assert.False(rows[1].IsMet);
        Assert.Equal("MainText", rows[1].StateBrush);
    }

    [Fact]
    public void AStoppedNodeShowsItsPortsAsStoppedNotDown()
    {
        var state = new NodeStateViewModel(new NodeRuntime()) { NodeRunning = false };

        state.ApplyConfig(Configured());
        state.Refresh();

        PortRow row = Assert.Single(state.Ports);

        Assert.Equal("Stopped", row.StateWord);
        Assert.Equal(LampState.Off, row.Lamp);
        Assert.False(row.IsActive);

        // The port is still counted, so the page does not claim there is none.
        Assert.Equal(1, state.PortsTotal);
        Assert.Equal(0, state.PortsUp);
    }
}
