using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// What Setup edits, and what Cancel does with it. The window writes to a copy
/// of the configuration and never to the live one, so a typed value that is not
/// applied cannot reach the running node, and a save that fails changes nothing.
/// </summary>
public sealed class SetupWorkingCopyTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-working-copy-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private (SetupMenuViewModel Setup, MainWindowViewModel Main) Build(string nodeCall = "W1ABC-7")
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        main.Config.NodeCall = nodeCall;
        main.Config.NodeAlias = "ALPHA";
        main.Config.Locator = "FN20aa";

        return (new SetupMenuViewModel(main), main);
    }

    [Fact]
    public void A_typed_value_does_not_reach_the_live_config()
    {
        var (setup, main) = Build();

        setup.NodeCall = "W9XYZ-7";

        Assert.Equal("W1ABC-7", main.Config.NodeCall);
    }

    [Fact]
    public void Cancel_leaves_the_live_config_alone()
    {
        var (setup, main) = Build();

        setup.NodeCall = "W9XYZ-7";
        setup.NodeAlias = "BRAVO";
        setup.AddPortCommand.Execute(null);

        setup.CancelCommand.Execute(null);

        Assert.Equal("W1ABC-7", main.Config.NodeCall);
        Assert.Equal("ALPHA", main.Config.NodeAlias);
        Assert.Empty(main.Config.Ports);
        Assert.False(File.Exists(main.ConfigPath));
    }

    [Fact]
    public async Task A_save_that_cannot_be_written_changes_nothing()
    {
        var (setup, main) = Build();

        // A directory where the file should go: the write fails with a real
        // file-system error, which is what a full or read-only disk gives.
        Directory.CreateDirectory(main.ConfigPath);
        setup.NodeCall = "W9XYZ-7";

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.Contains("Nothing was saved", setup.SaveMessage);
        Assert.Equal("W1ABC-7", main.Config.NodeCall);
        Assert.False(File.Exists(Path.Combine(main.ConfigPath, "qspacket.cfg")));
    }

    [Fact]
    public async Task An_applied_change_reaches_the_file_and_then_the_live_config()
    {
        var (setup, main) = Build();

        setup.NodeCall = "W9XYZ-7";

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("", setup.SaveMessage);
        Assert.True(File.Exists(main.ConfigPath));
        Assert.Contains("NODECALL=W9XYZ-7", File.ReadAllText(main.ConfigPath));
        Assert.Equal("W9XYZ-7", main.Config.NodeCall);
    }

    [Fact]
    public async Task A_licence_mode_chosen_in_setup_is_saved_through_the_copy()
    {
        var (setup, main) = Build();

        setup.Licenses.Mode = CallsignDbMode.FullLocalDatabase;

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.Contains(
            "CALLSIGNDBMODE=FullLocalDatabase",
            File.ReadAllText(main.ConfigPath));
        Assert.Equal(CallsignDbMode.FullLocalDatabase, main.Config.CallsignDbMode);
    }
}
