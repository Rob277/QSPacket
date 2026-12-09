using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

public class ConsoleNavigationTests
{
    [Theory]
    [InlineData("Please show me the routes tab!", 1, "Routes")]
    [InlineData("view nodes", 0, "Nodes")]
    [InlineData("switch to heard", 3, "Heard")]
    [InlineData("go to mheard table", 3, "Heard")]
    [InlineData("open links", 2, "Links")]
    [InlineData("show users", 4, "Users")]
    [InlineData("show warnings", 5, "Warnings")]
    public async Task Complete_allowlisted_phrases_select_real_tab(string input, int index, string title)
    {
        await using var vm = new MainWindowViewModel();
        vm.CommandInput = input;
        await vm.SendCommandCoreAsync();
        Assert.Equal(index, vm.State.SelectedTableIndex);
        Assert.Contains(vm.Lines, line => line.Text == $"Opened the {title} tab.");
        Assert.Empty(vm.State.Ports);
    }

    [Theory]
    [InlineData("PORTS")]
    [InlineData("P open routes")]
    [InlineData("NODES open ports")]
    public async Task Direct_commands_keep_precedence(string input)
    {
        await using var vm = new MainWindowViewModel { CommandInput = input };
        vm.State.SelectedTableIndex = 4;
        await vm.SendCommandCoreAsync();
        Assert.Equal(4, vm.State.SelectedTableIndex);
        Assert.DoesNotContain(vm.Lines, line => line.Text.StartsWith("Opened the "));
    }

    [Theory]
    [InlineData("open ports and transmit")]
    [InlineData("please open ports then disable port 1")]
    [InlineData("open apps")]
    [InlineData("ask open ports")]
    public async Task Other_requests_do_not_navigate(string input)
    {
        await using var vm = new MainWindowViewModel { CommandInput = input };
        vm.State.SelectedTableIndex = 4;
        await vm.SendCommandCoreAsync();
        Assert.Equal(4, vm.State.SelectedTableIndex);
        Assert.DoesNotContain(vm.Lines, line => line.Text.StartsWith("Opened the "));
    }
}
