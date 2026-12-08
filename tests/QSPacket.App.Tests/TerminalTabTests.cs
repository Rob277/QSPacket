using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

public class TerminalTabTests
{
    [Fact]
    public void The_console_is_the_first_tab_and_starts_selected()
    {
        var vm = new MainWindowViewModel();

        var console = Assert.Single(vm.Terminals);
        Assert.Equal(1, console.Slot);
        Assert.True(console.IsConsole);
        Assert.True(console.IsSelected);
        Assert.Same(console, vm.SelectedTerminal);
        Assert.Equal("1 Console", console.TabLabel);
    }

    [Fact]
    public async Task Connecting_with_no_running_node_reports_it_and_adds_no_tab()
    {
        var vm = new MainWindowViewModel { ConnectCall = "W1ABC-7" };

        await vm.ConnectCommand.ExecuteAsync(null);

        Assert.Single(vm.Terminals);
        Assert.Contains("No ports are running", vm.OutputText);
    }

    [Fact]
    public void The_connect_bar_says_so_when_no_ports_are_configured()
    {
        var vm = new MainWindowViewModel();

        vm.OpenConnectCommand.Execute(null);

        Assert.False(vm.IsConnectBarOpen);
        Assert.Contains("No ports are configured", vm.OutputText);
    }

    [Fact]
    public void Appending_keeps_line_endings_normalised_and_clear_empties_it()
    {
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false);

        tab.Append("hello\r\nworld\rthere");
        Assert.Equal("hello\nworld\nthere", tab.Output);

        tab.Clear();
        Assert.Equal("", tab.Output);
    }
}
