using System.Diagnostics;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The forwarding policy, the backoff, the remembered state and the one
/// decision that the timer and the window both ask. No transport, no clock,
/// no file except the ones these tests make.
/// </summary>
public sealed class ForwardControlTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qspacket-fwd-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);

    private string StatePath => Path.Combine(_dir, "forward-state.json");

    public ForwardControlTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    // ------------------------------------------------------------------ backoff

    [Fact]
    public void TheBackoffDoublesAndStopsAtTheCap()
    {
        var waits = Enumerable.Range(1, 8).Select(f => ForwardBackoff.WaitFor(f).TotalMinutes).ToArray();

        Assert.Equal([2d, 4d, 8d, 16d, 32d, 32d, 32d, 32d], waits);
        Assert.Equal(32, ForwardBackoff.MaxMinutes);
    }

    [Fact]
    public void NoFailureMeansNoWait() =>
        Assert.Equal(TimeSpan.Zero, ForwardBackoff.WaitFor(0));

    [Fact]
    public void TheBackoffIsDescribedInMinutes() =>
        Assert.Contains("16 min", ForwardBackoff.Describe(4));

    // ---------------------------------------------------------------- the window

    [Theory]
    [InlineData(9, 17, 8, false)]
    [InlineData(9, 17, 9, true)]
    [InlineData(9, 17, 16, true)]
    [InlineData(9, 17, 17, false)]
    [InlineData(22, 6, 23, true)]
    [InlineData(22, 6, 1, true)]
    [InlineData(22, 6, 6, false)]
    [InlineData(22, 6, 12, false)]
    [InlineData(0, 0, 3, true)]
    [InlineData(14, 14, 3, true)]
    public void TheWindowDecidesByTheHour(int start, int end, int hour, bool open) =>
        Assert.Equal(open, ForwardPolicies.IsWindowOpen(start, end, new TimeOnly(hour, 30)));

    [Fact]
    public void AWindowThatWrapsSaysSo()
    {
        Assert.Equal("22:00 to 06:00 next day", ForwardPolicies.DescribeWindow(22, 6));
        Assert.Equal("any hour", ForwardPolicies.DescribeWindow(7, 7));
    }

    // ---------------------------------------------------------------- validation

    [Fact]
    public void AGoodPolicyHasNoProblems() =>
        Assert.Empty(ForwardPolicies.Validate("15", "22", "6", "5"));

    [Theory]
    [InlineData("-1", "0", "0", "5", "Interval")]
    [InlineData("1441", "0", "0", "5", "Interval")]
    [InlineData("abc", "0", "0", "5", "Interval")]
    [InlineData("15", "24", "0", "5", "Window start")]
    [InlineData("15", "0", "-1", "5", "Window end")]
    [InlineData("15", "0", "0", "0", "Retry limit")]
    [InlineData("15", "0", "0", "21", "Retry limit")]
    [InlineData("15", "0", "0", "x", "Retry limit")]
    public void ABadPolicyNamesTheField(
        string interval, string start, string end, string limit, string field)
    {
        string problem = Assert.Single(ForwardPolicies.Validate(interval, start, end, limit));
        Assert.Contains(field, problem);
    }

    [Fact]
    public void TextBecomesAPolicyAndIsClamped()
    {
        var policy = ForwardPolicies.FromText("20", "22", "6", "7");

        Assert.Equal(20, policy.IntervalMinutes);
        Assert.Equal(22, policy.WindowStartHour);
        Assert.Equal(6, policy.WindowEndHour);
        Assert.Equal(7, policy.RetryLimit);
    }

    // -------------------------------------------------------------------- state

    [Fact]
    public void FailuresAndAHoldSurviveAReload()
    {
        var store = ForwardStateStore.Load(StatePath);
        store.RecordFailure("GB7ABC", Now, "no answer");
        store.RecordFailure("GB7ABC", Now, "no answer");
        store.Hold("GB7ABC", true);

        var reloaded = ForwardStateStore.Load(StatePath);
        var state = reloaded.For("gb7abc");

        Assert.Equal(2, state.Failures);
        Assert.Equal("no answer", state.LastError);
        Assert.True(state.Held);
    }

    [Fact]
    public void ABrokenFileReadsAsEmpty()
    {
        File.WriteAllText(StatePath, "{ not json");

        var store = ForwardStateStore.Load(StatePath);

        Assert.Equal(0, store.For("GB7ABC").Failures);
    }

    [Fact]
    public void ASuccessClearsTheFailures()
    {
        var store = ForwardStateStore.Load(StatePath);
        store.RecordFailure("GB7ABC", Now, "timeout");
        store.RecordSuccess("GB7ABC", Now.AddMinutes(5));

        var state = store.For("GB7ABC");

        Assert.Equal(0, state.Failures);
        Assert.Equal("", state.LastError);
        Assert.NotNull(state.LastSuccessAt);
    }

    [Fact]
    public void RetryClearsTheFailuresAndTheHold()
    {
        var store = ForwardStateStore.Load(StatePath);
        store.RecordFailure("GB7ABC", Now, "timeout");
        store.Hold("GB7ABC", true);

        store.Retry("GB7ABC");

        var state = store.For("GB7ABC");
        Assert.Equal(0, state.Failures);
        Assert.False(state.Held);
    }

    [Fact]
    public void APriorityIsRememberedAndClamped()
    {
        var store = ForwardStateStore.Load(StatePath);
        store.SetPriority("GB7ABC", 12, 3);
        store.SetPriority("GB7ABC", 13, 99);

        Assert.Equal(3, store.PriorityOf("GB7ABC", 12));
        Assert.Equal(9, store.PriorityOf("GB7ABC", 13));
        Assert.Equal(0, store.PriorityOf("GB7ABC", 14));
    }

    // ---------------------------------------------------------------- decisions

    private static ForwardDecision Decide(
        ForwardPeerState state,
        ForwardPolicy policy,
        bool hasMail = true,
        bool sessionOpen = false,
        DateTimeOffset? now = null) =>
        ForwardDecisions.For(state, policy, hasMail, sessionOpen, now ?? Now);

    [Fact]
    public void AHealthyPeerWithMailIsDue()
    {
        var decision = Decide(new ForwardPeerState(), new ForwardPolicy(15));

        Assert.True(decision.Allowed);
        Assert.False(decision.Stuck);
    }

    [Fact]
    public void TheRetryLimitStopsThePeerAndSaysSo()
    {
        var state = new ForwardPeerState { Failures = 5 };

        var decision = Decide(state, new ForwardPolicy(15, RetryLimit: 5));

        Assert.False(decision.Allowed);
        Assert.True(decision.Stuck);
        Assert.Contains("retry limit", decision.Reason);
    }

    [Fact]
    public void AHoldOutranksTheRetryLimit()
    {
        var state = new ForwardPeerState { Failures = 5, Held = true };

        var decision = Decide(state, new ForwardPolicy(15, RetryLimit: 5));

        Assert.False(decision.Allowed);
        Assert.False(decision.Stuck);
        Assert.Equal(ForwardDecisions.HeldReason, decision.Reason);
    }

    [Fact]
    public void NoMailIsNotWorthTrying()
    {
        var decision = Decide(new ForwardPeerState(), new ForwardPolicy(15), hasMail: false);

        Assert.False(decision.Allowed);
        Assert.Equal(ForwardDecisions.NoMailReason, decision.Reason);
    }

    [Fact]
    public void AnOpenSessionStopsASecondOne()
    {
        var decision = Decide(new ForwardPeerState(), new ForwardPolicy(15), sessionOpen: true);

        Assert.False(decision.Allowed);
        Assert.Contains("session", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnIntervalOfZeroMeansOff()
    {
        var decision = Decide(new ForwardPeerState(), new ForwardPolicy(0));

        Assert.False(decision.Allowed);
        Assert.Equal(ForwardDecisions.OffReason, decision.Reason);
    }

    [Fact]
    public void AClosedWindowStopsTheTry()
    {
        var decision = Decide(new ForwardPeerState(), new ForwardPolicy(15, 22, 6));

        Assert.False(decision.Allowed);
        Assert.Contains("window", decision.Reason, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ABackoffHoldsTheNextTryUntilItHasElapsed()
    {
        var state = new ForwardPeerState { Failures = 3, LastAttemptAt = Now.AddMinutes(-7) };

        var decision = Decide(state, new ForwardPolicy(15));

        Assert.False(decision.Allowed);
        Assert.Contains("Backing off", decision.Reason);
        Assert.Contains("14:01", decision.Reason);

        var later = Decide(state, new ForwardPolicy(15), now: Now.AddMinutes(3));
        Assert.True(later.Allowed);
    }

    [Fact]
    public void APeersOwnIntervalIsNotShorterThanItsLastSuccessPlusThatInterval()
    {
        var state = new ForwardPeerState { LastAttemptAt = Now.AddMinutes(-10), LastSuccessAt = Now.AddMinutes(-10) };

        var tooSoon = Decide(state, new ForwardPolicy(30));
        Assert.False(tooSoon.Allowed);
        Assert.Contains("interval", tooSoon.Reason, StringComparison.OrdinalIgnoreCase);

        Assert.True(Decide(state, new ForwardPolicy(5)).Allowed);
    }

    // ------------------------------------------------------------------- config

    [Fact]
    public void AForwardLineCarriesItsPolicyAndComesBack()
    {
        const string text = """
            NODECALL=W4RSW-7
            FORWARD=GB7ABC,PERSONAL,2,INTERVAL=20,RETRY=7,WINDOW=22-6
            FORWARD=GB7XYZ
            """;

        var config = new ConfigParser().Parse(text);

        var peer = Assert.Single(config.ForwardPeers, p => p.Callsign == "GB7ABC");
        Assert.True(peer.ForwardPersonalMail);
        Assert.Equal(2, peer.PortNum);
        Assert.Equal(20, peer.ForwardIntervalMinutes);
        Assert.Equal(7, peer.RetryLimit);
        Assert.Equal(22, peer.WindowStartHour);
        Assert.Equal(6, peer.WindowEndHour);

        string written = new ConfigParser().Serialize(config);
        Assert.Contains("FORWARD=GB7ABC,PERSONAL,2,INTERVAL=20,RETRY=7,WINDOW=22-6", written);
        Assert.Contains("FORWARD=GB7XYZ", written);
    }

    [Fact]
    public void AWindowPartThatIsNotTwoHoursIsRefused()
    {
        var config = new ConfigParser().Parse("FORWARD=GB7ABC,WINDOW=22");

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("did not understand", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(0, config.ForwardPeers[0].WindowStartHour);
    }

    [Fact]
    public void APeerWithoutItsOwnIntervalFollowsTheNode()
    {
        var config = new ConfigParser().Parse("FORWARD=GB7ABC");
        config.ForwardIntervalMinutes = 15;

        Assert.Equal(15, config.ForwardPeers[0].Policy(15).IntervalMinutes);
        Assert.Equal(ForwardPolicies.DefaultRetryLimit, config.ForwardPeers[0].Policy(15).RetryLimit);
    }
}
