using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The "is this node ready?" check: one line per fact, problems first, and one
/// sentence under it. It reads values only, so a test needs no node and no port.
/// </summary>
public class NodeCheckTests
{
    private static CheckPort Vhf(bool up = true, string reason = "", string advice = "",
        bool soundcard = true, string ptt = "CM108", string audio = "USB Audio") =>
        new(1, "vhf", up, reason, advice, soundcard, ptt, audio);

    private static CheckFacts Good(params CheckPort[] ports) =>
        new("N0AAA",
            ports.Length > 0 ? ports : [Vhf()],
            LicenceLoaded: true,
            LicenceRecords: 1000,
            AssistantEnabled: false,
            AssistantModelMissing: false);

    [Fact]
    public void A_ready_node_passes_every_check()
    {
        var report = CheckReport.Build(Good());

        Assert.Equal(0, report.Problems);
        Assert.Contains(report.Lines, line => line.Contains("Callsign N0AAA"));
        Assert.Contains(report.Lines, line => line.Contains("The assistant is off"));
        Assert.Contains(report.Lines, line => line.Contains("1 port(s) configured, 1 up"));
        Assert.StartsWith("All", report.Summary);
    }

    [Fact]
    public void No_callsign_is_a_problem_that_names_the_tab()
    {
        var facts = Good() with { Callsign = "" };

        var report = CheckReport.Build(facts);

        var line = Assert.Single(report.Lines, l => l.Contains("No callsign"));
        Assert.StartsWith("FAIL", line);
        Assert.Contains("Setup, Station", line);
        Assert.True(report.Problems >= 1);
    }

    [Fact]
    public void A_down_port_gives_its_reason_and_the_advice_from_the_chain()
    {
        var facts = Good(Vhf(up: false, reason: "cannot open COM3",
            advice: "Check that the cable is seated and the TNC is switched on."));

        var report = CheckReport.Build(facts);

        var line = Assert.Single(report.Lines, l => l.Contains("Port vhf is down"));
        Assert.StartsWith("FAIL", line);
        Assert.Contains("cannot open COM3", line);
        Assert.Contains("cable is seated", line);
    }

    [Fact]
    public void An_empty_licence_database_is_a_problem_with_the_fix()
    {
        var facts = Good() with { LicenceLoaded = true, LicenceRecords = 0 };

        var report = CheckReport.Build(facts);

        var line = Assert.Single(report.Lines, l => l.Contains("has no records"));
        Assert.StartsWith("FAIL", line);
        Assert.Contains("Setup, Callsigns", line);
    }

    [Fact]
    public void No_licence_database_is_a_note_not_a_fault()
    {
        var facts = Good() with { LicenceLoaded = false, LicenceRecords = 0 };

        var report = CheckReport.Build(facts);

        var line = Assert.Single(report.Lines, l => l.Contains("No licence database"));
        Assert.StartsWith("--", line);
        Assert.Equal(0, report.Problems);
    }

    [Fact]
    public void An_assistant_with_no_model_is_a_problem_and_an_off_assistant_is_not()
    {
        var missing = CheckReport.Build(Good() with
        {
            AssistantEnabled = true,
            AssistantModelMissing = true,
        });

        Assert.Contains(missing.Lines, l => l.StartsWith("FAIL") && l.Contains("model file is not there"));

        var ready = CheckReport.Build(Good() with { AssistantEnabled = true });

        Assert.Contains(ready.Lines, l => l.Contains("its model is there"));
    }

    [Fact]
    public void A_soundcard_port_with_no_PTT_or_audio_names_both_problems()
    {
        var facts = Good(Vhf(ptt: "", audio: ""));

        var report = CheckReport.Build(facts);

        Assert.Contains(report.Lines, l => l.Contains("no PTT method"));
        Assert.Contains(report.Lines, l => l.Contains("no audio device named"));
        Assert.Equal(2, report.Problems);
    }

    [Fact]
    public void Problems_come_first_and_the_summary_counts_them()
    {
        var report = CheckReport.Build(Good(Vhf(up: false, reason: "port is stopped"))
            with
            { Callsign = "" });

        Assert.StartsWith("FAIL", report.Lines[0]);
        Assert.Contains($"{report.Problems} of {report.Items.Count} checks need you", report.Summary);
    }
}
