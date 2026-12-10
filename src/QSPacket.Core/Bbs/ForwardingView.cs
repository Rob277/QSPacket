using System.Globalization;
using QSPacket.Core.Node;

namespace QSPacket.Core.Bbs;

/// <summary>One message waiting for a peer, as the forwarding view lists it.</summary>
public sealed record ForwardMessageSnapshot(
    int Number,
    string From,
    string To,
    int Size,
    DateTimeOffset StoredAt,
    int Priority = 0);

/// <summary>
/// What a peer's queue looks like right now.
/// <para>
/// The caller supplies this from the state it has: the message store, the
/// configured peers, the session tabs it can see and the node's own counters.
/// Nothing here reads a radio, a clock or a file.
/// </para>
/// </summary>
public sealed record ForwardPeerSnapshot(
    string Callsign,
    int PortNum,
    IReadOnlyList<ForwardMessageSnapshot> Messages,
    bool SessionOpen,
    bool RetryLimitReached = false,
    bool Held = false,
    bool OutsideWindow = false);

/// <summary>
/// One forwarding attempt, taken from the node's runtime events.
/// <para>
/// The node logs a line for every run: the counts when it worked, the reason
/// when it did not. Reading those lines back is honest — an attempt counter
/// kept only in the window would start at zero every time it opened.
/// </para>
/// </summary>
public sealed record ForwardAttempt(string Peer, DateTimeOffset At, int Sent, int Received, string? Error);

/// <summary>One peer block, ready to draw.</summary>
public sealed record ForwardingPeer(
    string Callsign,
    int Port,
    string PortText,
    IReadOnlyList<ForwardMessageRow> Messages,
    string NextAttempt,
    string WaitReason,
    string RetryText,
    string CountsText,
    string TranscriptEmpty,
    IReadOnlyList<RuntimeEvent> Transcript,
    bool Stuck,
    bool Held = false,
    string StateBadge = "",
    string StateBrush = "",
    bool OutsideWindow = false)
{
    /// <summary>What the one hold button says for this peer.</summary>
    public string HoldLabel => Held ? "Release" : "Hold";
}

/// <summary>One message line.</summary>
public sealed record ForwardMessageRow(int Number, string Text);

/// <summary>The line above the peer blocks.</summary>
public sealed record ForwardingSummary(string Line, string SecondLine, int WaitingPeers, int Pending, int Stuck);

/// <summary>The whole view.</summary>
public sealed record ForwardingReport(ForwardingSummary Summary, IReadOnlyList<ForwardingPeer> Peers);

/// <summary>
/// Turns the node's forwarding state into the words and the order a sysop reads.
/// <para>
/// The question this answers is "why is this mail not moving?". Three answers
/// are visible here: the schedule is off, a session is already open to that
/// peer, or the last try failed. A fourth, a retry limit that has been reached,
/// is passed in when the node learns to keep one; until then the node reports
/// false and the view says nothing about it, rather than inventing a limit.
/// </para>
/// </summary>
public static class ForwardingView
{
    public const string NoPeers = "No forwarding peer is configured.";
    public const string NothingWaiting = "Nothing waits for forwarding.";
    public const string ForwardingOffReason = "Forwarding is off; nothing is scheduled.";
    public const string LogEmpty = "No forwarding line for this peer is in the retained log.";

    /// <summary>How many transcript lines one peer may hold.</summary>
    public const int TranscriptLimit = 200;

    public static ForwardingReport Build(
        IReadOnlyList<ForwardPeerSnapshot> peers,
        IReadOnlyList<ForwardAttempt> attempts,
        IReadOnlyList<RuntimeEvent> events,
        TimeSpan? interval,
        DateTimeOffset now,
        int transcriptLimit = TranscriptLimit)
    {
        ArgumentNullException.ThrowIfNull(peers);
        ArgumentNullException.ThrowIfNull(attempts);
        ArgumentNullException.ThrowIfNull(events);
        if (transcriptLimit < 0) throw new ArgumentOutOfRangeException(nameof(transcriptLimit));

        var blocks = new List<ForwardingPeer>(peers.Count);
        var due = new Dictionary<string, DateTimeOffset?>(StringComparer.OrdinalIgnoreCase);

        foreach (var peer in peers.OrderBy(p => p.Callsign, StringComparer.OrdinalIgnoreCase))
        {
            var mine = attempts
                .Where(a => string.Equals(a.Peer, peer.Callsign, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.At)
                .ToArray();

            ForwardAttempt? last = mine.LastOrDefault();
            ForwardAttempt? lastFailure = mine.LastOrDefault(a => a.Error is { Length: > 0 });

            var rows = peer.Messages
                .OrderByDescending(m => m.Priority)
                .ThenBy(m => m.StoredAt)
                .Select(m => new ForwardMessageRow(m.Number, MessageLine(m, now)))
                .ToArray();

            var transcript = events
                .Where(e => e.Message.Contains(peer.Callsign, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.At)
                .Take(transcriptLimit)
                .ToArray();

            due[peer.Callsign] = interval is { } every && last is not null ? last.At + every : null;

            blocks.Add(new ForwardingPeer(
                peer.Callsign,
                peer.PortNum,
                peer.PortNum > 0 ? $"port {peer.PortNum}" : "any usable port",
                rows,
                NextAttemptText(last, interval, now),
                WaitReason(peer, interval, lastFailure),
                RetryText(mine.Length, lastFailure, peer.RetryLimitReached),
                $"log: {mine.Sum(a => a.Sent)} sent, {mine.Sum(a => a.Received)} received",
                LogEmpty,
                transcript,
                peer.RetryLimitReached,
                peer.Held,
                Badge(peer, lastFailure),
                BadgeBrush(peer, lastFailure),
                peer.OutsideWindow));
        }

        return new ForwardingReport(Summary(blocks, peers, due, interval), blocks);
    }

    /// <summary>
    /// The one-word state of a peer, in the order that matters: a hold is a
    /// decision, a spent retry limit is a stop, a failure is a set-back.
    /// </summary>
    public static string Badge(ForwardPeerSnapshot peer, ForwardAttempt? lastFailure) =>
        peer.Held ? "Held"
        : peer.RetryLimitReached ? "Out of tries"
        : lastFailure is { Error: { Length: > 0 } } ? "Backing off"
        : peer.OutsideWindow ? "Outside window"
        : "Waiting";

    /// <summary>The colour key for the badge. The word is the first signal.</summary>
    public static string BadgeBrush(ForwardPeerSnapshot peer, ForwardAttempt? lastFailure) =>
        peer.Held ? "WarnBrush"
        : peer.RetryLimitReached ? "DownBrush"
        : lastFailure is { Error: { Length: > 0 } } ? "WarnBrush"
        : peer.OutsideWindow ? "MutedBrush"
        : "UpBrush";

    private static string MessageLine(ForwardMessageSnapshot message, DateTimeOffset now) =>
        $"#{message.Number} {message.From} to {message.To}, {Size(message.Size)}, {Age(now - message.StoredAt)}" +
        (message.Priority > 0 ? $", priority {message.Priority}" : "");

    /// <summary>A size a person reads, not a byte count with no unit.</summary>
    public static string Size(int bytes) => bytes switch
    {
        < 0 => "unknown size",
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.#} KB"),
        _ => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
    };

    /// <summary>How long a message has waited, in one short phrase.</summary>
    public static string Age(TimeSpan age)
    {
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        if (age < TimeSpan.FromMinutes(1)) return "under a minute";
        if (age < TimeSpan.FromHours(1)) return $"{(int)age.TotalMinutes} min";
        if (age < TimeSpan.FromDays(1)) return $"{(int)age.TotalHours} h";
        if (age < TimeSpan.FromDays(2)) return "1 day";
        return $"{(int)age.TotalDays} days";
    }

    private static string NextAttemptText(ForwardAttempt? last, TimeSpan? interval, DateTimeOffset now)
    {
        if (interval is not { } every) return "not scheduled";

        if (last is null) return $"at the next cycle (every {Minutes(every)})";

        DateTimeOffset due = last.At + every;

        if (due <= now) return "due now";

        TimeSpan wait = due - now;

        // Kept in the offset of `now`: the window passes its own clock, so the
        // time reads in the sysop's zone, and a test with a fixed offset is not
        // tied to the machine's zone.
        return $"in {Age(wait)} (at {due.ToString("HH:mm", CultureInfo.InvariantCulture)})";
    }

    private static string Minutes(TimeSpan interval) =>
        string.Create(CultureInfo.InvariantCulture, $"{interval.TotalMinutes:0.#} min");

    /// <summary>
    /// Why the mail is not moving, in the order a sysop should look at it: a
    /// limit that stops everything outranks a schedule that was never set; a
    /// schedule that was never set outranks a single failed try.
    /// </summary>
    public static string WaitReason(ForwardPeerSnapshot peer, TimeSpan? interval, ForwardAttempt? lastFailure)
    {
        if (peer.RetryLimitReached)
            return "No more tries: the retry limit is reached. Clear it or try by hand.";

        if (interval is null) return ForwardingOffReason;

        if (peer.Messages.Count == 0) return "Nothing waits for this peer.";

        if (peer.SessionOpen) return "A session with this peer is open; the next try waits for it to end.";

        if (lastFailure?.Error is { Length: > 0 } error)
            return $"The last try failed ({error}); the next cycle tries again.";

        return "Waiting for the next cycle.";
    }

    private static string RetryText(int attempts, ForwardAttempt? lastFailure, bool stuck)
    {
        string count = attempts switch
        {
            0 => "no attempt in the retained log",
            1 => "1 attempt in the retained log",
            _ => $"{attempts} attempts in the retained log",
        };

        if (lastFailure is null) return count;
        if (stuck) return $"{count}; the retry limit is reached";

        return $"{count}; last error at {lastFailure.At.ToString("HH:mm", CultureInfo.InvariantCulture)}: {lastFailure.Error}";
    }

    private static ForwardingSummary Summary(
        IReadOnlyList<ForwardingPeer> blocks,
        IReadOnlyList<ForwardPeerSnapshot> peers,
        IReadOnlyDictionary<string, DateTimeOffset?> due,
        TimeSpan? interval)
    {
        if (peers.Count == 0) return new ForwardingSummary(NoPeers, "", 0, 0, 0);

        int pending = blocks.Sum(b => b.Messages.Count);
        int waiting = blocks.Count(b => b.Messages.Count > 0);
        int stuck = blocks.Count(b => b.Stuck);

        if (pending == 0)
        {
            return new ForwardingSummary(
                NothingWaiting,
                interval is null ? ForwardingOffReason : $"Forwarding runs every {Minutes(interval.Value)}.",
                0, 0, stuck);
        }

        // The next try is the earliest due among the peers that actually hold
        // mail; a peer with an empty queue is not a reason to look at the clock.
        // A peer that has never been tried is ahead of one with a known time,
        // because it will go on the next cycle.
        var next = blocks
            .Where(b => b.Messages.Count > 0)
            .OrderBy(b =>
            {
                if (interval is null) return DateTimeOffset.MaxValue;
                if (b.WaitReason == ForwardingOffReason || b.WaitReason.StartsWith("No more tries", StringComparison.Ordinal))
                    return DateTimeOffset.MaxValue;
                return due.TryGetValue(b.Callsign, out var at) && at is { } whenDue
                    ? whenDue
                    : DateTimeOffset.MinValue;
            })
            .ThenBy(b => b.Callsign, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();

        string line = $"{waiting} {(waiting == 1 ? "peer" : "peers")} waiting, " +
                      $"{pending} {(pending == 1 ? "message" : "messages")}" +
                      (stuck > 0 ? $", {stuck} at the retry limit" : "");

        string second = interval is null
            ? ForwardingOffReason
            : $"Forwarding runs every {Minutes(interval.Value)}" +
              (next is null ? "." : $"; {next.Callsign} is next, {next.NextAttempt}.");

        return new ForwardingSummary(line, second, waiting, pending, stuck);
    }

    /// <summary>
    /// Reads the node's own forwarding lines back into attempts. Only the two
    /// sentences the node writes are understood; a line it cannot read is left
    /// alone, so a format change hides counts instead of inventing them.
    /// </summary>
    public static IReadOnlyList<ForwardAttempt> AttemptsFrom(IEnumerable<RuntimeEvent> events)
    {
        ArgumentNullException.ThrowIfNull(events);

        var attempts = new List<ForwardAttempt>();

        foreach (var entry in events)
        {
            if (TryReadAttempt(entry, out var attempt)) attempts.Add(attempt);
        }

        return attempts;
    }

    private static bool TryReadAttempt(RuntimeEvent entry, out ForwardAttempt attempt)
    {
        attempt = null!;

        const string ok = "Forward to ";
        const string failed = " failed: ";
        const string sent = " sent, ";
        const string received = " received";

        int at = entry.Message.IndexOf(ok, StringComparison.Ordinal);
        if (at < 0) return false;

        string rest = entry.Message[(at + ok.Length)..];

        // "Forward to GB7ABC failed: no route" has its colon after the word
        // failed, so the failure form is read before the general split; taking
        // the first colon would make the peer name "GB7ABC failed".
        int failedAt = rest.IndexOf(failed, StringComparison.OrdinalIgnoreCase);
        if (failedAt > 0)
        {
            string failedPeer = rest[..failedAt].Trim();
            if (failedPeer.Length == 0) return false;

            attempt = new ForwardAttempt(failedPeer, entry.At, 0, 0, rest[(failedAt + failed.Length)..].Trim());
            return true;
        }

        int colon = rest.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0) return false;

        string peer = rest[..colon].Trim();
        if (peer.Length == 0) return false;

        string tail = rest[(colon + 1)..].Trim();

        int sentAt = tail.IndexOf(sent, StringComparison.OrdinalIgnoreCase);
        int receivedAt = tail.IndexOf(received, StringComparison.OrdinalIgnoreCase);

        if (sentAt <= 0 || receivedAt <= sentAt) return false;

        if (!int.TryParse(tail[..sentAt].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int sentCount))
            return false;

        if (!int.TryParse(tail[(sentAt + sent.Length)..receivedAt].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int receivedCount))
            return false;

        attempt = new ForwardAttempt(peer, entry.At, sentCount, receivedCount, null);
        return true;
    }
}
