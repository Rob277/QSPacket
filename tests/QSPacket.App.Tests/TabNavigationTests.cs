using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Moving between the console and the station tabs from the keyboard, so a
/// sysop with a session open does not have to reach for the mouse.
/// </summary>
public class TabNavigationTests
{
    private static MainWindowViewModel Open()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "qspacket-tabs-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var main = new MainWindowViewModel { ConfigPath = path };

        // Two station tabs after the console, as a real session would add them.
        main.Terminals.Add(new TerminalTabViewModel(2, "W1ABC", isConsole: false));
        main.Terminals.Add(new TerminalTabViewModel(3, "GB7XYZ", isConsole: false));

        return main;
    }

    [Fact]
    public void CtrlTabMovesForwardAndWrapsAtTheEnd()
    {
        var main = Open();

        Assert.True(main.SelectedTerminal!.IsConsole);

        main.NextTabCommand.Execute(null);
        Assert.Equal("W1ABC", main.SelectedTerminal!.Title);

        main.NextTabCommand.Execute(null);
        Assert.Equal("GB7XYZ", main.SelectedTerminal!.Title);

        // Past the last tab comes the console again, not a dead end.
        main.NextTabCommand.Execute(null);
        Assert.True(main.SelectedTerminal!.IsConsole);
    }

    [Fact]
    public void CtrlShiftTabMovesBackAndWrapsAtTheStart()
    {
        var main = Open();

        // From the console, backwards lands on the last tab.
        main.PreviousTabCommand.Execute(null);
        Assert.Equal("GB7XYZ", main.SelectedTerminal!.Title);

        main.PreviousTabCommand.Execute(null);
        Assert.Equal("W1ABC", main.SelectedTerminal!.Title);
    }

    [Fact]
    public void AltNumberOpensThatSlotAndIgnoresAnEmptyOne()
    {
        var main = Open();

        main.SelectSlotCommand.Execute("1");
        Assert.True(main.SelectedTerminal!.IsConsole);

        main.SelectSlotCommand.Execute("3");
        Assert.Equal("GB7XYZ", main.SelectedTerminal!.Title);

        // Slot 9 has no tab, so the open tab stays open.
        main.SelectSlotCommand.Execute("9");
        Assert.Equal("GB7XYZ", main.SelectedTerminal!.Title);

        // Junk from a binding is ignored rather than throwing.
        main.SelectSlotCommand.Execute("not a number");
        Assert.Equal("GB7XYZ", main.SelectedTerminal!.Title);
    }
}
