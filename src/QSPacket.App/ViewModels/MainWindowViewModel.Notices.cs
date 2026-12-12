using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Notice;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The shell's part of the notices: it owns the subject and feeds it one
/// reading a second. The collection, the toggles and the commands live in
/// <see cref="NoticesViewModel"/>, so the window does not carry the rules.
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>The notices on screen, the View menu toggles and the dismiss commands.</summary>
    public NoticesViewModel Notices { get; }

    /// <summary>
    /// The state words a screen reader hears. The rules are in a plain class
    /// with its own tests; only transitions reach it, never a ticking counter.
    /// </summary>
    public LiveAnnouncer Live { get; } = new();

    /// <summary>Opens the log window, which reads qspacket.log and never edits it.</summary>
    [RelayCommand]
    private void OpenLog() => WindowRequested?.Invoke(this, "log");

    /// <summary>
    /// Takes one reading and hands it over. The decision about what is news is
    /// in Core; this part only supplies what the node knows.
    /// </summary>
    private void SampleNotices()
    {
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

        Notices.Sample(
            new NoticeSample(
                mailCount,
                lastFrom,
                sessions,
                ports,
                _host?.Events.Snapshot() ?? []),
            DateTimeOffset.Now);

        // The same reading settles the announcer: its first state is the
        // launch baseline, and only changes after that are news.
        Live.State(
            ports.Select(port => new LivePort(port.PortNum, port.IsUp)).ToList(),
            sessions.Where(session => !session.Outbound).Select(session => session.Call).ToList(),
            DateTimeOffset.Now);

        PumpAnnouncements();
    }

    /// <summary>
    /// Publishes a settled message to the status bar's one live element. A tick
    /// with nothing to say leaves the name alone.
    /// </summary>
    private void PumpAnnouncements()
    {
        if (Live.Pump(DateTimeOffset.Now) is { } text) StatusBar.LiveName = text;
    }
}
