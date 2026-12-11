using QSPacket.Core.Config;
using QSPacket.Core.Node;

namespace QSPacket.Core.Notice;

/// <summary>The things worth interrupting a sysop for.</summary>
public enum NoticeKind
{
    NewMail,
    InboundConnect,
    PortDown,
    Forward,

    /// <summary>A fixed rule in <see cref="AssistantRules"/> saw something worth a sentence.</summary>
    Assistant,
}

/// <summary>
/// One notice: what happened, in a sentence a person reads at a glance, and the
/// thing it is about, which is what the repeat guard counts.
/// </summary>
public sealed record Notice(NoticeKind Kind, string Subject, string Text, DateTimeOffset At);

/// <summary>
/// Which kinds are on. New mail, an inbound connect and a port going down are on
/// by default, because each one is a thing a sysop acts on; a forwarding run is
/// off, because a scheduled run is routine and would talk every hour.
/// </summary>
public sealed class NoticeSettings
{
    public bool NewMail { get; set; } = true;

    public bool InboundConnect { get; set; } = true;

    public bool PortDown { get; set; } = true;

    public bool Forward { get; set; }

    /// <summary>
    /// On by default: a suggestion appears only when a rule has something
    /// specific to say, and each one is capped to once an hour.
    /// </summary>
    public bool Assistant { get; set; } = true;

    public bool IsOn(NoticeKind kind) => kind switch
    {
        NoticeKind.NewMail => NewMail,
        NoticeKind.InboundConnect => InboundConnect,
        NoticeKind.PortDown => PortDown,
        NoticeKind.Assistant => Assistant,
        _ => Forward,
    };

    public NoticeSettings Copy() => new()
    {
        NewMail = NewMail,
        InboundConnect = InboundConnect,
        PortDown = PortDown,
        Forward = Forward,
        Assistant = Assistant,
    };
}

/// <summary>One station that is connected, as the notice rules see it.</summary>
public sealed record NoticeSession(string Call, int PortNum, bool Outbound);

/// <summary>One port's state at the moment of the sample.</summary>
public sealed record NoticePort(int PortNum, bool IsUp, string Reason, string Id);

/// <summary>
/// What the rules need to know at one moment. Everything is a plain value so a
/// test can build it without a node.
/// </summary>
public sealed record NoticeSample(
    int MailCount,
    string LastMailFrom,
    IReadOnlyList<NoticeSession> Sessions,
    IReadOnlyList<NoticePort> Ports,
    IReadOnlyList<RuntimeEvent> Events)
{
    public static NoticeSample Empty { get; } = new(0, "", [], [], []);
}

/// <summary>
/// Turns two samples into the notices worth showing.
/// <para>
/// A notice is raised by a change, never by a state: a port that has been down
/// for an hour must not raise one a second, and starting the node with mail in
/// the box must not look like new mail. So the first sample only records, and
/// every later one compares. The same notice about the same thing is also held
/// back for a short time, because a flapping link would otherwise fill the
/// screen with the same sentence.
/// </para>
/// </summary>
public sealed class NoticeSampler
{
    /// <summary>How long the same notice about the same thing stays quiet.</summary>
    public const int RepeatSeconds = 20;

    private static readonly string ForwardPrefix = "Forward to ";

    private NoticeSample? _last;

    private readonly Dictionary<string, DateTimeOffset> _shown = new(StringComparer.Ordinal);

    /// <summary>The newest event already accounted for, so a run is not counted twice.</summary>
    private readonly HashSet<string> _seenEvents = new(StringComparer.Ordinal);

    /// <summary>Forgets everything: used when the node restarts or settings change.</summary>
    public void Reset()
    {
        _last = null;
        _shown.Clear();
        _seenEvents.Clear();
    }

    public IReadOnlyList<Notice> Sample(NoticeSample sample, NoticeSettings settings, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(sample);
        ArgumentNullException.ThrowIfNull(settings);

        var found = new List<Notice>();
        NoticeSample? before = _last;
        _last = sample;

        // The first sample is a baseline, not news.
        if (before is not null)
        {
            if (sample.MailCount > before.MailCount)
            {
                int added = sample.MailCount - before.MailCount;

                string text = sample.LastMailFrom.Length > 0
                    ? $"New mail from {sample.LastMailFrom}"
                    : added == 1 ? "New mail arrived" : $"{added} new messages arrived";

                Add(found, settings, new Notice(NoticeKind.NewMail, sample.LastMailFrom, text, now));
            }

            foreach (var session in sample.Sessions)
            {
                if (session.Outbound) continue;

                if (before.Sessions.Any(s =>
                        s.PortNum == session.PortNum
                        && s.Call.Equals(session.Call, StringComparison.OrdinalIgnoreCase)))
                    continue;

                Add(found, settings, new Notice(
                    NoticeKind.InboundConnect,
                    session.Call,
                    $"{session.Call} connected on port {session.PortNum}",
                    now));
            }

            foreach (var port in sample.Ports)
            {
                if (port.IsUp) continue;

                bool wasUp = before.Ports.Any(p => p.PortNum == port.PortNum && p.IsUp)
                    || !before.Ports.Any(p => p.PortNum == port.PortNum);

                if (!wasUp) continue;

                Add(found, settings, new Notice(
                    NoticeKind.PortDown,
                    $"port {port.PortNum}",
                    $"Port {port.PortNum} {(port.Id.Length > 0 ? port.Id : "")} down: " +
                    (port.Reason.Length > 0 ? port.Reason : "no reason given"),
                    now));
            }
        }

        // Forwarding results are already written as runtime events with the
        // peer's name and the counts, so the notice repeats that line rather
        // than guessing a result from a timer.
        foreach (var entry in sample.Events)
        {
            string key = $"{entry.At:O}|{entry.Message}";

            if (!_seenEvents.Add(key)) continue;

            if (before is null) continue;

            if (!entry.Message.StartsWith(ForwardPrefix, StringComparison.Ordinal)) continue;

            string peer = entry.Message[ForwardPrefix.Length..].Split(':', 2)[0].Trim();

            Add(found, settings, new Notice(NoticeKind.Forward, peer, entry.Message, now));
        }

        _shown.Keys
            .Where(k => now - _shown[k] > TimeSpan.FromMinutes(10))
            .ToList()
            .ForEach(k => _shown.Remove(k));

        return found;
    }

    private void Add(List<Notice> found, NoticeSettings settings, Notice notice)
    {
        if (!settings.IsOn(notice.Kind)) return;

        string key = Key(notice);

        if (_shown.TryGetValue(key, out var when)
            && (notice.At - when).TotalSeconds < RepeatSeconds)
            return;

        _shown[key] = notice.At;
        found.Add(notice);
    }

    private static string Key(Notice notice) => $"{notice.Kind}|{notice.Subject}";
}
