using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The modem supervisor's bookkeeping: how often a device came back, what it
/// last said, and when to stop trying. Directory and modem sessions report
/// through this, so the numbers on screen are counted, not guessed.
/// </summary>
public sealed class ModemWatchdogTests
{
    [Fact]
    public void AFailedAttemptCountsAndDoublesTheWait()
    {
        var watchdog = new ModemWatchdog(
            3, TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(2));

        Assert.Equal(TimeSpan.FromSeconds(10), watchdog.NextDelay);
        Assert.False(watchdog.Failed("connection refused"));

        Assert.Equal(1, watchdog.FailedReconnects);
        Assert.Equal("connection refused", watchdog.LastFailure);
        Assert.Equal(TimeSpan.FromSeconds(20), watchdog.NextDelay);

        Assert.False(watchdog.Failed("connection refused"));
        Assert.Equal(TimeSpan.FromSeconds(40), watchdog.NextDelay);
    }

    [Fact]
    public void TheThirdFailure_GivesUpWithTheReason()
    {
        var watchdog = new ModemWatchdog(3, device: "The ARDOP modem");

        watchdog.Failed("no such host");
        watchdog.Failed("no such host");

        Assert.False(watchdog.HasGivenUp);
        Assert.True(watchdog.Failed("timed out"));

        Assert.True(watchdog.HasGivenUp);
        Assert.Contains("ARDOP modem", watchdog.GiveUpReason);
        Assert.Contains("3 attempts", watchdog.GiveUpReason);
        Assert.Contains("timed out", watchdog.GiveUpReason);

        // A given-up supervisor stays given up: the next start is a reload.
        Assert.True(watchdog.Failed("anything"));
    }

    [Fact]
    public void ARecoveryCountsAndStartsTheWaitAgain()
    {
        var watchdog = new ModemWatchdog(3, TimeSpan.FromSeconds(10));

        watchdog.Failed("gone");
        watchdog.Failed("gone");
        watchdog.Recovered();

        Assert.Equal(1, watchdog.RestartCount);
        Assert.Equal(0, watchdog.FailedReconnects);
        Assert.Null(watchdog.LastFailure);
        Assert.Equal(TimeSpan.FromSeconds(10), watchdog.NextDelay);
        Assert.False(watchdog.HasGivenUp);
    }

    [Fact]
    public void TheWaitNeverGrowsBeyondItsMaximum()
    {
        var watchdog = new ModemWatchdog(10, TimeSpan.FromSeconds(60), TimeSpan.FromMinutes(2));

        for (int attempt = 0; attempt < 9; attempt++) watchdog.Failed("gone");

        Assert.True(watchdog.NextDelay <= TimeSpan.FromMinutes(2));
    }
}

/// <summary>
/// The marker that tells a crash from a clean stop. A file that is still there
/// on the next start is the whole detection: no guessing from logs.
/// </summary>
public sealed class SafeModeMarkerTests
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-marker-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void AMarkerLeftByACrashedRun_IsFoundOnTheNextStart()
    {
        SafeModeMarker.Set(_dir);

        Assert.True(SafeModeMarker.IsSet(_dir));

        // A clean stop removes it.
        SafeModeMarker.Clear(_dir);
        Assert.False(SafeModeMarker.IsSet(_dir));
    }

    [Fact]
    public void AMissingFolderIsNotACrash()
    {
        Assert.False(SafeModeMarker.IsSet(Path.Combine(_dir, "never-used")));
        Assert.False(SafeModeMarker.IsSet(""));

        // Clearing a marker that is not there is harmless.
        SafeModeMarker.Clear(_dir);
    }

    [Fact]
    public void TheMarkerSaysWhenTheRunStarted()
    {
        SafeModeMarker.Set(_dir);

        string text = File.ReadAllText(SafeModeMarker.PathIn(_dir));

        Assert.True(DateTimeOffset.TryParse(text, out _));

        SafeModeMarker.Clear(_dir);
    }
}
