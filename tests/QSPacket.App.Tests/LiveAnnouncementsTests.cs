using QSPacket.App.ViewModels;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The words a screen reader hears for state change. The rules are plain code,
/// so they are tested without a window: a launch is a baseline, a change is
/// news, events that arrive together are said as one, and a repeat a moment
/// later is dropped.
/// </summary>
public sealed class LiveAnnouncementsTests
{
    private static DateTimeOffset Start => new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    private static LivePort[] Ports(params (int Number, bool Up)[] ports) =>
        ports.Select(port => new LivePort(port.Number, port.Up)).ToArray();

    [Fact]
    public void Three_ports_already_up_at_launch_are_not_announced()
    {
        var live = new LiveAnnouncer();
        live.NodeStarted(Start);

        live.State(Ports((1, true), (2, true), (3, true)), [], Start);

        // The start is the only word; the ports are the launch state.
        Assert.Equal("Node started", live.Pump(Start.AddSeconds(2)));
    }

    [Fact]
    public void Nothing_is_announced_before_the_first_reading()
    {
        var live = new LiveAnnouncer();
        live.NodeStarted(Start);
        live.Notice("Port 1 down", Start);

        Assert.Null(live.Pump(Start.AddSeconds(5)));
        Assert.False(live.IsSettled);
    }

    [Fact]
    public void A_port_change_after_the_baseline_is_announced_once()
    {
        var live = new LiveAnnouncer();
        live.State(Ports((1, true)), [], Start);

        live.State(Ports((1, false)), [], Start.AddSeconds(2));

        Assert.Equal("Port 1 down", live.Pump(Start.AddSeconds(3)));

        // Reading the same state again is not a new event.
        live.State(Ports((1, false)), [], Start.AddSeconds(4));

        Assert.Null(live.Pump(Start.AddSeconds(6)));
    }

    [Fact]
    public void Events_within_a_second_are_said_as_one_message()
    {
        var live = new LiveAnnouncer();
        live.State(Ports((1, true), (2, true)), [], Start);

        live.State(Ports((1, false), (2, true)), [], Start.AddSeconds(2));
        live.State(Ports((1, false), (2, false)), [], Start.AddSeconds(2.4));

        // Still gathering.
        Assert.Null(live.Pump(Start.AddSeconds(2.6)));

        Assert.Equal("Port 1 down, Port 2 down", live.Pump(Start.AddSeconds(3.1)));
    }

    [Fact]
    public void The_same_message_inside_a_few_seconds_is_dropped()
    {
        var live = new LiveAnnouncer();
        live.State(Ports((1, true)), [], Start);

        live.Notice("Mail waiting", Start.AddSeconds(2));
        Assert.Equal("New notice: Mail waiting", live.Pump(Start.AddSeconds(3)));

        // The same words again, two and a half seconds later: dropped.
        live.Notice("Mail waiting", Start.AddSeconds(4));
        Assert.Null(live.Pump(Start.AddSeconds(5.5)));

        // Outside the window it is worth saying again.
        live.Notice("Mail waiting", Start.AddSeconds(10));
        Assert.Equal("New notice: Mail waiting", live.Pump(Start.AddSeconds(11)));
    }

    [Fact]
    public void A_reading_with_nothing_changed_says_nothing()
    {
        var live = new LiveAnnouncer();
        live.State(Ports((1, true)), ["W1ABC"], Start);

        for (int n = 1; n <= 5; n++)
            live.State(Ports((1, true)), ["W1ABC"], Start.AddSeconds(n));

        Assert.Null(live.Pump(Start.AddSeconds(6)));
    }

    [Fact]
    public void A_station_arriving_and_leaving_announces_each_arrival()
    {
        var live = new LiveAnnouncer();
        live.State(Ports((1, true)), [], Start);

        live.State(Ports((1, true)), ["W1ABC"], Start.AddSeconds(2));
        Assert.Equal("Incoming session from W1ABC", live.Pump(Start.AddSeconds(3)));

        live.State(Ports((1, true)), [], Start.AddSeconds(6));
        live.State(Ports((1, true)), ["W1ABC"], Start.AddSeconds(8));

        Assert.Equal("Incoming session from W1ABC", live.Pump(Start.AddSeconds(9)));
    }

    [Fact]
    public void A_notice_that_enters_the_list_is_announced_once()
    {
        var notices = NewNotices(new NoticeSettings());
        var announced = new List<string>();
        notices.NoticeAdded += item => announced.Add(item.Text);

        notices.Sample(NoticeSample.Empty, Start);
        notices.Sample(new NoticeSample(1, "W1ABC", [], [], []), Start.AddSeconds(1));
        notices.Sample(new NoticeSample(1, "W1ABC", [], [], []), Start.AddSeconds(2));

        Assert.Equal(["New mail from W1ABC"], announced);
    }

    /// <summary>
    /// The four-item limit keeps the newest. A notice it pushes out was never
    /// on screen, so it is never spoken either.
    /// </summary>
    [Fact]
    public void A_notice_pushed_out_by_the_limit_is_not_announced()
    {
        var notices = NewNotices(new NoticeSettings());
        var announced = new List<string>();
        notices.NoticeAdded += item => announced.Add(item.Text);

        notices.Sample(PortSample(5, up: true), Start);
        notices.Sample(PortSample(5, up: false), Start.AddSeconds(1));

        Assert.Equal(4, notices.Items.Count);
        Assert.Equal(4, announced.Count);

        // The five arrive newest first, so the oldest (port 1) is the one lost.
        Assert.Contains(announced, text => text.Contains("Port 5", StringComparison.Ordinal));
        Assert.DoesNotContain(announced, text => text.Contains("Port 1", StringComparison.Ordinal));
    }

    private static NoticesViewModel NewNotices(NoticeSettings settings) =>
        new(() => settings, () => { }, () => { });

    private static NoticeSample PortSample(int count, bool up) =>
        new(
            0,
            "",
            [],
            Enumerable.Range(1, count)
                .Select(n => new NoticePort(n, up, up ? "" : "unplugged", $"port{n}"))
                .ToArray(),
            []);
}
