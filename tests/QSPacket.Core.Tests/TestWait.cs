using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Polls for a result instead of sleeping a guessed amount.
/// <para>
/// A fixed delay is wrong in both directions: too short on a loaded CI runner,
/// and wasted when the work finished in a millisecond. What these waits must
/// not do is give up on a slow machine and report it as a product failure, so
/// the condition is re-checked until the deadline and the failure message
/// carries the text that <i>did</i> arrive, which is usually enough to tell a
/// lost reply from a reply that came too late.
/// </para>
/// </summary>
internal static class TestWait
{
    public static async Task UntilAsync(
        Func<bool> condition,
        string what,
        TimeSpan timeout,
        Func<string>? show = null,
        int pollMs = 25)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(pollMs);
        }

        // One last look: the condition can have turned true during the final
        // pause, and reporting failure then would be a lie about the product.
        if (condition()) return;

        string detail = show is null ? "" : "\nWhat arrived:\n" + show();
        Assert.Fail($"{what} did not happen within {timeout.TotalSeconds:0.#} s.{detail}");
    }
}
