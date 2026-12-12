using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The status bar answers a save, a reload or a backup for a few seconds. A
/// success gives the bar back to the node summary; a failure stays, so a line
/// a sysop needs to read cannot disappear before they look.
/// </summary>
public sealed class StatusBarMessageTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private const string Saved = "Saved to C:\\qspacket\\qspacket.cfg";
    private const string Failed = "Could not save the configuration: access denied";

    [Fact]
    public void A_saved_message_shows_for_eight_seconds_and_the_summary_returns()
    {
        StatusBarViewModel bar = Bar();
        string summary = bar.StatusLine;

        bar.Say(Saved, Now);

        Assert.True(bar.HasMessage);
        Assert.Equal(Saved, bar.DisplayLine);

        bar.Expire(Now.AddSeconds(7));
        Assert.Equal(Saved, bar.DisplayLine);

        bar.Expire(Now.AddSeconds(8));
        Assert.False(bar.HasMessage);
        Assert.Equal(summary, bar.DisplayLine);
    }

    /// <summary>The one-second refresh must not steal the bar back.</summary>
    [Fact]
    public void The_refresh_leaves_the_message_in_place()
    {
        StatusBarViewModel bar = Bar();

        bar.Say(Saved, Now);
        bar.Apply("W1ABC", "TEST", 2, 2, 3, 1, 4, "1h", 1);

        Assert.Equal(Saved, bar.DisplayLine);
    }

    [Fact]
    public void A_failure_stays_until_the_next_action()
    {
        StatusBarViewModel bar = Bar();

        bar.Say(Saved, Now);
        bar.SayFailure(Failed);

        bar.Expire(Now.AddHours(1));

        Assert.True(bar.HasMessage);
        Assert.Equal(Failed, bar.DisplayLine);

        // The next action replaces it, and that one ends on time.
        bar.Say(Saved, Now.AddHours(1));
        bar.Expire(Now.AddHours(1).AddSeconds(8));

        Assert.False(bar.HasMessage);
        Assert.Equal(bar.StatusLine, bar.DisplayLine);
    }

    private static StatusBarViewModel Bar()
    {
        var bar = new StatusBarViewModel();

        bar.Apply("W1ABC", "TEST", 2, 2, 3, 1, 4, "1h", 0);

        return bar;
    }
}
