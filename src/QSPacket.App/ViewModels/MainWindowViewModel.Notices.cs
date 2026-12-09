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
    }
}
