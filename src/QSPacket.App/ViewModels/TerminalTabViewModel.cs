using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace QSPacket.App.ViewModels;

/// <summary>What a conversation tab is doing. Drives the colour and the words.</summary>
public enum TerminalState
{
    /// <summary>The local console: no session, never ends.</summary>
    Console,

    /// <summary>A connect was asked for and has not answered yet.</summary>
    Connecting,

    /// <summary>A session is up.</summary>
    Connected,

    /// <summary>The session finished in the ordinary way, or the sysop closed it.</summary>
    Ended,

    /// <summary>The session broke: a timeout, a reset or a refusal.</summary>
    Failed,
}

/// <summary>
/// The colour and the words a tab uses for its state.
/// <para>
/// Colour alone is not enough: a sysop who cannot tell the shades apart, or who
/// listens to a screen reader, must still hear that a tab has ended. So every
/// state has a word, and the word goes in the tab's accessible name.
/// </para>
/// </summary>
public static class TerminalStateWords
{
    /// <summary>The word for a state, in lower case so it reads inside a line.</summary>
    public static string Words(TerminalState state) => state switch
    {
        TerminalState.Console => "local console",
        TerminalState.Connecting => "connecting",
        TerminalState.Connected => "connected",
        TerminalState.Ended => "ended",
        _ => "failed",
    };

    /// <summary>
    /// The palette key for a state. Up, warn and down mean what they mean
    /// everywhere else in the window, so a sysop reads the strip with the same
    /// eye as the port lamps.
    /// </summary>
    public static string BrushKey(TerminalState state) => state switch
    {
        TerminalState.Connected => "UpBrush",
        TerminalState.Connecting => "WarnBrush",
        TerminalState.Failed => "DownBrush",
        _ => "MutedBrush",
    };

    /// <summary>
    /// True when a close reason reads as a fault. A session that timed out is
    /// not the same news as one the sysop ended, and the tab should not pretend
    /// otherwise.
    /// </summary>
    public static bool ReadsAsFault(string reason)
    {
        foreach (string word in FaultWords)
            if (reason.Contains(word, StringComparison.OrdinalIgnoreCase)) return true;

        return false;
    }

    private static readonly string[] FaultWords =
    ["fail", "error", "timeout", "timed out", "reset", "lost", "refused", "retry"];
}

/// <summary>A port choice in the connect bar.</summary>
public sealed record PortOption(int PortNum, string Id)
{
    public override string ToString() => $"{PortNum} — {Id}";
}

/// <summary>
/// One conversation in the console panel: either the local console, which is
/// always there, or an AX.25 connection to a station.
/// <para>
/// Text arrives in chunks, not lines — a terminal shows a character as it is
/// echoed — so the buffer takes raw text and only normalises the line endings.
/// Appending a newline per chunk would put every echoed character on its own
/// line, which is not what a terminal does.
/// </para>
/// </summary>
public sealed partial class TerminalTabViewModel : ObservableObject
{
    /// <summary>
    /// Characters kept per conversation. A long session on a quiet night would
    /// otherwise grow without bound; this is enough to scroll back through.
    /// </summary>
    private const int MaxCharacters = 64_000;

    private readonly StringBuilder _buffer = new();
    private readonly object _gate = new();

    /// <summary>
    /// Set when text arrived without a line ending: typed echo, one character
    /// at a time. It is held until the next flush, because rebuilding a long
    /// conversation for every character is what made a busy session crawl.
    /// </summary>
    private bool _pending;

    public TerminalTabViewModel(int slot, string title, bool isConsole)
    {
        Slot = slot;
        Title = title;
        IsConsole = isConsole;
        Status = isConsole ? "local console" : "not connected";
        State = isConsole ? TerminalState.Console : TerminalState.Connecting;
    }

    /// <summary>Position in the tab strip, 1 being the console.</summary>
    public int Slot { get; }

    /// <summary>
    /// True for the local console. It has no session behind it and is never
    /// dropped, so the strip always has a tab connected to the node.
    /// </summary>
    public bool IsConsole { get; }

    [ObservableProperty] private string _title;
    [ObservableProperty] private string _output = "";
    [ObservableProperty] private string _input = "";
    [ObservableProperty] private string _status = "";
    [ObservableProperty] private bool _isConnected;

    /// <summary>True for the tab whose conversation is on screen.</summary>
    [ObservableProperty] private bool _isSelected;

    /// <summary>
    /// True while the sysop is looking at this conversation. The shell sets it
    /// from the workspace and the selected tab, so a line that arrives in a tab
    /// nobody is reading is counted and one that arrives on screen is not.
    /// </summary>
    [ObservableProperty] private bool _isWatched;

    /// <summary>Lines that arrived while this tab was not watched.</summary>
    [ObservableProperty] private int _unreadCount;

    public bool HasUnread => UnreadCount > 0;

    /// <summary>The count after the tab's name, for a screen reader.</summary>
    public string UnreadWords => UnreadCount == 1 ? "1 new line" : $"{UnreadCount} new lines";

    /// <summary>Counts lines the sysop has not seen. Never negative.</summary>
    public void MarkUnread(int lines)
    {
        if (lines > 0) UnreadCount += lines;
    }

    /// <summary>Clears the mark. Called when the tab becomes the one on screen.</summary>
    public void ClearUnread() => UnreadCount = 0;

    partial void OnUnreadCountChanged(int value)
    {
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(UnreadWords));
        OnPropertyChanged(nameof(TabAccessibleName));
    }

    /// <summary>State of the conversation, for the tab colour and its words.</summary>
    [ObservableProperty] private TerminalState _state;

    /// <summary>
    /// The application the session reached, named by the caller from the
    /// configured APPLICATION lines. A session carries no such name itself, so
    /// empty means "nobody has said", not "none".
    /// </summary>
    [ObservableProperty] private string _application = "";

    /// <summary>Port as the connect bar showed it, for the session header.</summary>
    [ObservableProperty] private string _portLabel = "";

    /// <summary>Port the session runs on. Unused by the console.</summary>
    public int PortNum { get; init; }

    /// <summary>Station at the far end. Empty for the console.</summary>
    public string RemoteCall { get; init; } = "";

    /// <summary>What the tab strip shows.</summary>
    public string TabLabel => $"{Slot} {Title}";

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(TabLabel));

    /// <summary>The state in a word, so colour is never the only signal.</summary>
    public string StateWord => TerminalStateWords.Words(State);

    /// <summary>Palette key for the tab's state colour.</summary>
    public string StateBrushKey => TerminalStateWords.BrushKey(State);

    /// <summary>What a screen reader reads for the tab.</summary>
    public string TabAccessibleName => HasUnread
        ? $"{TabLabel}, {StateWord}, {UnreadWords}"
        : $"{TabLabel}, {StateWord}";

    /// <summary>
    /// One line above a session's output: who is at the far end, which
    /// application answered, which port, and what the session is doing. The tab
    /// tooltip uses the same line, so there is one answer to the question.
    /// </summary>
    public string SessionHeader => IsConsole
        ? "Local console"
        : $"{RemoteCall} - {ApplicationName} - port {PortLabel} - {StateWord}";

    /// <summary>The application, or a plain statement that nobody named one.</summary>
    public string ApplicationName =>
        Application.Length > 0 ? Application : "no application named";

    partial void OnStateChanged(TerminalState value)
    {
        OnPropertyChanged(nameof(StateWord));
        OnPropertyChanged(nameof(StateBrushKey));
        OnPropertyChanged(nameof(TabAccessibleName));
        OnPropertyChanged(nameof(SessionHeader));
    }

    partial void OnApplicationChanged(string value)
    {
        OnPropertyChanged(nameof(ApplicationName));
        OnPropertyChanged(nameof(SessionHeader));
    }

    partial void OnPortLabelChanged(string value) => OnPropertyChanged(nameof(SessionHeader));

    /// <summary>
    /// Appends text to the conversation, keeping the buffer bounded. A complete
    /// line goes straight to the view; text without a line ending waits for
    /// <see cref="Flush"/>, so echo cannot rebuild the conversation once per
    /// character.
    /// </summary>
    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        int lines = 0;

        lock (_gate)
        {
            string normalised = text.Replace("\r\n", "\n").Replace('\r', '\n');
            _buffer.Append(normalised);

            if (_buffer.Length > MaxCharacters)
                _buffer.Remove(0, _buffer.Length - MaxCharacters);

            if (normalised.Contains('\n'))
            {
                Publish();
                lines = normalised.Count(character => character == '\n');
            }
            else _pending = true;
        }

        if (!IsWatched) MarkUnread(lines);
    }

    /// <summary>
    /// Hands any held-back text to the view. The window calls this a few times a
    /// second, so echo still appears as it is typed.
    /// </summary>
    public void Flush()
    {
        bool published;

        lock (_gate)
        {
            published = _pending;
            if (_pending) Publish();
        }

        // One flush is one publish, whatever the chunk holds: counted as one
        // line so a character-at-a-time echo cannot inflate the badge.
        if (published && !IsWatched) MarkUnread(1);
    }

    /// <summary>True while text is waiting for the next flush.</summary>
    public bool HasPendingOutput
    {
        get { lock (_gate) return _pending; }
    }

    /// <summary>Empties this conversation.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _buffer.Clear();
            _pending = false;
            Output = "";
        }
    }

    /// <summary>Publishes the buffer. Called with the lock held.</summary>
    private void Publish()
    {
        _pending = false;
        Output = _buffer.ToString();
    }
}
