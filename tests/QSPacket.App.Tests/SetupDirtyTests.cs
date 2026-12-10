using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Setup knows whether it has edits that are not saved, so a close can ask
/// before it loses them.
/// </summary>
public sealed class SetupDirtyTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-dirty-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private SetupMenuViewModel Open()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        main.Config.NodeCall = "W1ABC-7";
        main.Config.NodeAlias = "ALPHA";

        return new SetupMenuViewModel(main);
    }

    [Fact]
    public void A_new_window_is_clean()
    {
        Assert.False(Open().IsDirty);
    }

    [Fact]
    public void One_typed_character_makes_it_dirty()
    {
        var setup = Open();

        setup.NodeAlias = "ALPHB";

        Assert.True(setup.IsDirty);
    }

    [Fact]
    public async Task A_saved_change_clears_dirty()
    {
        var setup = Open();
        setup.NodeAlias = "BRAVO";

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.False(setup.IsDirty);
    }

    [Fact]
    public async Task A_dirty_cancel_asks_and_a_refusal_keeps_the_window()
    {
        var setup = Open();
        setup.NodeAlias = "BRAVO";
        int asked = 0;
        setup.ConfirmAsync = _ =>
        {
            asked++;
            return Task.FromResult(false);
        };

        bool discard = await setup.ConfirmDiscardAsync();

        Assert.Equal(1, asked);
        Assert.False(discard);
        Assert.True(setup.IsDirty);
    }

    [Fact]
    public async Task A_clean_close_does_not_ask()
    {
        var setup = Open();
        int asked = 0;
        setup.ConfirmAsync = _ =>
        {
            asked++;
            return Task.FromResult(true);
        };

        Assert.True(await setup.ConfirmDiscardAsync());
        Assert.Equal(0, asked);
    }

    [Fact]
    public async Task A_dirty_window_with_no_confirm_seam_does_not_discard()
    {
        var setup = Open();
        setup.NodeAlias = "BRAVO";

        Assert.False(await setup.ConfirmDiscardAsync());
    }
}
