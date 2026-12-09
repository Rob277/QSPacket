using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The console's tools: the pause count, the find count, the history search and
/// the sentence that says where typing goes.
/// <para>
/// The tools moved into <see cref="ConsoleViewModel"/> in chunk 30, so a test
/// that is about the tools asks the subject directly. The assertions are the
/// ones the window view model answered before the split.
/// </para>
/// </summary>
public class ConsoleToolsViewModelTests
{
    private static MainWindowViewModel Console()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-consoletools-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        main.Config.NodeCall = "GB7TST-7";
        return main;
    }

    [Fact]
    public void TheTypingTargetFollowsTheOpenTab()
    {
        var vm = Console();

        Assert.Equal("Typing to the local console", vm.TypingTarget);

        var session = new TerminalTabViewModel(2, "BBS", isConsole: false)
        {
            RemoteCall = "GB7TST-1",
            PortNum = 1,
            IsConnected = true,
        };

        vm.Terminals.Add(session);
        vm.SelectedTerminal = session;

        Assert.Equal("Typing to GB7TST-1 (BBS) on port 1", vm.TypingTarget);

        vm.SelectedTerminal = vm.Terminals.First(t => t.IsConsole);

        Assert.Equal("Typing to the local console", vm.TypingTarget);
    }

    [Fact]
    public void PausingKeepsEveryLineAndCountsTheNewOnes()
    {
        var vm = Console();
        var console = vm.Console;
        int before = vm.Lines.Count;

        console.TogglePauseCommand.Execute(null);
        Assert.True(console.IsConsolePaused);
        Assert.Equal("Follow", console.PauseButtonText);

        vm.AppendLine(ConsoleLineKind.Info, "Port 1 up");
        vm.AppendLine(ConsoleLineKind.Info, "Port 2 up");

        // Nothing is lost: the lines are all there, only the scroll has stopped.
        Assert.Equal(before + 2, vm.Lines.Count);
        Assert.Equal(2, console.PausedLineCount);
        Assert.True(console.HasPausedLines);
        Assert.Equal("Paused — 2 new lines held", console.PauseBanner);

        console.ResumeConsoleCommand.Execute(null);

        Assert.False(console.IsConsolePaused);
        Assert.Equal(0, console.PausedLineCount);
        Assert.Equal("Pause", console.PauseButtonText);
    }

    [Fact]
    public void FindCountsTheLinesAndMovesThroughThem()
    {
        var vm = Console();
        var console = vm.Console;

        console.IsFindOpen = true;
        console.FindText = "Port 1";

        Assert.Equal(0, console.FindCount);
        Assert.Equal("No matches", console.FindStatus);

        vm.AppendLine(ConsoleLineKind.Info, "Port 1 is up");
        vm.AppendLine(ConsoleLineKind.Info, "Port 2 is down");
        vm.AppendLine(ConsoleLineKind.Info, "Port 1 heard W1ABC");

        Assert.Equal(2, console.FindCount);
        Assert.Equal("1 of 2", console.FindStatus);

        console.FindNextCommand.Execute(null);
        Assert.Equal("2 of 2", console.FindStatus);

        // The next one wraps, so the bar never gets stuck on the last match.
        console.FindNextCommand.Execute(null);
        Assert.Equal("1 of 2", console.FindStatus);

        console.FindPreviousCommand.Execute(null);
        Assert.Equal("2 of 2", console.FindStatus);
    }

    [Fact]
    public void ANewLineUpdatesTheFindCountWithoutMovingTheMatch()
    {
        var vm = Console();
        var console = vm.Console;

        console.IsFindOpen = true;
        vm.AppendLine(ConsoleLineKind.Info, "Port 1 is up");
        console.FindText = "Port 1";

        Assert.Equal(1, console.FindCount);
        Assert.Equal(0, console.FindIndex);

        vm.AppendLine(ConsoleLineKind.Info, "Port 1 heard W1ABC");

        Assert.Equal(2, console.FindCount);
        Assert.Equal(0, console.FindIndex);
        Assert.Equal("1 of 2", console.FindStatus);
    }

    [Fact]
    public async Task TheHistorySearchFindsACommandAndPutsItInTheBox()
    {
        var vm = Console();
        var console = vm.Console;

        // The history is what a sysop typed, so type it.
        foreach (string command in new[] { "HELP", "PORTS", "STATUS" })
        {
            vm.CommandInput = command;
            await vm.SendCommandCoreAsync();
        }

        console.ToggleHistorySearchCommand.Execute(null);
        Assert.True(console.IsHistoryOpen);

        console.HistoryQuery = "port";

        Assert.Single(console.HistoryResults);
        Assert.Equal("PORTS", console.HistoryResults[0]);
        Assert.Equal("PORTS", console.SelectedHistoryEntry);

        vm.CommandInput = "";
        console.ApplyHistoryEntryCommand.Execute(null);

        Assert.Equal("PORTS", vm.CommandInput);
        Assert.False(console.IsHistoryOpen);
    }

    [Fact]
    public async Task AnEmptyHistoryQueryShowsTheRecentCommands()
    {
        var vm = Console();
        var console = vm.Console;

        foreach (string command in new[] { "HELP", "STATUS" })
        {
            vm.CommandInput = command;
            await vm.SendCommandCoreAsync();
        }

        console.ToggleHistorySearchCommand.Execute(null);

        Assert.Equal("STATUS", console.HistoryResults[0]);
        Assert.Equal("HELP", console.HistoryResults[1]);
    }

    [Fact]
    public void TheHistorySelectionMovesAndStopsAtTheEnds()
    {
        var vm = Console();
        var console = vm.Console;

        console.HistoryResults.Add("HELP");
        console.HistoryResults.Add("STATUS");
        console.SelectedHistoryEntry = "HELP";

        console.MoveHistorySelectionCommand.Execute(-1);
        Assert.Equal("HELP", console.SelectedHistoryEntry);

        console.MoveHistorySelectionCommand.Execute(1);
        Assert.Equal("STATUS", console.SelectedHistoryEntry);
    }
}
