using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.App.Services;
using QSPacket.Core.ConsoleTools;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The console: the lines the window draws, the command box, the typed history,
/// the pause, the find bar and the history search.
/// <para>
/// Split out of the window view model so the window is a shell and this subject
/// can be tested on its own. It knows nothing about the node or the window: the
/// shell hands it the lines the node produces and the sentence that says where
/// typing goes, and the code-behind subscribes to the three requests below.
/// </para>
/// </summary>
public sealed partial class ConsoleViewModel : ObservableObject
{
    // ------------------------------------------------------------------- lines

    /// <summary>
    /// Console lines, kept separately so the view can colour them by kind.
    /// </summary>
    public ObservableCollection<ConsoleLine> Lines { get; } = [];

    /// <summary>
    /// The whole console as text, for copying to a file. Built on demand: the
    /// view draws <see cref="Lines"/> directly, so appending a line does not
    /// rebuild a 5,000-line string.
    /// </summary>
    public string OutputText =>
        string.Join(Environment.NewLine, Lines.Select(line => $"[{line.Timestamp}] {line.Text}"));

    /// <summary>
    /// Adds one line and counts it for the pause and find tools. The shell owns
    /// the log file, so writing to the log stays there.
    /// </summary>
    public void Append(ConsoleLineKind kind, string text)
    {
        Lines.Add(new ConsoleLine(kind, text, DateTimeOffset.Now));

        // Cap the console so a long-running node does not grow without bound.
        // The view is a virtualised list, so adding a line costs one row.
        while (Lines.Count > 5_000) Lines.RemoveAt(0);

        NoteConsoleLine();
    }

    // -------------------------------------------------------------- command box

    [ObservableProperty] private string _commandInput = "";

    private readonly List<string> _history = [];
    private int _historyIndex;

    /// <summary>The line the node just ran goes into the typed history.</summary>
    public void PushHistory(string input)
    {
        _history.Add(input);
        _historyIndex = _history.Count;
    }

    /// <summary>Recalls a previous command, for the up/down arrow keys.</summary>
    public void RecallHistory(int direction)
    {
        if (_history.Count == 0) return;

        _historyIndex = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        CommandInput = _historyIndex < _history.Count ? _history[_historyIndex] : "";
    }

    /// <summary>Completes the current input against the command list.</summary>
    public void CompleteCommand()
    {
        string prefix = CommandInput.Trim().ToUpperInvariant();
        if (prefix.Length == 0) return;

        var matches = CommandProcessor.CommandNames
            .Where(c => c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
            CommandInput = matches[0];
        else if (matches.Count > 1)
            Append(ConsoleLineKind.Info, string.Join("  ", matches));
    }

    [RelayCommand]
    private void ClearConsole()
    {
        Lines.Clear();
        Append(ConsoleLineKind.Info, "Console cleared.");
    }

    // ------------------------------------------------------------ where typing goes

    /// <summary>
    /// The sentence above the command line. The same box sends a node command in
    /// the console and a message in a session tab, so it has to say which. The
    /// shell works it out from the open tab and hands it over.
    /// </summary>
    [ObservableProperty] private string _typingTarget = "Typing to the local console";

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
    /// Called by Append. A paused console keeps every line; it only stops
    /// following the newest one, so nothing is lost while the sysop reads.
    /// </summary>
    private void NoteConsoleLine()
    {
        if (IsConsolePaused)
        {
            PausedLineCount++;
        }

        // Scrolled up, or paused: the line is waiting, and the count says how
        // many arrived while the sysop was reading something else.
        if (IsConsolePaused || !IsFollowingNewest)
        {
            NewLineCount++;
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
        NoteAtBottom();
        ResumeScrollRequested?.Invoke(this, EventArgs.Empty);
    }

    // ------------------------------------------------------- following the tail

    /// <summary>
    /// True while the view is at the newest line. The view writes it from the
    /// scroll position, so the rule is the position and not a second opinion.
    /// </summary>
    [ObservableProperty] private bool _isFollowingNewest = true;

    /// <summary>Lines that arrived while the console was not at the bottom.</summary>
    [ObservableProperty] private int _newLineCount;

    public bool HasNewLines => NewLineCount > 0;

    public string NewLinesText => NewLineCount == 1 ? "1 new line ↓" : $"{NewLineCount} new lines ↓";

    /// <summary>Raised when the tail button asks the view to go to the newest line.</summary>
    public event EventHandler? NewestRequested;

    /// <summary>The view found the newest line on screen: nothing is waiting.</summary>
    public void NoteAtBottom()
    {
        IsFollowingNewest = true;
        NewLineCount = 0;
    }

    /// <summary>Goes back to the newest line and clears the wait.</summary>
    [RelayCommand]
    private void JumpToNewest()
    {
        IsConsolePaused = false;
        NoteAtBottom();
        NewestRequested?.Invoke(this, EventArgs.Empty);
    }

    partial void OnNewLineCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasNewLines));
        OnPropertyChanged(nameof(NewLinesText));
    }

    partial void OnIsFollowingNewestChanged(bool value)
    {
        if (value) NewLineCount = 0;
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

    /// <summary>True while there is something to choose. An empty list needs a sentence.</summary>
    public bool HasHistoryResults => HistoryResults.Count > 0;

    /// <summary>What the bar says when there is nothing to list.</summary>
    public string HistoryEmptyText => _history.Count == 0
        ? "No command has been typed in this run yet."
        : "No earlier command matches that.";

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

        OnPropertyChanged(nameof(HasHistoryResults));
        OnPropertyChanged(nameof(HistoryEmptyText));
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
}
