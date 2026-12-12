using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Notice;

namespace QSPacket.App.ViewModels;

/// <summary>
/// One notice as the window shows it, with its own two commands.
/// <para>
/// The commands ride on the item rather than being found through a parent
/// binding: a notice sits outside the panel tree, and reaching up for a command
/// there is the kind of binding that works in a test and fails on screen.
/// </para>
/// </summary>
public sealed class NoticeItem
{
    public NoticeItem(
        Notice notice,
        Action<NoticeItem> open,
        Action<NoticeItem> dismiss,
        string actionLabel = "",
        Action<NoticeItem>? action = null)
    {
        Notice = notice;
        ActionLabel = actionLabel;
        HasAction = actionLabel.Length > 0 && action is not null;

        Open = new RelayCommand(() => open(this));
        Dismiss = new RelayCommand(() => dismiss(this));
        Run = new RelayCommand(() =>
        {
            dismiss(this);
            action?.Invoke(this);
        });
    }

    public Notice Notice { get; }

    /// <summary>True once the list has been opened over it.</summary>
    public bool IsRead { get; set; }

    public string Text => Notice.Text;

    public string Time => Notice.At.LocalDateTime.ToString("HH:mm:ss");

    public bool OpensMailbox => Notice.Kind == NoticeKind.NewMail;

    public IRelayCommand Open { get; }

    public IRelayCommand Dismiss { get; }

    /// <summary>
    /// The one button an assistant suggestion carries. A suggestion that is
    /// only a sentence has no button at all.
    /// </summary>
    public bool HasAction { get; }

    public string ActionLabel { get; }

    public IRelayCommand Run { get; }
}

/// <summary>
/// The small notices that save a sysop from reading the console: new mail, an
/// inbound station, a port that just went down, and a forwarding run's result.
/// <para>
/// The decision about what is worth a notice is in QSPacket.Core, with its own
/// tests; this subject supplies the readings and keeps the result. Nothing here
/// repeats a notice it was not given, and nothing fires on the first reading, so
/// starting the node does not produce a burst of stale news.
/// </para>
/// </summary>
public sealed partial class NoticesViewModel : ObservableObject
{
    private readonly NoticeSampler _sampler = new();

    /// <summary>The fixed rules that let the assistant speak first.</summary>
    private readonly AssistantRules _rules = new();

    /// <summary>What a suggestion's one button does. The window wires it.</summary>
    public Action<AssistantSuggestion>? RunSuggestion { get; set; }

    /// <summary>The settings live in the shell store, so they survive a restart.</summary>
    private readonly Func<NoticeSettings> _settings;

    private readonly Action _save;

    private readonly Action _openMailbox;

    public NoticesViewModel(Func<NoticeSettings> settings, Action save, Action openMailbox)
    {
        _settings = settings;
        _save = save;
        _openMailbox = openMailbox;
    }

    /// <summary>The notices kept for this run, newest first, at most four.</summary>
    public ObservableCollection<NoticeItem> Items { get; } = [];

    /// <summary>
    /// A new notice that entered the list and stayed. Raised once per notice,
    /// and never for one the four-item limit pushed out.
    /// </summary>
    public event Action<NoticeItem>? NoticeAdded;

    public bool HasNotices => Items.Count > 0;

    /// <summary>True while the list is drawn above the status bar.</summary>
    [ObservableProperty] private bool _isOpen;

    /// <summary>How many have arrived since the list was last opened.</summary>
    public int UnreadCount => Items.Count(item => !item.IsRead);

    public bool HasUnread => UnreadCount > 0;

    /// <summary>The status-bar word: the count is there only when there is one.</summary>
    public string Label => UnreadCount > 0 ? $"Notices {UnreadCount}" : "Notices";

    public string AccessibleName => UnreadCount > 0
        ? $"Notices, {UnreadCount} unread. Opens the list"
        : "Notices. Opens the list";

    /// <summary>
    /// Opens the list above the status bar. Opening it is reading it, so the
    /// count goes back to zero until something new arrives.
    /// </summary>
    [RelayCommand]
    private void ToggleList()
    {
        if (IsOpen)
        {
            IsOpen = false;
            return;
        }

        foreach (var item in Items) item.IsRead = true;

        IsOpen = true;
        Raised();
    }

    [RelayCommand]
    private void CloseList() => IsOpen = false;

    /// <summary>Everything that reads the list at once: count, word and name.</summary>
    private void Raised()
    {
        OnPropertyChanged(nameof(HasNotices));
        OnPropertyChanged(nameof(UnreadCount));
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(AccessibleName));
    }

    public string NewMailMenuText => MenuText("New mail", _settings().NewMail);

    public string InboundMenuText => MenuText("An inbound station", _settings().InboundConnect);

    public string PortDownMenuText => MenuText("A port going down", _settings().PortDown);

    public string ForwardMenuText => MenuText("A forwarding run", _settings().Forward);

    public string AssistantMenuText => MenuText("An assistant suggestion", _settings().Assistant);

    private static string MenuText(string what, bool on) => $"{what}: {(on ? "on" : "off")}";

    [RelayCommand]
    private void ToggleNewMail() => Set(NoticeKind.NewMail, !_settings().NewMail);

    [RelayCommand]
    private void ToggleInbound() => Set(NoticeKind.InboundConnect, !_settings().InboundConnect);

    [RelayCommand]
    private void TogglePortDown() => Set(NoticeKind.PortDown, !_settings().PortDown);

    [RelayCommand]
    private void ToggleForward() => Set(NoticeKind.Forward, !_settings().Forward);

    [RelayCommand]
    private void ToggleAssistant() => Set(NoticeKind.Assistant, !_settings().Assistant);

    private void Set(NoticeKind kind, bool on)
    {
        var settings = _settings();

        switch (kind)
        {
            case NoticeKind.NewMail: settings.NewMail = on; break;
            case NoticeKind.InboundConnect: settings.InboundConnect = on; break;
            case NoticeKind.PortDown: settings.PortDown = on; break;
            case NoticeKind.Assistant: settings.Assistant = on; break;
            default: settings.Forward = on; break;
        }

        OnPropertyChanged(nameof(NewMailMenuText));
        OnPropertyChanged(nameof(InboundMenuText));
        OnPropertyChanged(nameof(PortDownMenuText));
        OnPropertyChanged(nameof(ForwardMenuText));
        OnPropertyChanged(nameof(AssistantMenuText));

        _save();
    }

    /// <summary>
    /// Takes one reading and keeps whatever the rules call news. Called from the
    /// window's one-second refresh, so a notice appears within a second of the
    /// thing it is about.
    /// </summary>
    public void Sample(NoticeSample sample, DateTimeOffset now)
    {
        List<NoticeItem> added = [];

        foreach (var notice in _sampler.Sample(sample, _settings(), now))
        {
            var item = new NoticeItem(notice, Open, Dismiss);
            Items.Insert(0, item);
            added.Add(item);
        }

        Keep(added);
    }

    /// <summary>
    /// Adds the suggestions the fixed rules found. The rules never call a model
    /// and never change a value: each one is a sentence and at most one button,
    /// and the same suggestion is held back for an hour.
    /// </summary>
    public void SampleAssistant(
        IReadOnlyList<AssistantPortFact> ports, AssistantNodeFact node, DateTimeOffset now)
    {
        if (!_settings().Assistant) return;

        List<NoticeItem> added = [];

        foreach (var suggestion in _rules.Evaluate(ports, node, now))
        {
            var notice = new Notice(NoticeKind.Assistant, suggestion.Id, suggestion.Text, now);

            var item = new NoticeItem(
                notice, Open, Dismiss, suggestion.ActionLabel,
                _ => RunSuggestion?.Invoke(suggestion));

            Items.Insert(0, item);
            added.Add(item);
        }

        Keep(added);
    }

    /// <summary>
    /// Keeps the newest four, and tells the window about whatever stayed. A
    /// notice the limit pushed out is not announced: it was never on screen.
    /// </summary>
    private void Keep(List<NoticeItem> added)
    {
        while (Items.Count > 4) Items.RemoveAt(Items.Count - 1);

        foreach (var item in added)
        {
            if (Items.Contains(item)) NoticeAdded?.Invoke(item);
        }

        Raised();
    }

    private void Dismiss(NoticeItem item)
    {
        Items.Remove(item);

        if (Items.Count == 0) IsOpen = false;

        Raised();
    }

    /// <summary>A new-mail notice is the one worth a click.</summary>
    private void Open(NoticeItem item)
    {
        Dismiss(item);

        if (item.OpensMailbox) _openMailbox();
    }
}
