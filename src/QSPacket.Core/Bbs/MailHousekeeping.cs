using Packet.Fbb;

namespace QSPacket.Core.Bbs;

/// <summary>Why a message was left alone by an expiry run.</summary>
public enum SpareReason
{
    /// <summary>The peer that holds it is held, so the message still has work.</summary>
    Held,

    /// <summary>
    /// Nobody can say which peer this mail belongs to. Spared, because an
    /// unknown peer may be a held one and a delete cannot be undone.
    /// </summary>
    PeerUnknown,

    /// <summary>Personal mail that nobody has read yet.</summary>
    UnreadPersonal,

    /// <summary>Forwarding has not finished with it.</summary>
    ForwardingPending,

    /// <summary>Younger than the cutoff.</summary>
    NotOldEnough,
}

/// <summary>
/// What an expiry run would remove, and what it would keep.
/// <para>
/// The plan is built first and acted on second, on purpose. Deleting mail is
/// the one thing in this program that cannot be undone, so a sysop sees the
/// numbers before a single message goes.
/// </para>
/// </summary>
public sealed record ExpiryPlan(
    bool IsOff,
    IReadOnlyList<BbsMessage> Expire,
    IReadOnlyList<(BbsMessage Message, SpareReason Reason)> Spared)
{
    /// <summary>How many messages of each kind would go, by area or "personal".</summary>
    public IReadOnlyDictionary<string, int> ByGroup()
    {
        var groups = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var message in Expire)
        {
            string key = GroupOf(message);
            groups[key] = groups.GetValueOrDefault(key) + 1;
        }

        return groups;
    }

    public int SparedCount(SpareReason reason) => Spared.Count(s => s.Reason == reason);

    /// <summary>The sentence the window shows above the Delete button.</summary>
    public string Summary
    {
        get
        {
            if (IsOff) return "Expiry is off. Nothing is removed until you set a number of days.";

            if (Expire.Count == 0)
            {
                return Spared.Count == 0
                    ? "The mailbox is empty."
                    : $"Nothing would go. {Spared.Count} message(s) are kept: {SparedBreakdown()}.";
            }

            var groups = ByGroup();
            string where = groups.Count == 1
                ? $"{groups.First().Value} in {groups.First().Key}"
                : $"{Expire.Count} in {groups.Count} areas";

            return Spared.Count == 0
                ? $"{where} would go."
                : $"{where} would go. {Spared.Count} kept: {SparedBreakdown()}.";
        }
    }

    /// <summary>
    /// The question asked before the delete. It names the number, because a
    /// dialogue that says "these messages" cannot be checked against anything.
    /// </summary>
    public string ConfirmQuestion =>
        Expire.Count == 1
            ? "Delete 1 message? This cannot be undone."
            : $"Delete {Expire.Count} messages? This cannot be undone.";

    private string SparedBreakdown()
    {
        var parts = new List<string>();

        void Add(SpareReason reason, string word)
        {
            int count = SparedCount(reason);
            if (count > 0) parts.Add($"{count} {word}");
        }

        Add(SpareReason.PeerUnknown, "with no peer to tell");
        Add(SpareReason.UnreadPersonal, "unread");
        Add(SpareReason.ForwardingPending, "waiting to be forwarded");
        Add(SpareReason.Held, "held");
        Add(SpareReason.NotOldEnough, "not old enough");

        return string.Join(", ", parts);
    }

    public static string GroupOf(BbsMessage message) =>
        message.Type == B2MessageType.Bulletin && message.Area.Length > 0
            ? message.Area.ToUpperInvariant()
            : "personal";
}

/// <summary>
/// Message expiry: what goes, what stays, and why.
/// <para>
/// The rule order matters and is deliberate. Held mail outranks everything,
/// because a sysop who held a peer meant it. Unread personal mail is never
/// deleted: the person it is for may not have dialled in yet. Mail that
/// forwarding has not finished with is never deleted, because the node still
/// owes it to a peer. Only then does age decide.
/// </para>
/// </summary>
public static class MailHousekeeping
{
    public const int MaxDays = 3650;

    /// <param name="isHeld">Whether the message's peer is held; null means none is.</param>
    /// <param name="isPeerUnknown">
    /// Whether nobody can name the message's peer. Such mail is spared, because
    /// it may be waiting on a held peer and a delete cannot be undone.
    /// </param>
    /// <param name="isOwed">
    /// Whether forwarding still owes this message to a peer. When omitted the
    /// legacy <see cref="BbsMessage.Forwarded"/> flag decides, which is what a
    /// caller with no peer list must keep doing. A caller that can ask the send
    /// queue supplies this instead: the queue's answer is the true one, because
    /// it is per peer and a message sent to one peer can still be owed to a
    /// second.
    /// </param>
    public static ExpiryPlan Plan(
        IEnumerable<BbsMessage> messages,
        DateTimeOffset now,
        int days,
        Func<BbsMessage, bool>? isHeld = null,
        Func<BbsMessage, bool>? isPeerUnknown = null,
        Func<BbsMessage, bool>? isOwed = null) =>
        Plan(messages, now, _ => days, isHeld, isPeerUnknown, isOwed);

    /// <summary>
    /// The same plan with a different number of days per message, so a bulletin
    /// area with its own number is judged by it and everything else by the
    /// node-wide one.
    /// </summary>
    public static ExpiryPlan Plan(
        IEnumerable<BbsMessage> messages,
        DateTimeOffset now,
        Func<BbsMessage, int> daysFor,
        Func<BbsMessage, bool>? isHeld = null,
        Func<BbsMessage, bool>? isPeerUnknown = null,
        Func<BbsMessage, bool>? isOwed = null)
    {
        var live = messages.Where(m => !m.Killed).ToList();

        // Off means off: if no message is due for a cutoff, nothing is planned.
        if (live.All(m => daysFor(m) <= 0))
            return new ExpiryPlan(true, [], live.Select(m => (m, SpareReason.NotOldEnough)).ToList());

        var expire = new List<BbsMessage>();
        var spared = new List<(BbsMessage, SpareReason)>();

        foreach (var message in live)
        {
            if (isPeerUnknown?.Invoke(message) == true)
            {
                spared.Add((message, SpareReason.PeerUnknown));
                continue;
            }

            if (isHeld?.Invoke(message) == true)
            {
                spared.Add((message, SpareReason.Held));
                continue;
            }

            if (message.Type != B2MessageType.Bulletin && message.ReadBy.Count == 0)
            {
                spared.Add((message, SpareReason.UnreadPersonal));
                continue;
            }

            // Still owed to somebody? Ask the send queue when there is one:
            // its answer is per peer, so mail sent to one peer and still owed
            // to another is spared. Without a queue, the legacy flag stands in.
            if (isOwed?.Invoke(message) ?? !message.Forwarded)
            {
                spared.Add((message, SpareReason.ForwardingPending));
                continue;
            }

            int days = daysFor(message);
            if (days <= 0 || message.StoredAt >= now.AddDays(-days))
            {
                spared.Add((message, SpareReason.NotOldEnough));
                continue;
            }

            expire.Add(message);
        }

        return new ExpiryPlan(false, expire, spared);
    }

    /// <summary>Days for one area, with the node-wide number as the fallback.</summary>
    public static int DaysFor(string area, int defaultDays, IReadOnlyDictionary<string, int> areaDays) =>
        area.Length > 0 && areaDays.TryGetValue(area, out int days) && days > 0 ? days : defaultDays;

    /// <summary>
    /// Checks a days value. Zero is allowed and means off; anything negative or
    /// absurd is refused with a sentence rather than quietly corrected.
    /// </summary>
    public static (bool Ok, string? Error) ValidateDays(int days) =>
        days switch
        {
            < 0 => (false, "Days cannot be negative. Use 0 for off."),
            > MaxDays => (false, $"Days must be {MaxDays} or less."),
            _ => (true, null),
        };

    /// <summary>An area name is what a bulletin is addressed to, so keep it plain ASCII.</summary>
    public static (bool Ok, string? Error) ValidateAreaName(string area)
    {
        string trimmed = area.Trim();

        if (trimmed.Length == 0) return (false, "An area needs a name.");
        if (trimmed.Length > 24) return (false, "An area name is 24 characters or fewer.");
        if (!trimmed.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            return (false, "An area name uses letters, digits, '-' and '_' only.");

        return (true, null);
    }
}
