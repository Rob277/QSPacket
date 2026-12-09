using System.Net;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The counters that make a guess cheap to refuse: wrong sysop passwords per
/// callsign, and new telnet connections per address. The clock is passed in, so
/// no test waits for a lockout to end.
/// </summary>
public sealed class LoginThrottleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FiveWrongPasswords_LockTheCallsign()
    {
        var throttle = new LoginThrottle();

        for (int attempt = 0; attempt < 4; attempt++)
        {
            Assert.False(throttle.IsLocked("W1ABC", Now, out _));
            throttle.RecordFailure("W1ABC", Now);
        }

        Assert.False(throttle.IsLocked("W1ABC", Now, out _));

        throttle.RecordFailure("W1ABC", Now);

        Assert.True(throttle.IsLocked("W1ABC", Now, out TimeSpan retryAfter));
        Assert.Equal(TimeSpan.FromMinutes(15), retryAfter);
    }

    [Fact]
    public void ALockEndsAfterItsLockout()
    {
        var throttle = new LoginThrottle(2, TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(5));

        throttle.RecordFailure("W1ABC", Now);
        throttle.RecordFailure("W1ABC", Now);

        Assert.True(throttle.IsLocked("W1ABC", Now, out _));
        Assert.True(throttle.IsLocked("W1ABC", Now.AddMinutes(4), out _));
        Assert.False(throttle.IsLocked("W1ABC", Now.AddMinutes(5), out _));
    }

    [Fact]
    public void ASuccessClearsEarlierFailures()
    {
        var throttle = new LoginThrottle(2);

        throttle.RecordFailure("W1ABC", Now);
        throttle.RecordSuccess("W1ABC");
        throttle.RecordFailure("W1ABC", Now);

        Assert.False(throttle.IsLocked("W1ABC", Now, out _));
    }

    [Fact]
    public void OneCallsignsFailuresDoNotLockAnother()
    {
        var throttle = new LoginThrottle(1);

        throttle.RecordFailure("W1ABC", Now);

        Assert.True(throttle.IsLocked("W1ABC", Now, out _));
        Assert.False(throttle.IsLocked("K1ZZ", Now, out _));
    }

    [Fact]
    public void FailuresOlderThanTheWindowDoNotAddUp()
    {
        var throttle = new LoginThrottle(3, TimeSpan.FromMinutes(10));

        throttle.RecordFailure("W1ABC", Now);
        throttle.RecordFailure("W1ABC", Now);
        throttle.RecordFailure("W1ABC", Now.AddMinutes(11));

        // Two old failures plus one new one is not three in one window.
        Assert.False(throttle.IsLocked("W1ABC", Now.AddMinutes(11), out _));
    }
}

/// <summary>
/// The connection counter: a few connections per address per minute, and no
/// more, so a loop cannot hold the console's accept queue.
/// </summary>
public sealed class AdmissionWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheWindowAdmitsUpToItsLimit()
    {
        var window = new AdmissionWindow(2, TimeSpan.FromMinutes(1));

        Assert.True(window.TryAdmit("127.0.0.1", Now));
        Assert.True(window.TryAdmit("127.0.0.1", Now));
        Assert.False(window.TryAdmit("127.0.0.1", Now));
        Assert.True(window.TryAdmit("10.0.0.5", Now));
    }

    [Fact]
    public void TheWindowForgetsEventsOlderThanItsWindow()
    {
        var window = new AdmissionWindow(1, TimeSpan.FromMinutes(1));

        Assert.True(window.TryAdmit("127.0.0.1", Now));
        Assert.False(window.TryAdmit("127.0.0.1", Now.AddSeconds(30)));
        Assert.True(window.TryAdmit("127.0.0.1", Now.AddMinutes(1)));
    }
}

/// <summary>
/// Naming a listener that is reachable from outside this computer, and staying
/// quiet about one that is not.
/// </summary>
public sealed class ListenerExposureTests
{
    [Fact]
    public void ALoopbackListenerNeedsNoWarning()
    {
        Assert.Null(ListenerExposure.Warning("Telnet console", IPAddress.Loopback, 6300, "detail"));
        Assert.Null(ListenerExposure.Warning("SNMP agent", IPAddress.IPv6Loopback, 161, "detail"));
    }

    [Fact]
    public void AWildcardListenerIsNamedWithItsPort()
    {
        string? warning = ListenerExposure.Warning("Telnet console", IPAddress.Any, 6300, "detail");

        Assert.NotNull(warning);
        Assert.Contains("Telnet console", warning);
        Assert.Contains("0.0.0.0:6300", warning);
        Assert.Contains("detail", warning);
    }

    [Fact]
    public void AnAddressListenerKeepsTheDetailSentence()
    {
        string? warning = ListenerExposure.Warning(
            "Winlink telnet P2P", IPAddress.Parse("192.168.1.20"), 8772,
            "No password is set.");

        Assert.NotNull(warning);
        Assert.Contains("192.168.1.20:8772", warning);
        Assert.EndsWith("No password is set.", warning);
    }
}
