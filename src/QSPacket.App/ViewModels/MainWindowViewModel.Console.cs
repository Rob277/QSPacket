namespace QSPacket.App.ViewModels;

/// <summary>
/// The two things a right-click on a console line can open. They stay on the
/// window because they act on the table area, which the console subject knows
/// nothing about; everything the console owns lives in
/// <see cref="ConsoleViewModel"/>.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>
    /// Opens the station panel for a call a sysop right-clicked in the console.
    /// The licence line comes from the local cache only: a click on a console
    /// line must not start a network lookup.
    /// </summary>
    public void ShowStationFromConsole(string call)
    {
        if (string.IsNullOrWhiteSpace(call) || State is null) return;

        State.OpenStationFor(call);

        // The panel lives in the table area, so the view has to show a table for
        // it to be seen at all.
        State.SelectedTableIndex = 0;

        AppendLine(ConsoleLineKind.Info, $"Station {call} opened in the Nodes view.");
    }

    /// <summary>Opens or closes a port's details sheet from a console line.</summary>
    public void ShowPortFromConsole(int portNum)
    {
        if (State is null || portNum <= 0) return;

        State.TogglePortDetailsCommand.Execute(portNum);
    }
}
