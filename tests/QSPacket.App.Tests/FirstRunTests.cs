using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// What Setup's Start tab does: a starting point, an imported file, and what the
/// main window says about the node right now.
/// </summary>
public class FirstRunTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-first-run-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    private MainWindowViewModel Build(Action<QspacketConfig>? edit = null)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        edit?.Invoke(main.Config);
        return main;
    }

    private const string BpqFile = """
        ; a small BPQ node
        NODECALL=K1ABC-7
        NODEALIAS=K1ABC

        PORT
         PORTNUM=1
         ID=VHF
         TYPE=ASYNC
         IPADDR=127.0.0.1
         TCPPORT=8100
         SPEED=1200
        ENDPORT

        APPLICATION 1,K1ABC-1,BBS
        """;

    [Fact]
    public async Task A_preset_with_no_callsign_says_so_and_changes_nothing()
    {
        var main = Build();
        var setup = new SetupMenuViewModel(main)
        {
            SelectedPreset = StartPreset.All.First(preset => preset.NeedsCallsign),
        };

        await setup.ApplyPresetCommand.ExecuteAsync(null);

        Assert.Contains("callsign", setup.PresetMessage);
        Assert.DoesNotContain(setup.Ports, port => port.TcpPort == 8001);
    }

    [Fact]
    public async Task A_cancelled_preset_leaves_the_window_as_it_was()
    {
        var main = Build(config => config.NodeCall = "W1ABC");
        var setup = new SetupMenuViewModel(main)
        {
            SelectedPreset = StartPreset.All.First(preset => preset.Name.Contains("BBS")),
            ConfirmAsync = _ => Task.FromResult(false),
        };

        await setup.ApplyPresetCommand.ExecuteAsync(null);

        Assert.Contains("cancelled", setup.PresetMessage);
        Assert.Empty(setup.Ports);
    }

    [Fact]
    public async Task A_confirmed_preset_puts_its_ports_on_screen()
    {
        var main = Build(config => config.NodeCall = "W1ABC");
        var setup = new SetupMenuViewModel(main)
        {
            SelectedPreset = StartPreset.All.First(preset => preset.Name == "Single VHF port and a BBS"),
            ConfirmAsync = _ => Task.FromResult(true),
        };

        await setup.ApplyPresetCommand.ExecuteAsync(null);

        var port = Assert.Single(setup.Ports);
        Assert.Equal(8001, port.TcpPort);

        // Nothing is written until Apply.
        Assert.False(File.Exists(main.ConfigPath));
    }

    /// <summary>
    /// "Replace everything" must be readable before it happens: the confirmation
    /// names both sides of the swap, and it is the only confirmation.
    /// </summary>
    [Fact]
    public async Task Replace_mode_names_what_goes_and_what_arrives()
    {
        var main = Build(config =>
        {
            config.NodeCall = "W1ABC";
            config.Ports.Add(new PortConfig { PortNum = 1, Id = "Existing", TcpPort = 8100 });
        });

        ConfirmRequest? asked = null;
        int askedCount = 0;
        var setup = new SetupMenuViewModel(main)
        {
            SelectedPreset = StartPreset.All.First(preset => preset.Name == "Single VHF port and a BBS"),
            ConfirmAsync = request =>
            {
                asked = request;
                askedCount++;
                return Task.FromResult(false);
            },
        };

        await setup.ApplyPresetCommand.ExecuteAsync(null);

        Assert.Equal(1, askedCount);
        Assert.Contains(
            "Replaces the 1 port and no applications on screen with 1 port and 1 application.",
            asked!.Message);
        Assert.Equal("Replace them", asked.ConfirmLabel);
    }

    [Fact]
    public async Task Add_mode_keeps_what_is_there_and_appends_the_preset()
    {
        var main = Build(config =>
        {
            config.NodeCall = "W1ABC";
            config.Ports.Add(new PortConfig { PortNum = 1, Id = "Existing", TcpPort = 8100 });
        });

        ConfirmRequest? asked = null;
        var setup = new SetupMenuViewModel(main)
        {
            SelectedPreset = StartPreset.All.First(preset => preset.Name == "Single VHF port and a BBS"),
            AddToExistingPreset = true,
            ConfirmAsync = request =>
            {
                asked = request;
                return Task.FromResult(true);
            },
        };

        await setup.ApplyPresetCommand.ExecuteAsync(null);

        Assert.Equal(2, setup.Ports.Count);
        Assert.Equal("Existing", setup.Ports[0].Id);
        Assert.Equal(8100, setup.Ports[0].TcpPort);
        Assert.Equal(2, setup.Ports[1].PortNum);
        Assert.Contains("Adds 1 port and 1 application to what you have. Nothing is removed.", asked!.Message);
        Assert.Equal("Add them", asked.ConfirmLabel);

        // Nothing is written until Apply, in either mode.
        Assert.False(File.Exists(main.ConfigPath));
    }

    [Fact]
    public void An_import_preview_names_the_changed_directive()
    {
        var main = Build(config => config.NodeCall = "W1OLD");
        var setup = new SetupMenuViewModel(main);

        var preview = setup.PreviewImport("bpq32.cfg", BpqFile);

        Assert.True(preview.Usable);
        Assert.Contains("NODECALL=K1ABC-7", preview.Message);
        Assert.Contains("port(s)", preview.Message);
    }

    [Fact]
    public void A_file_that_is_not_a_configuration_is_refused()
    {
        var setup = new SetupMenuViewModel(Build());

        var preview = setup.PreviewImport("notes.txt", "just some words\nand more words");

        Assert.False(preview.Usable);
        Assert.Contains("does not look like", preview.Message);
        Assert.Null(preview.Config);
    }

    [Fact]
    public void An_empty_file_is_refused()
    {
        var setup = new SetupMenuViewModel(Build());

        var preview = setup.PreviewImport("empty.cfg", "   \n\n");

        Assert.False(preview.Usable);
        Assert.Null(preview.Config);
    }

    [Fact]
    public async Task A_cancelled_import_writes_nothing()
    {
        var main = Build(config => config.NodeCall = "W1OLD");
        var setup = new SetupMenuViewModel(main) { ConfirmAsync = _ => Task.FromResult(false) };

        string message = await setup.ImportConfigAsync("bpq32.cfg", BpqFile);

        Assert.Contains("cancelled", message);
        Assert.False(File.Exists(main.ConfigPath));
    }

    /// <summary>
    /// An import is the one part of Setup that writes before Apply, so the
    /// confirm text must say that. A sysop who expects to undo it with Cancel
    /// must not lose the file they were editing.
    /// </summary>
    [Fact]
    public async Task The_import_confirm_text_says_the_file_is_written_now()
    {
        ConfirmRequest? asked = null;
        var main = Build(config => config.NodeCall = "W1OLD");
        var setup = new SetupMenuViewModel(main)
        {
            ConfirmAsync = request =>
            {
                asked = request;
                return Task.FromResult(false);
            },
        };

        await setup.ImportConfigAsync("bpq32.cfg", BpqFile);

        Assert.NotNull(asked);
        Assert.Contains("not when you press Apply", asked!.Message);
        Assert.Equal("Write and reload", asked.ConfirmLabel);
        Assert.False(File.Exists(main.ConfigPath));
    }

    /// <summary>
    /// A confirmed import reaches the file through the same save that Apply
    /// uses, so it keeps a backup, and the message says what was written.
    /// </summary>
    [Fact]
    public async Task A_confirmed_import_writes_the_file_and_says_so()
    {
        var main = Build(config => config.NodeCall = "W1OLD");
        var setup = new SetupMenuViewModel(main) { ConfirmAsync = _ => Task.FromResult(true) };

        string message = await setup.ImportConfigAsync("bpq32.cfg", BpqFile);

        Assert.StartsWith("Wrote 1 port(s) and 1 application(s) from bpq32.cfg.", message);
        Assert.Contains("The old file is kept as a backup", message);

        string written = await File.ReadAllTextAsync(main.ConfigPath);
        Assert.Contains("NODECALL=K1ABC-7", written);
        Assert.Contains("TCPPORT=8100", written);

        // The fields show what the file now says.
        Assert.Equal("K1ABC-7", setup.NodeCall);
    }

    [Fact]
    public void An_imported_configuration_lands_in_the_fields()
    {
        var main = Build();
        var setup = new SetupMenuViewModel(main);

        var preview = setup.PreviewImport("bpq32.cfg", BpqFile);

        Assert.NotNull(preview.Config);
        setup.LoadFrom(preview.Config!);

        Assert.Equal("K1ABC-7", setup.NodeCall);
        Assert.Equal("K1ABC", setup.NodeAlias);
        Assert.Single(setup.Ports);
        Assert.Equal(8100, setup.Ports[0].TcpPort);
        Assert.Empty(setup.ValidationNotes.Where(note => note.Error));
    }

    [Fact]
    public void The_banner_shows_the_worst_note_first()
    {
        var main = Build(config =>
        {
            config.NodeCall = "";
            config.Ports.Clear();
        });

        main.RefreshNotes();

        Assert.True(main.HasNote);
        Assert.Contains("callsign", main.NoteText);
        Assert.Equal("no-callsign", main.Notes[0].Id);
    }

    [Fact]
    public void A_healthy_node_shows_no_banner()
    {
        var main = Build(config =>
        {
            config.NodeCall = "W1ABC";
            config.Ports.Add(new PortConfig { PortNum = 1, Id = "VHF" });
        });

        main.RefreshNotes();

        Assert.False(main.HasNote);
        Assert.Empty(main.Notes);
    }

    [Fact]
    public void A_dismissed_note_comes_back_only_for_a_new_condition()
    {
        var main = Build(config =>
        {
            config.NodeCall = "";
            config.Ports.Clear();
        });
        main.RefreshNotes();
        Assert.Equal("no-callsign", main.CurrentNote?.Id);

        main.DismissNoteCommand.Execute(null);
        Assert.True(main.HasNote);
        Assert.Equal("no-ports", main.CurrentNote?.Id);

        main.DismissNoteCommand.Execute(null);
        Assert.False(main.HasNote);

        // A new run of the same node still has both notes dismissed.
        var again = Build(config =>
        {
            config.NodeCall = "";
            config.Ports.Clear();
        });
        again.RefreshNotes();
        Assert.False(again.HasNote);
    }
}
