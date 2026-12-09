using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The tab strip tells a sysop what a session is doing. Colour is one signal
/// and words are the other; both are tested here, because a tab that only works
/// for people who see the difference between two shades is not finished.
/// </summary>
public class TerminalStateTests
{
    [Theory]
    [InlineData(TerminalState.Connected, "UpBrush")]
    [InlineData(TerminalState.Connecting, "WarnBrush")]
    [InlineData(TerminalState.Failed, "DownBrush")]
    [InlineData(TerminalState.Ended, "MutedBrush")]
    [InlineData(TerminalState.Console, "MutedBrush")]
    public void Each_state_has_a_palette_key(TerminalState state, string key)
    {
        Assert.Equal(key, TerminalStateWords.BrushKey(state));
    }

    [Theory]
    [InlineData(TerminalState.Connected, "connected")]
    [InlineData(TerminalState.Connecting, "connecting")]
    [InlineData(TerminalState.Failed, "failed")]
    [InlineData(TerminalState.Ended, "ended")]
    [InlineData(TerminalState.Console, "local console")]
    public void Each_state_has_a_word(TerminalState state, string word)
    {
        Assert.Equal(word, TerminalStateWords.Words(state));
    }

    [Theory]
    [InlineData("disconnected", false)]
    [InlineData("closed by the operator", false)]
    [InlineData("connection reset by the far end", true)]
    [InlineData("TIMED OUT", true)]
    [InlineData("link failed", true)]
    public void A_close_reason_reads_as_fault_or_not(string reason, bool fault)
    {
        Assert.Equal(fault, TerminalStateWords.ReadsAsFault(reason));
    }

    [Fact]
    public void A_station_tab_starts_connecting_and_names_itself_with_the_state()
    {
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false);

        Assert.Equal(TerminalState.Connecting, tab.State);
        Assert.Equal("2 W1ABC-7, connecting", tab.TabAccessibleName);
    }

    [Fact]
    public void The_header_names_the_station_the_application_the_port_and_the_state()
    {
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false)
        {
            RemoteCall = "W1ABC-7",
            Application = "BBS",
            PortLabel = "1 INTERNAL",
            State = TerminalState.Connected,
        };

        Assert.Equal("W1ABC-7 - BBS - port 1 INTERNAL - connected", tab.SessionHeader);
    }

    [Fact]
    public void A_session_with_no_named_application_says_so()
    {
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false)
        {
            RemoteCall = "W1ABC-7",
            PortLabel = "2 VHF",
        };

        Assert.Equal("W1ABC-7 - no application named - port 2 VHF - connecting", tab.SessionHeader);
    }

    [Fact]
    public void The_console_has_no_close_button_and_says_where_typing_goes()
    {
        var vm = new MainWindowViewModel();
        var console = Assert.Single(vm.Terminals);

        Assert.Equal("Local console", console.SessionHeader);
        Assert.Equal(TerminalState.Console, console.State);

        vm.CloseTabCommand.Execute(console);

        Assert.Single(vm.Terminals);
    }

    [Fact]
    public async Task A_live_session_asks_before_it_ends_and_cancel_keeps_it()
    {
        var vm = new MainWindowViewModel();
        var tab = Live(vm);
        string? asked = null;
        int calls = 0;

        vm.ConfirmCloseAsync = (call, _) =>
        {
            asked = call;
            calls++;
            return Task.FromResult(false);
        };

        await vm.CloseTabCommand.ExecuteAsync(tab);

        Assert.Equal(1, calls);
        Assert.Equal("W1ABC-7", asked);
        Assert.Equal(TerminalState.Connected, tab.State);
        Assert.Contains(tab, vm.Terminals);
    }

    [Fact]
    public async Task A_live_session_closes_once_the_sysop_agrees()
    {
        var vm = new MainWindowViewModel();
        var tab = Live(vm);
        vm.ConfirmCloseAsync = (_, _) => Task.FromResult(true);

        await vm.CloseTabCommand.ExecuteAsync(tab);

        Assert.DoesNotContain(tab, vm.Terminals);
        Assert.Equal(TerminalState.Ended, tab.State);
        Assert.Same(vm.Terminals[0], vm.SelectedTerminal);
    }

    [Fact]
    public async Task A_session_with_no_confirm_available_is_not_ended()
    {
        var vm = new MainWindowViewModel();
        var tab = Live(vm);

        await vm.CloseTabCommand.ExecuteAsync(tab);

        Assert.Contains(tab, vm.Terminals);
        Assert.Equal(TerminalState.Connected, tab.State);
    }

    [Fact]
    public async Task An_ended_tab_closes_at_once_without_a_question()
    {
        var vm = new MainWindowViewModel();
        var tab = Live(vm);
        tab.State = TerminalState.Ended;
        tab.IsConnected = false;
        int calls = 0;
        vm.ConfirmCloseAsync = (_, _) =>
        {
            calls++;
            return Task.FromResult(true);
        };

        await vm.CloseTabCommand.ExecuteAsync(tab);

        Assert.Equal(0, calls);
        Assert.DoesNotContain(tab, vm.Terminals);
    }

    /// <summary>Adds a live session tab without a node, as the strip would.</summary>
    private static TerminalTabViewModel Live(MainWindowViewModel vm)
    {
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false)
        {
            RemoteCall = "W1ABC-7",
            PortNum = 1,
            PortLabel = "1 INTERNAL",
            IsConnected = true,
            State = TerminalState.Connected,
        };

        vm.Terminals.Add(tab);
        vm.SelectedTerminal = tab;

        return tab;
    }
}
