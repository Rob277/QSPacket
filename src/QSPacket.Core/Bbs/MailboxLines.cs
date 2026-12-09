namespace QSPacket.Core.Bbs;

/// <summary>
/// The mail one station has, as lines for the one-station view.
/// <para>
/// Read-only by construction: the panel that shows these lines must not mark a
/// message read or move it, because looking a station up is not the same as
/// handling its traffic. The line format is the mailbox's own summary, so the
/// panel and the mailbox do not describe the same message two ways.
/// </para>
/// </summary>
public static class MailboxLines
{
    /// <summary>How many lines the panel shows before it says how many are left.</summary>
    public const int MaxLines = 50;

    /// <summary>
    /// Every message to or from a call, newest first. Matches the bare call, so
    /// W1ABC-7 finds mail to W1ABC, and checks the copy recipients as well.
    /// </summary>
    public static IReadOnlyList<string> ForCall(IEnumerable<BbsMessage> messages, string call)
    {
        string bare = Bare(call);
        if (bare.Length == 0) return [];

        var found = messages
            .Where(m => Same(m.From, bare)
                || m.To.Any(t => Same(t, bare))
                || m.Cc.Any(c => Same(c, bare)))
            .OrderByDescending(m => m.StoredAt)
            .ThenByDescending(m => m.Number)
            .ToList();

        var lines = found
            .Take(MaxLines)
            .Select(m => $"{(HasBeenReadBy(m) ? "R" : " ")} {m.Number}  {m.From,-10} " +
                         $"{string.Join(",", m.To),-12} {m.Subject}")
            .ToList();

        if (found.Count > MaxLines)
            lines.Add($"and {found.Count - MaxLines} more in the mailbox.");

        return lines;
    }

    // The panel lists mail, it never reads it, so the flag is only reported.
    private static bool HasBeenReadBy(BbsMessage message) =>
        message.ReadBy.Count > 0;

    private static string Bare(string call)
    {
        string trimmed = (call ?? "").Trim().ToUpperInvariant();
        int dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed[..dash] : trimmed;
    }

    private static bool Same(string? a, string b)
    {
        if (string.IsNullOrWhiteSpace(a)) return false;

        int dash = a.IndexOf('-');
        string bare = dash > 0 ? a[..dash] : a;
        return string.Equals(bare.Trim(), b, StringComparison.OrdinalIgnoreCase);
    }
}
