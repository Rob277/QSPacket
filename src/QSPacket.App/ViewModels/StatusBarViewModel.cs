using CommunityToolkit.Mvvm.ComponentModel;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The status bar: the chips and the one-line summary at the bottom of the
/// window.
/// <para>
/// A subject of its own rather than a handful of properties on the tables view
/// model, because the bar is about the node as a whole and must keep reading
/// sensibly while a table is being searched or sorted. It is handed the facts
/// once per refresh and works out the words from Core, so what the bar says is
/// tested where the words are.
/// </para>
/// </summary>
public sealed partial class StatusBarViewModel : ObservableObject
{
    /// <summary>Mail waiting to be forwarded, for the chip. Set by the window.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(MailChip))]
    private int _pendingMail;

    [ObservableProperty] private string _portsChip = "";

    [ObservableProperty] private bool _portsChipWarning;

    [ObservableProperty] private string _sessionsChip = "";

    [ObservableProperty] private string _mailChip = "";

    /// <summary>The whole bar in one line, for a small window.</summary>
    [ObservableProperty] private string _statusLine = "";

    /// <summary>
    /// The automation name of the bar's one live element. It changes only when
    /// something of state changes, so a screen reader is never read the clock.
    /// </summary>
    [ObservableProperty] private string _liveName = "";

    // ------------------------------------------------------- a message that ends

    /// <summary>How long a success line stays before the node summary returns.</summary>
    public static readonly TimeSpan MessageDuration = TimeSpan.FromSeconds(8);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayLine))]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    private string _message = "";

    /// <summary>When the message goes, or null for a failure, which stays.</summary>
    private DateTimeOffset? _messageUntil;

    public bool HasMessage => Message.Length > 0;

    /// <summary>
    /// The line the bar draws. A message replaces the summary while it is up,
    /// so a save on the Dashboard is answered where the sysop is looking.
    /// </summary>
    public string DisplayLine => HasMessage ? Message : StatusLine;

    partial void OnStatusLineChanged(string value) => OnPropertyChanged(nameof(DisplayLine));

    partial void OnMessageChanged(string value) => OnPropertyChanged(nameof(DisplayLine));

    /// <summary>A short "done" line: it gives the bar back to the summary.</summary>
    public void Say(string text, DateTimeOffset now)
    {
        _messageUntil = now + MessageDuration;
        Message = text;
    }

    /// <summary>
    /// A failure. It stays until the next action says something else: a line
    /// that vanishes is a line a sysop can miss.
    /// </summary>
    public void SayFailure(string text)
    {
        _messageUntil = null;
        Message = text;
    }

    /// <summary>Called from the window's one-second tick; a success line ends here.</summary>
    public void Expire(DateTimeOffset now)
    {
        if (!HasMessage || _messageUntil is not { } until) return;
        if (now < until) return;

        _messageUntil = null;
        Message = "";
    }

    partial void OnPendingMailChanged(int value) =>
        MailChip = StatusChips.Forwards(value).Text;

    /// <summary>
    /// One reading of the node. Called from the tables refresh, which already
    /// has every count in hand: a second walk over the tables for the bar would
    /// be a second answer to the same question.
    /// </summary>
    public void Apply(
        string nodeCall,
        string nodeAlias,
        int portsUp,
        int portsTotal,
        int nodes,
        int links,
        int heard,
        string uptime,
        int sessions)
    {
        var ports = StatusChips.Ports(portsUp, portsTotal);

        if (PortsChip != ports.Text)
        {
            PortsChip = ports.Text;
            PortsChipWarning = ports.IsWarning;
        }

        SessionsChip = StatusChips.Sessions(sessions).Text;
        MailChip = StatusChips.Forwards(PendingMail).Text;

        // The port count is the chip's, so the sentence leaves it out.
        StatusLine = Describe(nodeCall, nodeAlias, nodes, links, heard, uptime);
    }

    /// <summary>
    /// The sentence for the bar.
    /// <para>
    /// Omits the identity entirely when no callsign is configured, rather than
    /// printing an empty slot with dangling separators. On a first run the node
    /// genuinely has no callsign yet, and the line should say so plainly.
    /// </para>
    /// </summary>
    public static string Describe(
        string nodeCall,
        string nodeAlias,
        int nodes,
        int links,
        int heard,
        string uptime)
    {
        var parts = new List<string>();

        if (nodeCall.Length > 0)
        {
            parts.Add(nodeAlias.Length > 0 ? $"{nodeCall} ({nodeAlias})" : nodeCall);
        }
        else
        {
            parts.Add("Not configured");
        }

        parts.Add($"{nodes} nodes");
        parts.Add($"{links} links");
        parts.Add($"{heard} heard");
        parts.Add($"up {uptime}");

        return string.Join("  ·  ", parts);
    }
}
