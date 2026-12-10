using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A port's settings must survive a save from Setup. The editor shows only some
/// of them, and the file may hold directives it does not model at all, so saving
/// an unrelated field must not strip MAXFRAME, TXTAIL, FULLDUP, or a line the
/// sysop typed by hand.
/// </summary>
public sealed class SetupPortPreservationTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-port-preserve-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private (SetupMenuViewModel Setup, MainWindowViewModel Main) Build()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        main.Config.NodeCall = "W1ABC-7";
        main.Config.NodeAlias = "ALPHA";
        main.Config.Locator = "FN20aa";

        main.Config.Ports.Add(new PortConfig
        {
            PortNum = 1,
            Id = "VHF",
            Type = "ASYNC",
            Protocol = "KISS",
            ComPort = "COM4",
            BaudRate = 9600,
            Quality = 200,
            TxDelay = 300,
            SlotTime = 100,
            Persist = 63,

            // Settings the editor can show, and one it cannot.
            MaxFrame = 8,
            TxTail = 30,
            FullDuplex = true,
            PreservedLines = [new RawLine { Text = "DWAIT=10", LineNumber = 1, Directive = "DWAIT" }],
        });

        return (new SetupMenuViewModel(main), main);
    }

    [Fact]
    public async Task Port_settings_the_editor_shows_are_saved()
    {
        var (setup, main) = Build();

        await setup.ApplyCommand.ExecuteAsync(null);

        string saved = File.ReadAllText(main.ConfigPath);

        Assert.Contains("MAXFRAME=8", saved);
        Assert.Contains("TXTAIL=30", saved);
        Assert.Contains("FULLDUP=1", saved);
    }

    [Fact]
    public async Task Port_lines_the_editor_does_not_model_are_kept()
    {
        var (setup, main) = Build();

        // An unrelated edit: the port itself is not touched on screen.
        setup.NodeAlias = "BRAVO";

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.Contains("DWAIT=10", File.ReadAllText(main.ConfigPath));
    }

    [Fact]
    public async Task Ok_does_not_close_when_the_save_failed()
    {
        var (setup, main) = Build();

        // A directory where the file should go: the write fails, and the window
        // must stay open with the sysop's edits rather than close as if saved.
        Directory.CreateDirectory(main.ConfigPath);
        setup.NodeAlias = "BRAVO";
        bool? closedWith = null;
        setup.CloseRequested += (_, saved) => closedWith = saved;

        await setup.OkCommand.ExecuteAsync(null);

        Assert.Null(closedWith);
        Assert.Contains("Nothing was saved", setup.SaveMessage);
    }

    [Fact]
    public async Task Ok_closes_after_a_save_that_happened()
    {
        var (setup, main) = Build();
        setup.NodeAlias = "BRAVO";

        bool? closedWith = null;
        setup.CloseRequested += (_, saved) => closedWith = saved;

        await setup.OkCommand.ExecuteAsync(null);

        Assert.True(closedWith);
        Assert.True(File.Exists(main.ConfigPath));
    }
}
