using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace QSPacket.App.ViewModels;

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

    public TerminalTabViewModel(int slot, string title, bool isConsole)
    {
        Slot = slot;
        Title = title;
        IsConsole = isConsole;
        Status = isConsole ? "local console" : "not connected";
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

    /// <summary>Port the session runs on. Unused by the console.</summary>
    public int PortNum { get; init; }

    /// <summary>Station at the far end. Empty for the console.</summary>
    public string RemoteCall { get; init; } = "";

    /// <summary>What the tab strip shows.</summary>
    public string TabLabel => $"{Slot} {Title}";

    partial void OnTitleChanged(string value) => OnPropertyChanged(nameof(TabLabel));

    /// <summary>Appends text to the conversation, keeping the buffer bounded.</summary>
    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text)) return;

        lock (_gate)
        {
            _buffer.Append(text.Replace("\r\n", "\n").Replace('\r', '\n'));

            if (_buffer.Length > MaxCharacters)
                _buffer.Remove(0, _buffer.Length - MaxCharacters);

            Output = _buffer.ToString();
        }
    }

    /// <summary>Empties this conversation.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _buffer.Clear();
            Output = "";
        }
    }
}
