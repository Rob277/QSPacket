using QSPacket.App.ViewModels;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Assistant suggestions as the window shows them: one sentence, at most one
/// button, and the same notice settings as the other kinds.
/// </summary>
public class NoticeSuggestionTests
{
    private static NoticesViewModel New(NoticeSettings settings) =>
        new(() => settings, () => { }, () => { });

    private static DateTimeOffset Start => new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static AssistantPortFact Down(string reason = "cannot open COM3", string failed = "COM3") =>
        new(1, "vhf", false, reason, failed);

    [Fact]
    public void A_down_port_becomes_one_suggestion_with_one_button()
    {
        var notices = New(new NoticeSettings());

        notices.SampleAssistant(
            [new AssistantPortFact(1, "vhf", true, "", "")],
            new AssistantNodeFact(TimeSpan.FromMinutes(1), 1), Start);

        Assert.Empty(notices.Items);

        notices.SampleAssistant([Down()], new AssistantNodeFact(TimeSpan.FromMinutes(1), 0), Start.AddSeconds(10));
        Assert.Empty(notices.Items);

        notices.SampleAssistant([Down()], new AssistantNodeFact(TimeSpan.FromMinutes(1), 0), Start.AddMinutes(2));

        var item = Assert.Single(notices.Items);
        Assert.True(item.HasAction);
        Assert.Equal("Show port", item.ActionLabel);
        Assert.Contains("Port vhf has been down", item.Text);
        Assert.Contains("COM3", item.Text);
    }

    [Fact]
    public void The_button_runs_the_window_action_and_dismisses_the_notice()
    {
        var notices = New(new NoticeSettings());
        int shown = 0;
        notices.RunSuggestion = suggestion => shown = suggestion.PortNum;

        notices.SampleAssistant([Down()], new AssistantNodeFact(TimeSpan.FromMinutes(1), 0), Start);
        notices.SampleAssistant([Down()], new AssistantNodeFact(TimeSpan.FromMinutes(1), 0), Start.AddMinutes(1));

        var item = Assert.Single(notices.Items);
        item.Run.Execute(null);

        Assert.Equal(1, shown);
        Assert.Empty(notices.Items);
    }

    [Fact]
    public void Turning_assistant_notices_off_keeps_suggestions_away()
    {
        var notices = New(new NoticeSettings { Assistant = false });

        notices.SampleAssistant([Down()], new AssistantNodeFact(TimeSpan.FromMinutes(1), 0), Start);
        notices.SampleAssistant([Down()], new AssistantNodeFact(TimeSpan.FromMinutes(1), 0), Start.AddMinutes(1));

        Assert.Empty(notices.Items);
    }

    [Fact]
    public void A_silent_hour_carries_the_log_button()
    {
        var notices = New(new NoticeSettings());

        notices.SampleAssistant(
            [new AssistantPortFact(1, "vhf", true, "", "")],
            new AssistantNodeFact(TimeSpan.FromMinutes(61), 1), Start);

        var item = Assert.Single(notices.Items);
        Assert.True(item.HasAction);
        Assert.Equal("Show log", item.ActionLabel);
    }

    [Fact]
    public void The_notice_settings_menu_names_the_assistant_kind()
    {
        var notices = New(new NoticeSettings());

        Assert.Equal("An assistant suggestion: on", notices.AssistantMenuText);

        notices.ToggleAssistantCommand.Execute(null);

        Assert.Equal("An assistant suggestion: off", notices.AssistantMenuText);
    }
}
