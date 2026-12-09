using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

public class ForwardingViewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);

    private static ForwardMessageSnapshot Message(
        int number, string from = "W1ABC", int size = 240, int priority = 0, int minutesOld = 30) =>
        new(number, from, "GB7XYZ", size, Now.AddMinutes(-minutesOld), priority);

    private static ForwardPeerSnapshot Peer(
        string call, params ForwardMessageSnapshot[] messages) =>
        new(call, 1, messages, SessionOpen: false);

    private static ForwardAttempt Ok(string peer, int sent, int received, int minutesAgo = 10) =>
        new(peer, Now.AddMinutes(-minutesAgo), sent, received, null);

    private static ForwardAttempt Fail(string peer, string error, int minutesAgo = 10) =>
        new(peer, Now.AddMinutes(-minutesAgo), 0, 0, error);

    private static RuntimeEvent Event(string message, int minutesAgo = 5, DiagnosticSeverity severity = DiagnosticSeverity.Info) =>
        new(Now.AddMinutes(-minutesAgo), severity, "BBS", message);

    [Fact]
    public void PeersAreListedByCall()
    {
        var report = ForwardingView.Build(
            [Peer("GB7ZZZ", Message(1)), Peer("GB7AAA", Message(2)), Peer("GB7MMM", Message(3))],
            [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal(["GB7AAA", "GB7MMM", "GB7ZZZ"], report.Peers.Select(p => p.Callsign));
    }

    [Fact]
    public void MessagesAreOrderedByPriorityThenOldestFirst()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ",
                Message(1, minutesOld: 10),
                Message(2, priority: 5, minutesOld: 60),
                Message(3, minutesOld: 90))],
            [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal([2, 3, 1], report.Peers[0].Messages.Select(m => m.Number));
    }

    [Fact]
    public void ANormalMessageLineNamesTheNumberTheSenderTheSizeAndTheAge()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(12, from: "W1ABC", size: 2400, minutesOld: 90))],
            [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal("#12 W1ABC to GB7XYZ, 2.3 KB, 1 h", report.Peers[0].Messages[0].Text);
    }

    [Fact]
    public void ForwardingOffIsTheReasonWhenThereIsNoInterval()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [], [], interval: null, Now);

        Assert.Equal(ForwardingView.ForwardingOffReason, report.Peers[0].WaitReason);
        Assert.Equal("not scheduled", report.Peers[0].NextAttempt);
        Assert.Equal(ForwardingView.ForwardingOffReason, report.Summary.SecondLine);
    }

    [Fact]
    public void AnEmptyQueueSaysNothingWaitsRatherThanWaiting()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ")], [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal("Nothing waits for this peer.", report.Peers[0].WaitReason);
    }

    [Fact]
    public void AnOpenSessionIsNamedAsTheReason()
    {
        var report = ForwardingView.Build(
            [new ForwardPeerSnapshot("GB7XYZ", 1, [Message(1)], SessionOpen: true)],
            [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Contains("session with this peer is open", report.Peers[0].WaitReason);
    }

    [Fact]
    public void AFailedTryIsNamedWithItsError()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [Fail("GB7XYZ", "no route")], [], TimeSpan.FromMinutes(15), Now);

        Assert.Contains("last try failed (no route)", report.Peers[0].WaitReason);
        Assert.Contains("last error at", report.Peers[0].RetryText);
        Assert.Contains("no route", report.Peers[0].RetryText);
    }

    [Fact]
    public void ARetryLimitOutranksAnOpenSession()
    {
        var report = ForwardingView.Build(
            [new ForwardPeerSnapshot("GB7XYZ", 1, [Message(1)], SessionOpen: true, RetryLimitReached: true)],
            [], [], TimeSpan.FromMinutes(15), Now);

        Assert.StartsWith("No more tries", report.Peers[0].WaitReason);
        Assert.True(report.Peers[0].Stuck);
        Assert.Equal(1, report.Summary.Stuck);
        Assert.Contains("at the retry limit", report.Summary.Line);
    }

    [Fact]
    public void AnOpenSessionOutranksAFailedTry()
    {
        var report = ForwardingView.Build(
            [new ForwardPeerSnapshot("GB7XYZ", 1, [Message(1)], SessionOpen: true)],
            [Fail("GB7XYZ", "no route")], [], TimeSpan.FromMinutes(15), Now);

        Assert.StartsWith("A session with this peer is open", report.Peers[0].WaitReason);
    }

    [Fact]
    public void TheNextAttemptIsTheLastOnePlusTheInterval()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [Ok("GB7XYZ", 1, 0, minutesAgo: 5)], [], TimeSpan.FromMinutes(15), Now);

        // 14:00 now, last try 13:55, next 14:10.
        Assert.Equal("in 10 min (at 14:10)", report.Peers[0].NextAttempt);
    }

    [Fact]
    public void AnOverdueCycleReadsDueNow()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [Ok("GB7XYZ", 1, 0, minutesAgo: 40)], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal("due now", report.Peers[0].NextAttempt);
    }

    [Fact]
    public void APeerWithNoAttemptYetGoesOnTheNextCycle()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal("at the next cycle (every 15 min)", report.Peers[0].NextAttempt);
        Assert.Equal("no attempt in the retained log", report.Peers[0].RetryText);
    }

    [Fact]
    public void TheCountsComeFromTheRetainedAttempts()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))],
            [Ok("GB7XYZ", 2, 1, minutesAgo: 30), Ok("GB7XYZ", 3, 0, minutesAgo: 10)],
            [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal("log: 5 sent, 1 received", report.Peers[0].CountsText);
        Assert.Contains("2 attempts", report.Peers[0].RetryText);
    }

    [Fact]
    public void TheTranscriptKeepsTheNewestLinesForThatPeerOnly()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))],
            [],
            [
                Event("Forward to GB7XYZ: 1 sent, 0 received", minutesAgo: 30),
                Event("Forward to GB7AAA: 2 sent, 0 received", minutesAgo: 20),
                Event("Forward to GB7XYZ: 0 sent, 1 received", minutesAgo: 5),
            ],
            TimeSpan.FromMinutes(15), Now);

        Assert.Equal(2, report.Peers[0].Transcript.Count);
        Assert.Contains("1 received", report.Peers[0].Transcript[0].Message);
    }

    [Fact]
    public void TheTranscriptIsCapped()
    {
        var events = Enumerable.Range(0, 30)
            .Select(i => Event($"Forward to GB7XYZ: {i} sent, 0 received", minutesAgo: i))
            .ToArray();

        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [], events, TimeSpan.FromMinutes(15), Now, transcriptLimit: 10);

        Assert.Equal(10, report.Peers[0].Transcript.Count);
    }

    [Fact]
    public void APeerWithNoLineSaysSo()
    {
        var report = ForwardingView.Build(
            [Peer("GB7XYZ", Message(1))], [], [Event("Port 1 is up")], TimeSpan.FromMinutes(15), Now);

        Assert.Empty(report.Peers[0].Transcript);
        Assert.Equal(ForwardingView.LogEmpty, report.Peers[0].TranscriptEmpty);
    }

    [Fact]
    public void TheSummaryNamesTheWaitingPeersTheMessagesAndTheNextPeer()
    {
        var report = ForwardingView.Build(
            [Peer("GB7ZZZ", Message(1)), Peer("GB7AAA", Message(2)), Peer("GB7MMM")],
            [Ok("GB7AAA", 1, 0, minutesAgo: 5), Ok("GB7ZZZ", 1, 0, minutesAgo: 14)],
            [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal("2 peers waiting, 2 messages", report.Summary.Line);
        Assert.Equal(2, report.Summary.WaitingPeers);
        Assert.Equal(2, report.Summary.Pending);
        // GB7ZZZ was tried 14 minutes ago, so its cycle was due at 14:01; the
        // peer that is due first is the one named, not the first by call.
        Assert.Contains("GB7ZZZ is next", report.Summary.SecondLine);
    }

    [Fact]
    public void AnEmptyNodeSaysNoPeerIsConfigured()
    {
        var report = ForwardingView.Build([], [], [], TimeSpan.FromMinutes(15), Now);

        Assert.Equal(ForwardingView.NoPeers, report.Summary.Line);
        Assert.Empty(report.Peers);
    }

    [Fact]
    public void TheNodeLinesAreReadBackIntoAttempts()
    {
        var attempts = ForwardingView.AttemptsFrom(
        [
            Event("Forward to GB7XYZ: 3 sent, 1 received", minutesAgo: 20),
            Event("Forward to GB7AAA failed: no route to host", minutesAgo: 10, DiagnosticSeverity.Warning),
            Event("Scheduled forward to GB7MMM: timed out", minutesAgo: 5),
            Event("Port 1 is up", minutesAgo: 1),
        ]);

        Assert.Equal(2, attempts.Count);
        Assert.Equal("GB7XYZ", attempts[0].Peer);
        Assert.Equal(3, attempts[0].Sent);
        Assert.Equal(1, attempts[0].Received);
        Assert.Null(attempts[0].Error);
        Assert.Equal("GB7AAA", attempts[1].Peer);
        Assert.Equal("no route to host", attempts[1].Error);
    }

    [Fact]
    public void SizeAndAgeReadAsWords()
    {
        Assert.Equal("240 B", ForwardingView.Size(240));
        Assert.Equal("2.3 KB", ForwardingView.Size(2400));
        Assert.Equal("1.5 MB", ForwardingView.Size(1572864));
        Assert.Equal("under a minute", ForwardingView.Age(TimeSpan.FromSeconds(10)));
        Assert.Equal("5 min", ForwardingView.Age(TimeSpan.FromMinutes(5)));
        Assert.Equal("3 h", ForwardingView.Age(TimeSpan.FromHours(3)));
        Assert.Equal("1 day", ForwardingView.Age(TimeSpan.FromDays(1)));
        Assert.Equal("4 days", ForwardingView.Age(TimeSpan.FromDays(4)));
    }
}
