using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The notices now live in the status bar: one item with a count of what has
/// arrived since it was last read, and a list above the bar that carries each
/// notice's own actions.
/// </summary>
public sealed class NoticesStatusBarTests
{
    private static DateTimeOffset Start => new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static NoticesViewModel New(NoticeSettings settings) =>
        new(() => settings, () => { }, () => { });

    private static NoticeSample Mail(int count, string from) =>
        new(count, from, [], [], []);

    [Fact]
    public void The_count_steps_and_opening_the_list_marks_it_read()
    {
        var notices = New(new NoticeSettings());

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(Mail(1, "W1ABC"), Start.AddSeconds(1));

        Assert.Equal(1, notices.UnreadCount);
        Assert.Equal("Notices 1", notices.Label);

        notices.ToggleListCommand.Execute(null);

        Assert.True(notices.IsOpen);
        Assert.Equal(0, notices.UnreadCount);
        Assert.Equal("Notices", notices.Label);

        // Something new after it was read counts again.
        notices.Sample(Mail(2, "K2DEF"), Start.AddSeconds(2));

        Assert.Equal(1, notices.UnreadCount);
        Assert.Equal("Notices 1", notices.Label);
        Assert.Equal(2, notices.Items.Count);
    }

    /// <summary>The screen reader hears the count before it opens the list.</summary>
    [Fact]
    public void The_accessible_name_carries_the_unread_count()
    {
        var notices = New(new NoticeSettings());

        Assert.Equal("Notices. Opens the list", notices.AccessibleName);

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(Mail(1, "W1ABC"), Start.AddSeconds(1));

        Assert.Equal("Notices, 1 unread. Opens the list", notices.AccessibleName);

        notices.Sample(Mail(2, "K2DEF"), Start.AddSeconds(2));

        Assert.Equal("Notices, 2 unread. Opens the list", notices.AccessibleName);
    }

    /// <summary>
    /// The fourth-limit rule is the old overlay's: a new notice drops the
    /// oldest, read or not. That includes an unread suggestion, so the count
    /// can fall without anything being read.
    /// </summary>
    [Fact]
    public void The_fifth_notice_drops_the_oldest_unread_one()
    {
        var notices = New(new NoticeSettings());

        notices.Sample(NoticeSample.Empty, Start);
        notices.SampleAssistant(
            [new AssistantPortFact(1, "vhf", true, "", "", TxDelay: 0)],
            new AssistantNodeFact(TimeSpan.Zero, 1),
            Start);

        Assert.Equal(NoticeKind.Assistant, Assert.Single(notices.Items).Notice.Kind);
        Assert.True(notices.HasUnread);

        for (int n = 1; n <= 4; n++)
            notices.Sample(Mail(n, $"W{n}ABC"), Start.AddSeconds(n));

        Assert.Equal(4, notices.Items.Count);
        Assert.DoesNotContain(notices.Items, item => item.Notice.Kind == NoticeKind.Assistant);
        Assert.Equal(4, notices.UnreadCount);
    }

    [Fact]
    public void The_second_click_closes_the_list()
    {
        var notices = New(new NoticeSettings());

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(Mail(1, "W1ABC"), Start.AddSeconds(1));

        notices.ToggleListCommand.Execute(null);
        notices.ToggleListCommand.Execute(null);

        Assert.False(notices.IsOpen);
    }

    [Fact]
    public void Dismiss_takes_one_notice_and_leaves_the_others()
    {
        var notices = New(new NoticeSettings());

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(Mail(1, "W1ABC"), Start.AddSeconds(1));
        notices.Sample(Mail(2, "K2DEF"), Start.AddSeconds(2));

        Assert.Equal(2, notices.Items.Count);

        notices.Items[0].Dismiss.Execute(null);

        Assert.Single(notices.Items);
        Assert.Equal(1, notices.UnreadCount);
    }

    [Fact]
    public void A_kind_that_is_off_is_not_added()
    {
        var notices = New(new NoticeSettings { NewMail = false });

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(Mail(1, "W1ABC"), Start.AddSeconds(1));

        Assert.Empty(notices.Items);
        Assert.Equal(0, notices.UnreadCount);
    }

    /// <summary>A scheduled forwarding run is off by default, and stays off.</summary>
    [Fact]
    public void A_forwarding_run_stays_off_at_the_default()
    {
        var notices = New(new NoticeSettings());
        var events = new[]
        {
            new RuntimeEvent(
                Start, DiagnosticSeverity.Info, "FORWARD", "Forward to PEER: 2 sent, 0 failed"),
        };

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(new NoticeSample(0, "", [], [], events), Start.AddSeconds(1));

        Assert.Empty(notices.Items);
    }

    /// <summary>
    /// The suggestion's own button still reaches the TXDELAY proposal, and the
    /// proposal still waits for a yes: nothing is written by the notice.
    /// </summary>
    [Fact]
    public async Task The_propose_change_button_reaches_the_confirmation_bar()
    {
        await using var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-notices-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        main.Notices.SampleAssistant(
            [new AssistantPortFact(1, "vhf", true, "", "", TxDelay: 0)],
            new AssistantNodeFact(TimeSpan.Zero, 1),
            Start);

        NoticeItem item = Assert.Single(main.Notices.Items);

        Assert.Equal("Propose change", item.ActionLabel);

        item.Run.Execute(null);

        Assert.True(main.HasPendingAction);
        Assert.Contains("TXDELAY=300", main.PendingAction);
        Assert.Contains("was 0", main.PendingAction);
        Assert.Empty(main.Notices.Items);
    }
}
