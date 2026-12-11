using Avalonia.Media;
using QSPacket.App.Converters;
using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Services line on the Dashboard: what it lists, what word it uses, and
/// that a failed service reaches Attention with an action. The words come from
/// the states the host already reports, so nothing here waits on a service.
/// </summary>
public class ServiceLineTests
{
    private static ServiceReadings Read(bool rms = true, string rmsState = "stopped",
        bool hf = true, string hfState = "Off") =>
        new(rms, rmsState, hf, hfState);

    [Fact]
    public void AConfiguredServiceThatIsSwitchedOffSaysOff()
    {
        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(
            Read(rmsState: "stopped", hfState: "Off"));

        Assert.Equal(2, lines.Count);
        Assert.Equal("Winlink RMS", lines[0].Name);
        Assert.Equal("Off", lines[0].StateWord);
        Assert.Equal(LampState.Off, lines[0].Lamp);
        Assert.False(lines[0].IsFault);

        Assert.Equal("Winlink HF (ARDOP)", lines[1].Name);
        Assert.Equal("Off", lines[1].StateWord);
    }

    [Fact]
    public void AnUnconfiguredServiceIsAbsent()
    {
        Assert.Empty(ServiceLines.Build(Read(rms: false, hf: false)));

        // One half configured: one row, not two.
        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(Read(rms: false, hfState: "Off"));

        Assert.Single(lines);
        Assert.Equal("Winlink HF (ARDOP)", lines[0].Name);
    }

    [Fact]
    public void ARunningServiceSaysOn()
    {
        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(
            Read(hfState: "Running: GB7TST on 127.0.0.1:8515"));

        Assert.Equal(LampState.Up, lines[1].Lamp);
        Assert.Equal("On", lines[1].StateWord);
        Assert.Equal("", lines[1].Sentence);
    }

    [Fact]
    public void AStartingServiceIsNeutralAndHollow()
    {
        // Starting is a wait, not a fault and not a warning: the marker is a
        // hollow ring in the muted shade, and it is never the amber a warning
        // wears. The word says the rest.
        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(Read(rmsState: "starting"));
        ServiceLine rms = lines[0];

        Assert.Equal("Starting", rms.StateWord);
        Assert.Equal(LampState.Off, rms.Lamp);
        Assert.False(rms.IsFault);

        IBrush? stroke = StateBrushConverter.StateBrush(LampState.Off);
        IBrush? warning = ThemedBrushes.Get("WarnBrush", "#E6B45D");

        Assert.NotEqual(warning, stroke);
        Assert.Same(Brushes.Transparent, StateFillConverter.Fill(LampState.Off));
    }

    [Fact]
    public void AFailedServiceKeepsItsSentenceAndReachesAttentionWithAnAction()
    {
        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(
            Read(hfState: "Failed: ARDOPCALL is empty."));

        ServiceLine hf = lines[1];

        Assert.Equal(LampState.Fault, hf.Lamp);
        Assert.Equal("Failed", hf.StateWord);
        Assert.Equal("Failed: ARDOPCALL is empty.", hf.Sentence);
        Assert.True(hf.HasAction);
        Assert.Equal("Open Setup", hf.ActionLabel);

        List<ActivityRow> rows = DashboardFeed.ServiceFaults(lines);

        ActivityRow row = Assert.Single(rows);
        Assert.Equal("Failed: ARDOPCALL is empty.", row.Text);
        Assert.Equal("error", row.Severity);
        Assert.Equal(ServiceLines.SetupSection, row.ActionKey);
    }

    [Fact]
    public void AFailureTheLogAlreadyNotesIsOneRowAndKeepsTheAction()
    {
        // The host logs the same ARDOPCALL failure as an error note. One fact,
        // one line, and it is the line that carries the way to fix it.
        var faults = new List<ActivityRow>
        {
            new("", "error", "Failed: ARDOPCALL is empty.", ActivityEntry.Error),
        };

        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(
            Read(hfState: "Failed: ARDOPCALL is empty."));

        DashboardFeed.MergeServiceFaults(faults, lines);

        ActivityRow row = Assert.Single(faults);
        Assert.Equal(ServiceLines.SetupSection, row.ActionKey);
        Assert.Equal("Open Setup", row.ActionLabel);
    }
}
