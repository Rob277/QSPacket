using QSPacket.Core.Ports;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The two things the Setup window needs to prove a setting before it is used:
/// a CMS login that needs no mailbox, and which PTT methods a serial line can
/// key.
/// </summary>
public class CmsProbeTests
{
    /// <summary>
    /// The Setup window has no mailbox open, so the login probe must work
    /// without one. It reports the failure rather than throwing.
    /// </summary>
    [Fact]
    public async Task A_login_probe_needs_no_mailbox_and_reports_a_failure()
    {
        // Port 1 on loopback is closed, so this fails at once and never leaves
        // the machine.
        var options = new CmsOptions(
            "W4RSW-10", "secret", "127.0.0.1", 1, ConnectTimeout: TimeSpan.FromSeconds(5));

        CmsResult result = await CmsClient.ProbeLoginAsync(options);

        Assert.False(result.Success);
        Assert.False(result.LoggedIn);
        Assert.False(string.IsNullOrWhiteSpace(result.Failure));
    }

    [Fact]
    public async Task A_login_probe_still_refuses_a_missing_callsign()
    {
        var options = new CmsOptions("", "secret", "127.0.0.1", 1);

        await Assert.ThrowsAsync<ArgumentException>(() => CmsClient.ProbeLoginAsync(options));
    }

    [Theory]
    [InlineData("RTS", true)]
    [InlineData("DTR", true)]
    [InlineData("CM108", false)]
    [InlineData("GPIO", false)]
    [InlineData("VOX", false)]
    [InlineData("", false)]
    public void Only_serial_handshake_PTT_can_be_keyed_from_the_settings_window(
        string method, bool testable)
    {
        Assert.Equal(testable, PttLine.IsTestable(method));
    }
}
