using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Removing a hand-added application discards its settings, so it must never
/// happen on one click.
/// </summary>
public class RemoveApplicationTests
{
    private static ApplicationsViewModel Open()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "qspacket-remove-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var main = new MainWindowViewModel { ConfigPath = path };
        main.Config.NodeCall = "GB7TST";

        var window = new ApplicationsViewModel(main);
        window.AddCommand.Execute(null);

        return window;
    }

    [Fact]
    public async Task Agreeing_removes_the_tab()
    {
        var window = Open();
        var tab = window.SelectedTab!;
        window.ConfirmAsync = _ => Task.FromResult(true);

        await window.RemoveCommand.ExecuteAsync(null);

        Assert.DoesNotContain(tab, window.Tabs);
        Assert.Equal($"{tab.Alias} removed. Press Apply to save the change.", window.RemoveStatus);
    }

    [Fact]
    public async Task Refusing_keeps_the_tab()
    {
        var window = Open();
        var tab = window.SelectedTab!;
        int asked = 0;
        window.ConfirmAsync = _ =>
        {
            asked++;
            return Task.FromResult(false);
        };

        await window.RemoveCommand.ExecuteAsync(null);

        Assert.Equal(1, asked);
        Assert.Contains(tab, window.Tabs);
        Assert.Equal("Nothing removed.", window.RemoveStatus);
    }

    [Fact]
    public async Task No_confirm_seam_keeps_the_tab_and_says_so()
    {
        var window = Open();
        var tab = window.SelectedTab!;

        await window.RemoveCommand.ExecuteAsync(null);

        Assert.Contains(tab, window.Tabs);
        Assert.True(window.HasRemoveStatus);
    }
}
