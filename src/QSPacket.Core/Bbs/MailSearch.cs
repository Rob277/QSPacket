namespace QSPacket.Core.Bbs;

/// <summary>
/// What a sysop typed into the mailbox search boxes.
/// <para>
/// Three separate boxes rather than one, because they answer different
/// questions: "who is this from", "what is it about", and "where is that
/// sentence I half remember". The parts combine, so a call plus a word is
/// narrower than either alone.
/// </para>
/// </summary>
public sealed record MailQuery
{
    /// <summary>Matches the sender, any recipient or any copy recipient.</summary>
    public string Call { get; init; } = "";

    public string Subject { get; init; } = "";

    /// <summary>Matches the message text.</summary>
    public string Text { get; init; } = "";

    /// <summary>Matches the call signs, the subject or the text, whichever has it.</summary>
    public string Any { get; init; } = "";

    public bool IsEmpty =>
        Call.Trim().Length == 0 && Subject.Trim().Length == 0 &&
        Text.Trim().Length == 0 && Any.Trim().Length == 0;
}

/// <summary>
/// The mailbox search rules, kept apart from the window so they can be tested
/// without one.
/// </summary>
public static class MailSearch
{
    public static bool Matches(BbsMessage message, MailQuery query)
    {
        if (query.IsEmpty) return true;

        string call = query.Call.Trim();
        if (call.Length > 0 && !message.Involves(call)) return false;

        string subject = query.Subject.Trim();
        if (subject.Length > 0 && !Contains(message.Subject, subject)) return false;

        string text = query.Text.Trim();
        if (text.Length > 0 && !Contains(message.Body, text)) return false;

        string any = query.Any.Trim();
        if (any.Length > 0 &&
            !message.Involves(any) &&
            !Contains(message.Subject, any) &&
            !Contains(message.Body, any))
        {
            return false;
        }

        return true;
    }

    /// <summary>
    /// "showing 12 of 340", the same wording the tables and the trace use, so a
    /// hidden row is never a surprise.
    /// </summary>
    public static string CountLine(int shown, int total) =>
        total == 0 ? "no messages"
        : shown == total ? $"{total} message(s)"
        : $"showing {shown} of {total}";

    /// <summary>
    /// What an empty list says. A blank panel looks like a broken window; a
    /// sentence says which of the two it is.
    /// </summary>
    public static string EmptySentence(MailQuery query, string boardCall) =>
        query.IsEmpty
            ? $"No messages held at {boardCall}."
            : "No message matches that search.";

    private static bool Contains(string haystack, string needle) =>
        haystack.Contains(needle, StringComparison.OrdinalIgnoreCase);
}
