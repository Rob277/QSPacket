namespace QSPacket.Core.Bbs;

/// <summary>
/// What the directory shows about one caller, in words a sysop can read.
/// <para>
/// Kept apart from the record on disk so a view never formats a date itself and
/// every window says "not known" the same way when the store has no answer.
/// </para>
/// </summary>
public sealed record DirectoryEntry(
    string Call,
    string Name,
    string Qth,
    string HomeBbs,
    string Note,
    bool Blocked,
    string BlockReason,
    string FirstSeen,
    string LastSeen,
    string Visits,
    string Sending,
    string Holding,
    string Search,
    string SentToday = "");

/// <summary>
/// Search, wording and the rules behind the user directory.
/// <para>
/// The limits here are the same ones the BBS enforces at the door. They live in
/// Core so a test can prove the promise: a blocked station is refused, a daily
/// limit is a daily limit, and a mailbox limit counts what is actually held.
/// </para>
/// </summary>
public static class UserDirectory
{
    /// <summary>Longest note the directory keeps, so one paste cannot fill the file.</summary>
    public const int NoteLimit = 200;

    /// <summary>Highest daily message limit a sysop may set.</summary>
    public const int MaxPerDay = 999;

    /// <summary>Highest held-message limit a sysop may set.</summary>
    public const int MaxHeldLimit = 999;

    /// <summary>What the directory says when the store has no date for a caller.</summary>
    public const string Unknown = "not known";

    /// <summary>
    /// Records that match the search. A blank search matches everything. The
    /// note is searched as well as the call sign, because a sysop looks for
    /// "the club station" as often as for GB7ABC.
    /// </summary>
    public static IReadOnlyList<BbsUserRecord> Search(IEnumerable<BbsUserRecord> records, string? query)
    {
        string text = (query ?? "").Trim();

        IEnumerable<BbsUserRecord> hit = records;

        if (text.Length > 0)
        {
            hit = hit.Where(r =>
                r.Call.Contains(text, StringComparison.OrdinalIgnoreCase)
                || r.Note.Contains(text, StringComparison.OrdinalIgnoreCase));
        }

        return [.. hit.OrderBy(r => r.Call, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>One record, ready for the list and the detail panel.</summary>
    public static DirectoryEntry Describe(BbsUserRecord record) =>
        new(
            record.Call,
            record.Name.Length > 0 ? record.Name : Unknown,
            record.Qth.Length > 0 ? record.Qth : Unknown,
            record.HomeBbs.Length > 0 ? record.HomeBbs : "stays here",
            record.Note,
            record.Blocked,
            record.Blocked ? (record.BlockReason.Length > 0 ? record.BlockReason : "no reason given") : "",
            Date(record.FirstSeen),
            Date(record.LastSeen),
            record.Visits.ToString(System.Globalization.CultureInfo.InvariantCulture),
            record.MessagesPerDay > 0 ? $"{record.MessagesPerDay} a day" : "no limit",
            record.MaxHeld > 0 ? $"{record.MaxHeld} held" : "no limit",
            record.Call + " " + record.Note,
            record.DayCount > 0 ? $"{record.DayCount} sent today" : "none sent yet");

    /// <summary>
    /// A date the store actually knows. A record written before the date was
    /// kept has the framework's default, which is not a date: do not print it
    /// as one, because a sysop would believe it.
    /// </summary>
    private static string Date(DateTimeOffset value) =>
        value == default ? Unknown : value.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    /// <summary>
    /// Checks an edit before it reaches the store. Returns the sentence to show
    /// under the field, or null when the value is usable.
    /// </summary>
    public static string? CheckCall(string? call)
    {
        string text = (call ?? "").Trim();

        if (text.Length == 0) return "A call sign is needed.";

        foreach (char c in text)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '/')
                return "A call sign holds letters, digits, '-' and '/' only.";
        }

        return null;
    }

    /// <summary>Checks a daily or held limit, with the name the sysop typed.</summary>
    public static string? CheckLimit(string field, int value, int maximum) =>
        value < 0 ? $"{field} cannot be negative."
        : value > maximum ? $"{field} cannot be more than {maximum}."
        : null;

    /// <summary>The note as the store keeps it: ASCII and capped, not silently longer.</summary>
    public static string CleanNote(string? note)
    {
        string text = new((note ?? "").Replace("\r\n", "\n").Where(c => c < 128).ToArray());
        return text.Length <= NoteLimit ? text.Trim() : text.Trim()[..NoteLimit];
    }

    /// <summary>
    /// The line a blocked caller sees. It names the board and says the block is
    /// a sysop decision, so the station knows it is not a fault at its end.
    /// </summary>
    public static string Refusal(string boardCall, BbsUserRecord record)
    {
        string why = record.BlockReason.Length > 0 ? " (" + record.BlockReason + ")" : "";
        return $"{boardCall} refuses this call sign{why}. Ask the sysop to lift the block.";
    }

    /// <summary>
    /// True when this caller must be sent away. A sysop is never blocked out of
    /// the board the sysop is running, whatever an old record says.
    /// </summary>
    public static bool IsRefused(BbsUserRecord? record, bool isSysop) =>
        record is { Blocked: true } && !isSysop;

    /// <summary>
    /// Counts one message against today's limit. Returns false and a sentence
    /// when the caller has had its day. The counter rolls over at UTC midnight,
    /// because a limit that drifts with the caller's clock is not a limit.
    /// </summary>
    public static bool TryCountSend(BbsUserRecord? record, DateTimeOffset now, out string? refusal)
    {
        refusal = null;

        if (record is null || record.MessagesPerDay <= 0) return true;

        string day = now.UtcDateTime.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

        if (record.DayKey != day)
        {
            record.DayKey = day;
            record.DayCount = 0;
        }

        if (record.DayCount >= record.MessagesPerDay)
        {
            refusal = $"This call sign may send {record.MessagesPerDay} message(s) a day, and today's are used. Try again tomorrow.";
            return false;
        }

        record.DayCount++;
        return true;
    }

    /// <summary>
    /// True when the recipient has no room for one more. Counted from what the
    /// store holds, not from a counter, so a deletion frees the room at once.
    /// </summary>
    public static bool HasRoom(BbsUserRecord? recipient, int held) =>
        recipient is null || recipient.MaxHeld <= 0 || held < recipient.MaxHeld;

    /// <summary>What the caller is told when the recipient's shelf is full.</summary>
    public static string Full(string call, int limit) =>
        $"The mailbox for {call} already holds its limit of {limit} message(s). Try later, when the station has collected its mail.";
}
