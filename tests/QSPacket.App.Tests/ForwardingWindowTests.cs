using QSPacket.App.ViewModels;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.App.Tests;

public class ForwardingWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);

    private static ForwardingReport Report(params ForwardPeerSnapshot[] peers) =>
        ForwardingView.Build(
            peers,
            [new ForwardAttempt("GB7XYZ", Now.AddMinutes(-5), 2, 1, null)],
            [],
            TimeSpan.FromMinutes(15),
            Now);

    [Fact]
    public void RefreshFillsTheSummaryAndThePeers()
    {
        var vm = new ForwardingWindowViewModel(() => Report(
            new ForwardPeerSnapshot("GB7XYZ", 1,
                [new ForwardMessageSnapshot(3, "W1ABC", "GB7XYZ", 240, Now.AddMinutes(-30))], false)));

        Assert.Equal("1 peer waiting, 1 message", vm.SummaryLine);
        Assert.Single(vm.Peers);
        Assert.Equal("GB7XYZ", vm.Peers[0].Callsign);
        Assert.Equal("in 10 min (at 14:10)", vm.Peers[0].NextAttempt);
        Assert.NotEqual("never", vm.UpdatedAt);
    }

    [Fact]
    public void TheStatusSaysHowManyPeersAndThatNothingIsSent()
    {
        var vm = new ForwardingWindowViewModel(() => Report(
            new ForwardPeerSnapshot("GB7XYZ", 1, [], false),
            new ForwardPeerSnapshot("GB7AAA", 1, [], false)));

        Assert.Contains("2 peers listed", vm.Status);
        Assert.Contains("Nothing here sends or changes anything", vm.Status);
    }

    [Fact]
    public void AnEmptyNodeSaysNoPeerIsConfigured()
    {
        var vm = new ForwardingWindowViewModel(() => Report());

        Assert.Empty(vm.Peers);
        Assert.Equal(ForwardingView.NoPeers, vm.SummaryLine);
        Assert.Equal(ForwardingView.NoPeers, vm.Status);
    }

    [Fact]
    public void ASecondRefreshReplacesTheListRatherThanAppending()
    {
        int calls = 0;

        var vm = new ForwardingWindowViewModel(() =>
        {
            calls++;
            return calls == 1
                ? Report(new ForwardPeerSnapshot("GB7XYZ", 1, [], false))
                : Report(new ForwardPeerSnapshot("GB7XYZ", 1, [], false), new ForwardPeerSnapshot("GB7AAA", 1, [], false));
        });

        Assert.Single(vm.Peers);

        vm.Refresh();

        Assert.Equal(2, vm.Peers.Count);
    }

    [Fact]
    public void AReadingThatFailsSaysSoAndKeepsTheOldList()
    {
        bool fail = false;

        var vm = new ForwardingWindowViewModel(() => fail
            ? throw new InvalidOperationException("the store is busy")
            : Report(new ForwardPeerSnapshot("GB7XYZ", 1, [], false)));

        fail = true;
        vm.Refresh();

        Assert.Contains("Could not read the forwarding state", vm.Status);
        Assert.Contains("the store is busy", vm.Status);
        Assert.Single(vm.Peers);
    }
}
