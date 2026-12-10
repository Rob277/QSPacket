using QSPacket.App.ViewModels;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The forwarding window's controls: what it sends to the node, and what it
/// refuses to send when the schedule in the box is not usable.
/// </summary>
public sealed class ForwardingControlTests
{
    private sealed class Recorder : IForwardingControls
    {
        public List<string> Calls { get; } = [];

        public ForwardPolicy Policy { get; set; } = new(15, 22, 6, 5);

        public IReadOnlyList<string> SaveResult { get; set; } = [];

        public ForwardPolicy PolicyFor(string callsign) => Policy;

        public string AskNow(string callsign)
        {
            Calls.Add($"now {callsign}");
            return "Asked for now; the next cycle tries this peer.";
        }

        public string Retry(string callsign)
        {
            Calls.Add($"retry {callsign}");
            return "GB7ABC may be tried at the next cycle.";
        }

        public string SetHeld(string callsign, bool held)
        {
            Calls.Add($"hold {callsign} {held}");
            return held ? "held" : "released";
        }

        public Task<IReadOnlyList<string>> SaveScheduleAsync(string callsign, ForwardPolicy policy)
        {
            Calls.Add($"save {callsign} {policy.IntervalMinutes} {policy.WindowStartHour} {policy.WindowEndHour} {policy.RetryLimit}");
            return Task.FromResult(SaveResult);
        }
    }

    private static ForwardingReport Report(params string[] calls) =>
        new(
            new ForwardingSummary("one peer", "", calls.Length, 1, 0),
            calls.Select(c => new ForwardingPeer(
                c, 1, "port 1", [], "due now", "Waiting for the next cycle.", "1 attempt",
                "log: 1 sent, 0 received", "none", [], false)).ToArray());

    private static ForwardingPeer Held(string call) =>
        new(call, 1, "port 1", [], "due now", "Held by the sysop.", "1 attempt",
            "log: 1 sent, 0 received", "none", [], false, true, "Held", "WarnBrush");

    private static ForwardingWindowViewModel Window(Recorder recorder, params string[] calls)
    {
        var vm = new ForwardingWindowViewModel(() => Report(calls), recorder);
        vm.Selected = vm.Peers.FirstOrDefault();
        return vm;
    }

    [Fact]
    public void ChoosingAPeerFillsItsSchedule()
    {
        var vm = Window(new Recorder(), "GB7ABC");

        Assert.Equal(15, vm.EditIntervalMinutes);
        Assert.Equal(22, vm.EditWindowStartHour);
        Assert.Equal(6, vm.EditWindowEndHour);
        Assert.Equal(5, vm.EditRetryLimit);
        Assert.Equal("Window 22 → 06 UTC", vm.WindowLabel);
    }

    [Fact]
    public void AScheduleWithABadHourIsRefusedBeforeItIsSaved()
    {
        var recorder = new Recorder();
        var vm = Window(recorder, "GB7ABC");
        vm.EditWindowStartHour = 24;

        vm.SaveScheduleCommand.Execute(null);

        Assert.Empty(recorder.Calls);
        Assert.Contains("Window start", vm.EditProblems);
    }

    [Fact]
    public void AGoodScheduleIsSavedOnce()
    {
        var recorder = new Recorder();
        var vm = Window(recorder, "GB7ABC");

        vm.SaveScheduleCommand.Execute(null);

        Assert.Single(recorder.Calls, c => c.StartsWith("save GB7ABC"));
        Assert.Equal("", vm.EditProblems);
        Assert.Contains("Schedule saved", vm.Status);
    }

    [Fact]
    public void ARefusalFromTheNodeIsShownNotSwallowed()
    {
        var recorder = new Recorder { SaveResult = ["The config file is read-only."] };
        var vm = Window(recorder, "GB7ABC");

        vm.SaveScheduleCommand.Execute(null);

        Assert.Contains("read-only", vm.EditProblems);
        Assert.DoesNotContain("Schedule saved", vm.Status);
    }

    [Fact]
    public void ForwardNowAsksForThatPeerAndShowsTheAnswer()
    {
        var recorder = new Recorder();
        var vm = Window(recorder, "GB7ABC");

        vm.ForwardPeerNowCommand.Execute(vm.Peers[0]);

        Assert.Contains("now GB7ABC", recorder.Calls);
        Assert.Contains("next cycle", vm.Status);
    }

    /// <summary>
    /// Each card's buttons carry their own peer, so two cards side by side
    /// cannot act on the wrong one, whatever is chosen in the schedule box.
    /// </summary>
    [Fact]
    public void ACardActsOnItsOwnPeerNotOnTheChosenOne()
    {
        var recorder = new Recorder();
        var vm = Window(recorder, "GB7ABC", "GB7XYZ");

        // The schedule box holds the first peer; the second card is pressed.
        vm.Selected = vm.Peers[0];
        vm.ForwardPeerNowCommand.Execute(vm.Peers[1]);

        Assert.Equal(["now GB7XYZ"], recorder.Calls);
    }

    [Fact]
    public void TheHoldButtonNamesItsPeerAndFollowsItsState()
    {
        var recorder = new Recorder();
        var vm = new ForwardingWindowViewModel(
            () => new ForwardingReport(
                new ForwardingSummary("one peer", "", 1, 1, 0),
                [Held("GB7ABC")]),
            recorder);

        vm.ToggleHoldPeerCommand.Execute(vm.Peers[0]);

        Assert.Equal(["hold GB7ABC False"], recorder.Calls);
    }

    [Fact]
    public void NoPeerMeansNoAction()
    {
        var recorder = new Recorder();
        var vm = new ForwardingWindowViewModel(() => Report(), recorder);

        vm.ForwardPeerNowCommand.Execute(null);
        vm.RetryPeerCommand.Execute(null);
        vm.ToggleHoldPeerCommand.Execute(null);
        vm.SaveScheduleCommand.Execute(null);

        Assert.Empty(recorder.Calls);
        Assert.Contains("Choose a peer", vm.EditProblems);
    }

    [Fact]
    public void TheChoiceSurvivesARefresh()
    {
        var recorder = new Recorder();
        var vm = Window(recorder, "GB7ABC", "GB7XYZ");
        vm.Selected = vm.Peers[1];

        vm.Refresh();

        Assert.Equal("GB7XYZ", vm.Selected?.Callsign);
    }

    [Fact]
    public void TheInertControlsAnswerWithoutANode()
    {
        var vm = new ForwardingWindowViewModel(() => Report("GB7ABC"));
        vm.Selected = vm.Peers[0];

        vm.ForwardPeerNowCommand.Execute(vm.Peers[0]);

        Assert.Contains("Nothing is connected", vm.Status);
    }
}
