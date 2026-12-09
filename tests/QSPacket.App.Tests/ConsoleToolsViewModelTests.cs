using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The console's tools from the window's side: the pause count, the find count,
/// the history search and the sentence that says where typing goes.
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
        int before = vm.Lines.Count;

        vm.TogglePauseCommand.Execute(null);
        Assert.True(vm.IsConsolePaused);
        Assert.Equal("Follow", vm.PauseButtonText);

        vm.AppendLine(ConsoleLineKind.Info, "Port 1 up");
        vm.AppendLine(ConsoleLineKind.Info, "Port 2 up");

        // Nothing is lost: the lines are all there, only the scroll has stopped.
        Assert.Equal(before + 2, vm.Lines.Count);
        Assert.Equal(2, vm.PausedLineCount);
        Assert.True(vm.HasPausedLines);
        Assert.Equal("Paused — 2 new lines held", vm.PauseBanner);

        vm.ResumeConsoleCommand.Execute(null);

        Assert.False(vm.IsConsolePaused);
        Assert.Equal(0, vm.PausedLineCount);
        Assert.Equal("Pause", vm.PauseButtonText);
    }

    [Fact]
    public void FindCountsTheLinesAndMovesThroughThem()
    {
        var vm = Console();

        vm.IsFindOpen = true;
        vm.FindText = "Port 1";

        Assert.Equal(0, vm.FindCount);
        Assert.Equal("No matches", vm.FindStatus);

        vm.AppendLine(ConsoleLineKind.Info, "Port 1 is up");
        vm.AppendLine(ConsoleLineKind.Info, "Port 2 is down");
        vm.AppendLine(ConsoleLineKind.Info, "Port 1 heard W1ABC");

        Assert.Equal(2, vm.FindCount);
        Assert.Equal("1 of 2", vm.FindStatus);

        vm.FindNextCommand.Execute(null);
        Assert.Equal("2 of 2", vm.FindStatus);

        // The next one wraps, so the bar never gets stuck on the last match.
        vm.FindNextCommand.Execute(null);
        Assert.Equal("1 of 2", vm.FindStatus);

        vm.FindPreviousCommand.Execute(null);
        Assert.Equal("2 of 2", vm.FindStatus);
    }

    [Fact]
    public void ANewLineUpdatesTheFindCountWithoutMovingTheMatch()
    {
        var vm = Console();

        vm.IsFindOpen = true;
        vm.AppendLine(ConsoleLineKind.Info, "Port 1 is up");
        vm.FindText = "Port 1";

        Assert.Equal(1, vm.FindCount);
        Assert.Equal(0, vm.FindIndex);

        vm.AppendLine(ConsoleLineKind.Info, "Port 1 heard W1ABC");

        Assert.Equal(2, vm.FindCount);
        Assert.Equal(0, vm.FindIndex);
        Assert.Equal("1 of 2", vm.FindStatus);
    }

    [Fact]
    public async Task TheHistorySearchFindsACommandAndPutsItInTheBox()
    {
        var vm = Console();

        // The history is what a sysop typed, so type it.
        foreach (string command in new[] { "HELP", "PORTS", "STATUS" })
        {
            vm.CommandInput = command;
            await vm.SendCommandCoreAsync();
        }

        vm.ToggleHistorySearchCommand.Execute(null);
        Assert.True(vm.IsHistoryOpen);

        vm.HistoryQuery = "port";

        Assert.Single(vm.HistoryResults);
        Assert.Equal("PORTS", vm.HistoryResults[0]);
        Assert.Equal("PORTS", vm.SelectedHistoryEntry);

        vm.CommandInput = "";
        vm.ApplyHistoryEntryCommand.Execute(null);

        Assert.Equal("PORTS", vm.CommandInput);
        Assert.False(vm.IsHistoryOpen);
    }

    [Fact]
    public async Task AnEmptyHistoryQueryShowsTheRecentCommands()
    {
        var vm = Console();

        foreach (string command in new[] { "HELP", "STATUS" })
        {
            vm.CommandInput = command;
            await vm.SendCommandCoreAsync();
        }

        vm.ToggleHistorySearchCommand.Execute(null);

        Assert.Equal("STATUS", vm.HistoryResults[0]);
        Assert.Equal("HELP", vm.HistoryResults[1]);
    }

    [Fact]
    public void TheHistorySelectionMovesAndStopsAtTheEnds()
    {
        var vm = Console();

        vm.HistoryResults.Add("HELP");
        vm.HistoryResults.Add("STATUS");
        vm.SelectedHistoryEntry = "HELP";

        vm.MoveHistorySelectionCommand.Execute(-1);
        Assert.Equal("HELP", vm.SelectedHistoryEntry);

        vm.MoveHistorySelectionCommand.Execute(1);
        Assert.Equal("STATUS", vm.SelectedHistoryEntry);
    }
}
