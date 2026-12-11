using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The assistant's fixed rules: they read facts the node already has, call no
/// model, change nothing, and each one speaks once an hour at most.
/// </summary>
public class AssistantRulesTests
{
    private static readonly DateTimeOffset Start =
        new(2026, 12, 11, 9, 0, 0, TimeSpan.Zero);

    private static AssistantPortFact Port(int num, bool up, string reason = "", string failed = "") =>
        new(num, num == 1 ? "vhf" : $"port{num}", up, reason, failed);

    private static AssistantNodeFact QuietNode => new(TimeSpan.FromMinutes(5), 1);

    [Fact]
    public void A_port_down_for_a_minute_gets_one_sentence_naming_the_failed_link()
    {
        var rules = new AssistantRules();

        Assert.Empty(rules.Evaluate([Port(1, true)], QuietNode, Start));
        Assert.Empty(rules.Evaluate(
            [Port(1, false, "cannot open COM3", "COM3")], QuietNode, Start.AddSeconds(30)));

        var found = rules.Evaluate(
            [Port(1, false, "cannot open COM3", "COM3")], QuietNode, Start.AddMinutes(2));

        var one = Assert.Single(found);
        Assert.Contains("Port vhf has been down", one.Text);
        Assert.Contains("cannot open COM3", one.Text);
        Assert.Contains("COM3", one.Text);
        Assert.Equal("Show port", one.ActionLabel);
        Assert.Equal(1, one.PortNum);
    }

    [Fact]
    public void A_port_already_down_at_the_first_reading_is_not_news()
    {
        var rules = new AssistantRules();

        Assert.Empty(rules.Evaluate(
            [Port(1, false, "cannot open COM3")], QuietNode, Start));

        Assert.Single(rules.Evaluate(
            [Port(1, false, "cannot open COM3")], QuietNode, Start.AddMinutes(1)));
    }

    [Fact]
    public void The_same_down_port_speaks_once_in_an_hour()
    {
        var rules = new AssistantRules();
        rules.Evaluate([Port(1, true)], QuietNode, Start);
        rules.Evaluate([Port(1, false, "cannot open COM3")], QuietNode, Start.AddSeconds(5));

        Assert.Single(rules.Evaluate(
            [Port(1, false, "cannot open COM3")], QuietNode, Start.AddSeconds(70)));

        Assert.Empty(rules.Evaluate(
            [Port(1, false, "cannot open COM3")], QuietNode, Start.AddMinutes(10)));

        // An hour later, and still down, it is worth saying again.
        Assert.Single(rules.Evaluate(
            [Port(1, false, "cannot open COM3")], QuietNode, Start.AddMinutes(62)));
    }

    [Fact]
    public void A_port_that_keeps_going_down_is_called_flapping()
    {
        var rules = new AssistantRules();

        int second = 0;

        var found = new List<AssistantSuggestion>();

        void Reading(bool up)
        {
            found.AddRange(rules.Evaluate(
                [Port(1, up, up ? "" : "cannot open COM3")], QuietNode, Start.AddSeconds(second)));
            second += 10;
        }

        Reading(true);
        Reading(false);
        Reading(true);
        Reading(false);
        Reading(true);
        Reading(false);

        // The third down in a minute is what makes it flapping.
        var flap = Assert.Single(found, s => s.Id == "port-flap-1");
        Assert.Contains("3 times", flap.Text);
        Assert.Equal("Show log", flap.ActionLabel);

        // And it does not repeat on the next reading.
        Assert.DoesNotContain(
            rules.Evaluate([Port(1, false, "cannot open COM3")], QuietNode, Start.AddSeconds(second)),
            s => s.Id == "port-flap-1");
    }

    [Fact]
    public void A_node_silent_for_an_hour_with_a_port_up_gets_a_suggestion()
    {
        var rules = new AssistantRules();

        var node = new AssistantNodeFact(TimeSpan.FromMinutes(61), 1);

        var one = Assert.Single(rules.Evaluate([Port(1, true)], node, Start));

        Assert.Contains("No port has sent a frame for an hour", one.Text);
        Assert.Equal(AssistantAction.ShowLog, one.Action);
    }

    [Fact]
    public void A_quiet_node_with_no_port_up_gets_no_silent_hour_suggestion()
    {
        var rules = new AssistantRules();

        var node = new AssistantNodeFact(TimeSpan.FromHours(3), 0);

        Assert.Empty(rules.Evaluate([Port(1, false, "stopped")], node, Start));
    }

    [Fact]
    public void A_port_with_TXDELAY_zero_proposes_one_change_and_names_the_value()
    {
        var rules = new AssistantRules();

        var port = new AssistantPortFact(1, "vhf", true, "", "", TxDelay: 0);

        var one = Assert.Single(rules.Evaluate([port], QuietNode, Start));

        Assert.Equal(AssistantAction.ProposeChange, one.Action);
        Assert.Equal("TXDELAY", one.Directive);
        Assert.Equal("0", one.OldValue);
        Assert.Equal("300", one.NewValue);
        Assert.Equal("Propose change", one.ActionLabel);
        Assert.Contains("TXDELAY 0", one.Text);
    }

    [Fact]
    public void A_usual_TXDELAY_proposes_nothing()
    {
        var rules = new AssistantRules();

        Assert.Empty(rules.Evaluate(
            [new AssistantPortFact(1, "vhf", true, "", "", TxDelay: 300)], QuietNode, Start));

        // No value in the config means the 300 ms default is in force.
        Assert.Empty(rules.Evaluate(
            [new AssistantPortFact(1, "vhf", true, "", "", TxDelay: null)], QuietNode, Start));
    }

    [Fact]
    public void The_TXDELAY_proposal_is_held_to_once_an_hour()
    {
        var rules = new AssistantRules();
        var port = new AssistantPortFact(1, "vhf", true, "", "", TxDelay: 0);

        Assert.Single(rules.Evaluate([port], QuietNode, Start));
        Assert.Empty(rules.Evaluate([port], QuietNode, Start.AddMinutes(30)));
        Assert.Single(rules.Evaluate([port], QuietNode, Start.AddMinutes(61)));
    }

    private static AssistantNodeFact NodeWith(
        IEnumerable<DateTimeOffset> failures, bool licenceCheck = false) =>
        new(TimeSpan.FromMinutes(5), 1, failures.ToList(), licenceCheck);

    [Fact]
    public void Five_failed_connects_in_ten_minutes_are_called_out()
    {
        var rules = new AssistantRules();

        var failures = Enumerable.Range(0, 5).Select(i => Start.AddMinutes(-i)).ToList();

        var one = Assert.Single(
            rules.Evaluate([], NodeWith(failures), Start), s => s.Id == "connect-failures");

        Assert.Contains("could not connect", one.Text);
        Assert.Equal("Show log", one.ActionLabel);
    }

    [Fact]
    public void Four_failed_connects_are_not_enough()
    {
        var rules = new AssistantRules();

        var failures = Enumerable.Range(0, 4).Select(i => Start.AddMinutes(-i)).ToList();

        Assert.DoesNotContain(
            rules.Evaluate([], NodeWith(failures), Start), s => s.Id == "connect-failures");
    }

    [Fact]
    public void Failed_connects_older_than_ten_minutes_age_out()
    {
        var rules = new AssistantRules();

        // Five failures, all more than ten minutes old, plus one recent: the
        // old ones must not keep the rule awake.
        var failures = Enumerable.Range(0, 5)
            .Select(i => Start.AddMinutes(-11 - i))
            .Append(Start.AddMinutes(-1))
            .ToList();

        Assert.DoesNotContain(
            rules.Evaluate([], NodeWith(failures), Start), s => s.Id == "connect-failures");
    }

    [Fact]
    public void A_licence_check_with_no_records_is_explained_once_without_a_button()
    {
        var rules = new AssistantRules();

        var one = Assert.Single(
            rules.Evaluate([], NodeWith([], licenceCheck: true), Start), s => s.Id == "licence-empty");

        Assert.Equal(AssistantAction.Explain, one.Action);
        Assert.Equal("", one.ActionLabel);
        Assert.Contains("Import a database", one.Text);

        // The hourly guard holds the same sentence back.
        Assert.DoesNotContain(
            rules.Evaluate([], NodeWith([], licenceCheck: true), Start.AddMinutes(10)),
            s => s.Id == "licence-empty");
    }

    [Fact]
    public void No_licence_check_asked_means_no_sentence()
    {
        var rules = new AssistantRules();

        Assert.DoesNotContain(
            rules.Evaluate([], NodeWith([], licenceCheck: false), Start), s => s.Id == "licence-empty");
    }

    [Fact]
    public void Assistant_notices_are_on_by_default_and_can_be_turned_off()
    {
        var settings = new NoticeSettings();
        Assert.True(settings.IsOn(NoticeKind.Assistant));

        settings.Assistant = false;
        Assert.False(settings.Copy().IsOn(NoticeKind.Assistant));
    }
}
