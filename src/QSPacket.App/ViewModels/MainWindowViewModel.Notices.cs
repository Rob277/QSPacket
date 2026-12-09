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
    public NoticeItem(Notice notice, Action<NoticeItem> open, Action<NoticeItem> dismiss)
    {
        Notice = notice;

        Open = new RelayCommand(() => open(this));
        Dismiss = new RelayCommand(() => dismiss(this));
    }

    public Notice Notice { get; }

    public string Text => Notice.Text;

    public string Time => Notice.At.LocalDateTime.ToString("HH:mm:ss");

    public bool OpensMailbox => Notice.Kind == NoticeKind.NewMail;

    public IRelayCommand Open { get; }

    public IRelayCommand Dismiss { get; }
}

/// <summary>
/// The small notices that save a sysop from reading the console: new mail, an
/// inbound station, a port that just went down, and a forwarding run's result.
/// <para>
/// The decision about what is worth a notice is in QSPacket.Core, with its own
/// tests; this part supplies the readings and draws the result. Nothing here
/// repeats a notice it was not given, and nothing fires on the first reading,
/// so starting the node does not produce a burst of stale news.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    private readonly NoticeSampler _noticeSampler = new();

    /// <summary>The notices still on screen, newest first, at most four.</summary>
    public ObservableCollection<NoticeItem> Notices { get; } = [];

    public bool HasNotices => Notices.Count > 0;

    public NoticeSettings NoticeSettings => _shell.Notices;

    public string NewMailMenuText => NoticeMenuText("New mail", _shell.Notices.NewMail);

    public string InboundMenuText => NoticeMenuText("An inbound station", _shell.Notices.InboundConnect);

    public string PortDownMenuText => NoticeMenuText("A port going down", _shell.Notices.PortDown);

    public string ForwardMenuText => NoticeMenuText("A forwarding run", _shell.Notices.Forward);

    private static string NoticeMenuText(string what, bool on) => $"{what}: {(on ? "on" : "off")}";

    [RelayCommand]
    private void ToggleNoticeNewMail() => SetNotice(NoticeKind.NewMail, !_shell.Notices.NewMail);

    [RelayCommand]
    private void ToggleNoticeInbound() => SetNotice(NoticeKind.InboundConnect, !_shell.Notices.InboundConnect);

    [RelayCommand]
    private void ToggleNoticePortDown() => SetNotice(NoticeKind.PortDown, !_shell.Notices.PortDown);

    [RelayCommand]
    private void ToggleNoticeForward() => SetNotice(NoticeKind.Forward, !_shell.Notices.Forward);

    private void SetNotice(NoticeKind kind, bool on)
    {
        switch (kind)
        {
            case NoticeKind.NewMail: _shell.Notices.NewMail = on; break;
            case NoticeKind.InboundConnect: _shell.Notices.InboundConnect = on; break;
            case NoticeKind.PortDown: _shell.Notices.PortDown = on; break;
            default: _shell.Notices.Forward = on; break;
        }

        OnPropertyChanged(nameof(NewMailMenuText));
        OnPropertyChanged(nameof(InboundMenuText));
        OnPropertyChanged(nameof(PortDownMenuText));
        OnPropertyChanged(nameof(ForwardMenuText));

        SaveShell();
    }

    /// <summary>Opens the log window, which reads qspacket.log and never edits it.</summary>
    [RelayCommand]
    private void OpenLog() => WindowRequested?.Invoke(this, "log");

    [RelayCommand]
    private void DismissNotice(NoticeItem? item)
    {
        if (item is not null) Notices.Remove(item);

        OnPropertyChanged(nameof(HasNotices));
    }

    /// <summary>A new-mail notice is the one worth a click.</summary>
    [RelayCommand]
    private void OpenNotice(NoticeItem? item)
    {
        if (item is null) return;

        DismissNotice(item);

        if (item.OpensMailbox) ShowMailbox();
    }

    /// <summary>
    /// Takes one reading and keeps whatever the rules call news. Called from the
    /// window's one-second refresh, so a notice appears within a second of the
    /// thing it is about.
    /// </summary>
    private void SampleNotices()
    {
        DateTimeOffset now = DateTimeOffset.Now;

        var sessions = _runtime.Users
            .Select(user => new NoticeSession(
                user.Call,
                user.Port,
                Sessions?.IsOutboundSession(user.Port, user.Call) == true))
            .ToList();

        var ports = _runtime.Ports
            .Select(port => new NoticePort(
                port.PortNum,
                port.IsActive,
                port.StatusMessage ?? "",
                port.Id))
            .ToList();

        var mail = BbsStore?.All;
        int mailCount = mail?.Count ?? 0;
        string lastFrom = mail is { Count: > 0 }
            ? mail.OrderByDescending(m => m.StoredAt).First().From
            : "";

        var sample = new NoticeSample(
            mailCount,
            lastFrom,
            sessions,
            ports,
            _host?.Events.Snapshot() ?? []);

        foreach (var notice in _noticeSampler.Sample(sample, _shell.Notices, now))
        {
            Notices.Insert(0, new NoticeItem(notice, OpenNotice, DismissNotice));
        }

        while (Notices.Count > 4) Notices.RemoveAt(Notices.Count - 1);

        OnPropertyChanged(nameof(HasNotices));
    }
}
