using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.ConsoleTools;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The console's own tools: finding text, searching the command history,
/// pausing the scroll, the typing-target sentence, and the actions a right-click
/// on a line can offer.
/// <para>
/// Kept in a second file because the console grew these while the window view
/// model was already long. The rules live in QSPacket.Core so they can be tested
/// without a window.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    // ------------------------------------------------------------ where typing goes

    /// <summary>
    /// The sentence above the command line. The same box sends a node command in
    /// the console and a message in a session tab, so it has to say which.
    /// </summary>
    public string TypingTarget => ConsoleTargets.Describe(
        SelectedTerminal is null or { IsConsole: true },
        SelectedTerminal?.RemoteCall ?? "",
        SelectedTerminal?.Title ?? "",
        SelectedTerminal?.PortNum ?? 0);

    // ------------------------------------------------------------- pause the scroll

    [ObservableProperty] private bool _isConsolePaused;
    [ObservableProperty] private int _pausedLineCount;

    /// <summary>What the paused bar says, with the count of held lines.</summary>
    public string PauseBanner => ConsolePauseText.Banner(PausedLineCount);

    /// <summary>True while the console is holding lines back from the scroll.</summary>
    public bool HasPausedLines => PausedLineCount > 0;

    /// <summary>
    /// The button says what pressing it does next, not what the console is
    /// doing now: a pause button that reads "Paused" looks like it is stuck.
    /// </summary>
    public string PauseButtonText => IsConsolePaused ? "Follow" : "Pause";

    /// <summary>Raised when the view should jump to the newest line again.</summary>
    public event EventHandler? ResumeScrollRequested;

    partial void OnIsConsolePausedChanged(bool value)
    {
        if (!value) PausedLineCount = 0;
        NotifyPause();
    }

    partial void OnPausedLineCountChanged(int value) => NotifyPause();

    private void NotifyPause()
    {
        OnPropertyChanged(nameof(PauseBanner));
        OnPropertyChanged(nameof(HasPausedLines));
        OnPropertyChanged(nameof(PauseButtonText));
    }

    /// <summary>
    /// Called by AppendLine. A paused console keeps every line; it only stops
    /// following the newest one, so nothing is lost while the sysop reads.
    /// </summary>
    internal void NoteConsoleLine()
    {
        if (IsConsolePaused)
        {
            PausedLineCount++;
        }

        // A find bar counts what arrived, but the match the sysop is reading
        // must not move under them.
        if (IsFindOpen) RefreshFindCounts();
    }

    [RelayCommand]
    private void TogglePause() => IsConsolePaused = !IsConsolePaused;

    [RelayCommand]
    private void ResumeConsole()
    {
        IsConsolePaused = false;
        ResumeScrollRequested?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------------------ find text

    [ObservableProperty] private bool _isFindOpen;
    [ObservableProperty] private string _findText = "";
    [ObservableProperty] private int _findCount;
    [ObservableProperty] private int _findIndex = -1;

    /// <summary>"3 of 12", or "No matches".</summary>
    public string FindStatus => ConsoleFind.Status(FindCount, FindIndex);

    /// <summary>Raised with the line number to scroll to.</summary>
    public event EventHandler<int>? FindMatchRequested;

    /// <summary>Raised when the find box should take the keyboard.</summary>
    public event EventHandler? FindOpened;

    partial void OnFindTextChanged(string value) => FindFrom(0);

    private void FindFrom(int index)
    {
        var result = ConsoleFind.Search(ConsoleLineTexts(), FindText, index);

        FindCount = result.Count;
        FindIndex = result.Index;
        OnPropertyChanged(nameof(FindStatus));

        if (result.LineIndex >= 0) FindMatchRequested?.Invoke(this, result.LineIndex);
    }

    /// <summary>Recounts without moving the match, for a line that just arrived.</summary>
    private void RefreshFindCounts()
    {
        var result = ConsoleFind.Search(ConsoleLineTexts(), FindText, Math.Max(0, FindIndex));

        FindCount = result.Count;

        // The first match is the current one when there was none before, so a
        // find box that was waiting starts at "1 of N" instead of "0 of N".
        FindIndex = result.Count == 0 ? -1 : Math.Clamp(FindIndex, 0, result.Count - 1);
        OnPropertyChanged(nameof(FindStatus));
    }

    [RelayCommand]
    private void ToggleFind()
    {
        IsFindOpen = !IsFindOpen;
        if (IsFindOpen) FindOpened?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CloseFind() => IsFindOpen = false;

    [RelayCommand]
    private void FindNext() => FindFrom(Math.Max(0, FindIndex) + 1);

    [RelayCommand]
    private void FindPrevious() => FindFrom(Math.Max(0, FindIndex) - 1);

    private IReadOnlyList<string> ConsoleLineTexts()
    {
        var texts = new List<string>(Lines.Count);
        foreach (var line in Lines) texts.Add(line.Text);
        return texts;
    }

    // --------------------------------------------------------------- history search

    [ObservableProperty] private bool _isHistoryOpen;
    [ObservableProperty] private string _historyQuery = "";
    [ObservableProperty] private string? _selectedHistoryEntry;

    /// <summary>Matches for the query, newest first.</summary>
    public ObservableCollection<string> HistoryResults { get; } = [];

    /// <summary>Raised when the history search box should take the keyboard.</summary>
    public event EventHandler? HistoryOpened;

    partial void OnHistoryQueryChanged(string value) => RefillHistory();

    private void RefillHistory()
    {
        HistoryResults.Clear();

        if (string.IsNullOrWhiteSpace(HistoryQuery))
        {
            // An empty box shows what was typed lately rather than nothing, so
            // Ctrl+R is useful before a query is remembered.
            for (int i = _history.Count - 1; i >= 0 && HistoryResults.Count < 10; i--)
                HistoryResults.Add(_history[i]);
        }
        else
        {
            foreach (string entry in HistorySearch.Matches(_history, HistoryQuery, 20))
                HistoryResults.Add(entry);
        }

        SelectedHistoryEntry = HistoryResults.FirstOrDefault();
    }

    [RelayCommand]
    private void ToggleHistorySearch()
    {
        IsHistoryOpen = !IsHistoryOpen;

        if (!IsHistoryOpen) return;

        HistoryQuery = "";
        RefillHistory();
        HistoryOpened?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void CloseHistorySearch() => IsHistoryOpen = false;

    /// <summary>Moves the chosen entry, clamped to the list.</summary>
    [RelayCommand]
    private void MoveHistorySelection(int step)
    {
        if (HistoryResults.Count == 0) return;

        int index = SelectedHistoryEntry is null ? 0 : HistoryResults.IndexOf(SelectedHistoryEntry);
        if (index < 0) index = 0;

        index = Math.Clamp(index + step, 0, HistoryResults.Count - 1);
        SelectedHistoryEntry = HistoryResults[index];
    }

    /// <summary>Puts the chosen command in the input box. It does not send it.</summary>
    [RelayCommand]
    private void ApplyHistoryEntry()
    {
        string? entry = SelectedHistoryEntry ?? HistoryResults.FirstOrDefault();

        if (!string.IsNullOrWhiteSpace(entry)) CommandInput = entry;

        IsHistoryOpen = false;
    }

    // ------------------------------------------------------- actions from a line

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
        SelectedTableIndex = 0;

        AppendLine(ConsoleLineKind.Info, $"Station {call} opened in the Nodes view.");
    }

    /// <summary>Opens or closes a port's details sheet from a console line.</summary>
    public void ShowPortFromConsole(int portNum)
    {
        if (State is null || portNum <= 0) return;

        State.TogglePortDetailsCommand.Execute(portNum);
    }
}
