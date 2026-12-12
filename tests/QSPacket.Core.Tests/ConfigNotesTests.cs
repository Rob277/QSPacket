using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The notes the main window shows until they are read, and the store that
/// remembers which ones have been.
/// </summary>
public class ConfigNotesTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-notes-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private static QspacketConfig Healthy()
    {
        var config = new QspacketConfig { NodeCall = "W1ABC" };
        config.Ports.Add(new PortConfig { PortNum = 1, Id = "VHF" });
        return config;
    }

    [Fact]
    public void A_node_with_no_callsign_is_told_so()
    {
        var config = Healthy();
        config.NodeCall = "";

        var note = Assert.Single(ConfigNotes.Build(config, safeMode: false, modelMissing: false));

        Assert.Equal("no-callsign", note.Id);
        Assert.Equal(NoteSeverity.Error, note.Severity);
        Assert.Contains("will not go on the air", note.Text);
    }

    [Fact]
    public void A_callsign_silences_the_note()
    {
        Assert.Empty(ConfigNotes.Build(Healthy(), safeMode: false, modelMissing: false));
    }

    // ------------------------------------------------------- port timing

    [Fact]
    public void A_port_that_sets_timing_values_explains_them_in_one_note()
    {
        var config = Healthy();
        config.Ports[0].TxDelay = 200;
        config.Ports[0].SlotTime = 100;

        var note = Assert.Single(ConfigNotes.Build(config, safeMode: false, modelMissing: false));

        Assert.Equal("port-timing-1", note.Id);
        Assert.Equal(NoteSeverity.Info, note.Severity);
        Assert.Contains("Port 1 (VHF) sets TXDELAY=200 ms, SLOTTIME=100 ms", note.Text);
        Assert.Contains("TX delay is how long the radio takes", note.Text);
        Assert.Contains("Slot time is the step", note.Text);
    }

    [Fact]
    public void A_timing_note_never_outranks_a_fault()
    {
        var config = Healthy();
        config.Ports[0].Persist = 63;
        config.NodeCall = "";

        var notes = ConfigNotes.Build(config, safeMode: false, modelMissing: false);

        Assert.Equal("no-callsign", notes[0].Id);
        Assert.Contains(notes, note => note.Id == "port-timing-1");
    }

    [Fact]
    public void Every_timing_directive_has_a_sentence_and_a_usual_value()
    {
        Assert.Equal(4, PortTimings.All.Count);
        Assert.All(PortTimings.All, timing => Assert.True(timing.Meaning.Length > 40));

        Assert.Equal("", PortTimings.Explain("NOT_A_DIRECTIVE"));
        Assert.Contains("usual starting value", PortTimings.Explain("PERSIST"));
        Assert.Contains("63", PortTimings.Explain("PERSIST"));
    }

    [Fact]
    public void Errors_come_before_warnings()
    {
        var config = Healthy();
        config.NodeCall = "";

        var notes = ConfigNotes.Build(config, safeMode: true, modelMissing: false);

        Assert.Equal(2, notes.Count);
        Assert.Equal("safe-mode", notes[0].Id);
        Assert.Equal("no-callsign", notes[1].Id);
        Assert.All(notes, note => Assert.Equal(NoteSeverity.Error, note.Severity));
    }

    [Fact]
    public void No_ports_is_a_warning_not_an_error()
    {
        var config = new QspacketConfig { NodeCall = "W1ABC" };

        var note = Assert.Single(ConfigNotes.Build(config, safeMode: false, modelMissing: false));

        Assert.Equal("no-ports", note.Id);
        Assert.Equal(NoteSeverity.Warning, note.Severity);
    }

    [Fact]
    public void A_telnet_console_on_loopback_is_not_a_note()
    {
        var config = Healthy();
        config.TelnetEnabled = true;
        config.TelnetPort = 2323;
        config.TelnetBind = "127.0.0.1";

        Assert.DoesNotContain(ConfigNotes.Build(config, false, false), note => note.Id == "telnet-exposed");
    }

    [Fact]
    public void A_telnet_console_on_an_address_others_reach_is_a_note()
    {
        var config = Healthy();
        config.TelnetEnabled = true;
        config.TelnetPort = 2323;
        config.TelnetBind = "0.0.0.0";

        var note = Assert.Single(
            ConfigNotes.Build(config, false, false).Where(n => n.Id == "telnet-exposed"));

        Assert.Contains("0.0.0.0:2323", note.Text);
        Assert.Equal(NoteSeverity.Warning, note.Severity);
    }

    [Fact]
    public void A_listener_that_is_off_is_not_a_note()
    {
        var config = Healthy();
        config.TelnetEnabled = false;
        config.TelnetBind = "0.0.0.0";
        config.TelnetPort = 2323;

        Assert.DoesNotContain(ConfigNotes.Build(config, false, false), note => note.Text.Contains("telnet console"));
    }

    [Fact]
    public void A_missing_model_is_a_note()
    {
        var note = Assert.Single(
            ConfigNotes.Build(Healthy(), false, modelMissing: true).Where(n => n.Id == "no-model"));

        Assert.Contains("model file", note.Text);
    }

    [Fact]
    public void A_dismissed_note_stays_dismissed_in_a_new_store()
    {
        new ConfigNoteStore(_dir).Dismiss("no-ports");

        var dismissed = new ConfigNoteStore(_dir).Dismissed();

        Assert.Contains("no-ports", dismissed);
        Assert.DoesNotContain("no-callsign", dismissed);
    }

    [Fact]
    public void Dismissing_twice_keeps_one_id()
    {
        var store = new ConfigNoteStore(_dir);
        store.Dismiss("no-ports");
        store.Dismiss("no-ports");

        Assert.Single(store.Dismissed());
    }

    [Fact]
    public void A_store_with_no_folder_does_nothing()
    {
        var store = new ConfigNoteStore("");

        Assert.Empty(store.Dismissed());
        Assert.False(store.Dismiss("no-ports"));
    }

    [Fact]
    public void A_broken_store_file_is_read_as_empty()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(new ConfigNoteStore(_dir).Path, "not json at all");

        Assert.Empty(new ConfigNoteStore(_dir).Dismissed());
    }

    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void An_old_licence_database_is_named_with_its_age()
    {
        var config = Healthy();
        config.CallsignDbRefreshIntervalDays = 30;

        var notes = ConfigNotes.Build(
            config, false, false, Now.AddDays(-45), Now);

        var note = Assert.Single(notes, n => n.Id == "licence-db-old");
        Assert.Contains("45 day(s) ago", note.Text);
        Assert.Contains("Setup -> Callsigns", note.Text);
        Assert.Contains("will not do it on its own", note.Text);
    }

    [Fact]
    public void A_fresh_database_says_nothing()
    {
        var config = Healthy();
        config.CallsignDbRefreshIntervalDays = 30;

        Assert.DoesNotContain(
            ConfigNotes.Build(config, false, false, Now.AddDays(-3), Now),
            n => n.Id == "licence-db-old");
    }

    [Fact]
    public void A_zero_interval_means_the_database_is_a_one_off_choice()
    {
        var config = Healthy();
        config.CallsignDbRefreshIntervalDays = 0;

        Assert.DoesNotContain(
            ConfigNotes.Build(config, false, false, Now.AddYears(-2), Now),
            n => n.Id == "licence-db-old");
    }

    [Fact]
    public void No_database_date_says_nothing_about_age()
    {
        var config = Healthy();
        config.CallsignDbRefreshIntervalDays = 7;

        Assert.DoesNotContain(
            ConfigNotes.Build(config, false, false, databaseAsOf: null, Now),
            n => n.Id == "licence-db-old");
    }
}
