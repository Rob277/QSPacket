using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Unread lines: a conversation nobody is reading counts what arrives, the
/// Console item shows the total, and opening the tab clears its own mark.
/// </summary>
public class ConsoleUnreadTests
{
    [Fact]
    public void A_console_line_while_the_console_is_off_screen_shows_the_badge()
    {
        var vm = new MainWindowViewModel();
        vm.NoteWindowShown();

        vm.AppendLine(ConsoleLineKind.Info, "one line");

        Assert.True(vm.HasUnread);
        Assert.Equal("1", vm.UnreadBadgeText);
        Assert.Equal("Console, 1 new line", vm.ConsoleNavName);

        vm.ShowConsoleCommand.Execute(null);

        Assert.False(vm.HasUnread);
        Assert.Equal("Console", vm.ConsoleNavName);
    }

    [Fact]
    public void Lines_before_the_window_opens_are_not_counted()
    {
        var vm = new MainWindowViewModel();

        vm.AppendLine(ConsoleLineKind.Info, "start-up line");

        Assert.False(vm.HasUnread);
    }

    [Fact]
    public void A_line_on_the_console_that_is_on_screen_is_not_counted()
    {
        var vm = new MainWindowViewModel();
        vm.NoteWindowShown();
        vm.ShowConsoleCommand.Execute(null);

        vm.AppendLine(ConsoleLineKind.Info, "seen at once");

        Assert.False(vm.HasUnread);
    }

    [Fact]
    public void A_session_tab_counts_its_own_lines_and_keeps_them_in_its_name()
    {
        var vm = new MainWindowViewModel();
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false);
        vm.Terminals.Add(tab);

        tab.Append("hello\n");
        tab.Append("again\n");

        Assert.Equal(2, tab.UnreadCount);
        Assert.True(vm.HasUnread);
        Assert.Equal("2", vm.UnreadBadgeText);
        Assert.Contains("2 new lines", tab.TabAccessibleName);

        // Looking at the console clears the console's own count, not another
        // tab's: its lines are still unread.
        vm.ShowConsoleCommand.Execute(null);
        Assert.True(vm.HasUnread);

        vm.SelectedTerminal = tab;

        Assert.False(tab.HasUnread);
        Assert.False(vm.HasUnread);
    }

    [Fact]
    public void A_watched_tab_does_not_count_what_it_shows()
    {
        var vm = new MainWindowViewModel();
        var tab = new TerminalTabViewModel(2, "W1ABC-7", isConsole: false);
        vm.Terminals.Add(tab);
        vm.ShowConsoleCommand.Execute(null);
        vm.SelectedTerminal = tab;

        tab.Append("hello\n");

        Assert.False(tab.HasUnread);
    }
}
