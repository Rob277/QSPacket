namespace QSPacket.Core.Bbs;

/// <summary>
/// The names a station may read on air.
/// <para>
/// Deliberately narrow. A caller can see who has agreed to be seen, where their
/// mail goes and roughly when they last called; nothing else. The note, the
/// limits, the block and the password hash stay on this side of the link, and a
/// sysop turns listing on one user at a time, because a directory that fills
/// itself puts people on the air who never agreed to it.
/// </para>
/// </summary>
public static class WhitePages
{
    /// <summary>Entries a page. Small, because a 1200 baud caller reads slowly.</summary>
    public const int PageSize = 12;

    /// <summary>Longest name shown. A pasted paragraph must not flood a page.</summary>
    public const int NameLimit = 24;

    /// <summary>Longest home BBS shown.</summary>
    public const int HomeLimit = 12;

    /// <summary>The same answer for a call that is unknown and for one that is hidden.</summary>
    public const string NotListed = "Not listed.";

    /// <summary>One line a caller sees. Only these four facts, ever.</summary>
    public sealed record Entry(string Call, string Name, string HomeBbs, string LastSeen);

    /// <summary>
    /// The entries a caller may see: listed, not blocked, in call order.
    /// <para>
    /// Blocked comes after listed on purpose: a sysop who blocks a station wants
    /// it gone from the air at once, and should not have to remember to clear a
    /// second tick.
    /// </para>
    /// </summary>
    public static IReadOnlyList<Entry> Entries(IEnumerable<BbsUserRecord> users) =>
    [
        .. users
            .Where(u => u.Listed && !u.Blocked && !string.IsNullOrWhiteSpace(u.Call))
            .OrderBy(u => u.Call, StringComparer.OrdinalIgnoreCase)
            .Select(u => new Entry(
                u.Call.ToUpperInvariant(),
                Clip(u.Name, NameLimit),
                Clip(u.HomeBbs, HomeLimit),
                Seen(u.LastSeen))),
    ];

    /// <summary>Pages in a list, at least one, so "page 1 of 1" is never "of 0".</summary>
    public static int PageCount(int entries) =>
        entries <= 0 ? 1 : (entries + PageSize - 1) / PageSize;

    /// <summary>
    /// One page of lines, with a header and a footer that says where the caller is
    /// and what to type next, so nobody is left guessing in a bare prompt.
    /// </summary>
    public static IReadOnlyList<string> Page(IReadOnlyList<Entry> entries, int page)
    {
        List<string> lines = [];

        if (entries.Count == 0)
        {
            lines.Add("The White Pages are empty.");
            return lines;
        }

        int pages = PageCount(entries.Count);
        int wanted = Math.Clamp(page, 1, pages);
        int skip = (wanted - 1) * PageSize;

        lines.Add($"White Pages: {entries.Count} listed, page {wanted} of {pages}.");

        foreach (Entry entry in entries.Skip(skip).Take(PageSize))
        {
            string name = entry.Name.Length > 0 ? " " + entry.Name : "";
            string home = entry.HomeBbs.Length > 0 ? "  home " + entry.HomeBbs : "";
            lines.Add($"{entry.Call}{name}{home}  seen {entry.LastSeen}");
        }

        lines.Add(wanted < pages
            ? $"WP {wanted + 1} for the next page."
            : "That is the last page.");

        return lines;
    }

    /// <summary>
    /// One call's line, or the same "Not listed" for a call that is unknown as for
    /// one the sysop has kept private: the answer must not tell a caller who
    /// exists.
    /// </summary>
    public static IReadOnlyList<string> Lookup(IReadOnlyList<Entry> entries, string call)
    {
        string wanted = (call ?? "").Trim().ToUpperInvariant();

        if (wanted.Length == 0) return [NotListed];

        Entry? exact = entries.FirstOrDefault(e =>
            string.Equals(e.Call, wanted, StringComparison.OrdinalIgnoreCase));

        if (exact is not null) return [Line(exact)];

        // A caller types the call, not the SSID they dialled: a single match on the
        // base call is the answer they meant. Two stations on one base call is
        // ambiguous, so the caller is asked to say which.
        string baseCall = Bare(wanted);
        List<Entry> sameBase =
        [
            .. entries.Where(e => string.Equals(Bare(e.Call), baseCall, StringComparison.OrdinalIgnoreCase)),
        ];

        return sameBase.Count switch
        {
            1 => [Line(sameBase[0])],
            > 1 => [.. sameBase.Select(Line)],
            _ => [NotListed],
        };
    }

    /// <summary>A call with any SSID removed.</summary>
    public static string Bare(string call)
    {
        int dash = call.IndexOf('-', StringComparison.Ordinal);
        return dash < 0 ? call : call[..dash];
    }

    private static string Line(Entry entry)
    {
        string name = entry.Name.Length > 0 ? " " + entry.Name : "";
        string home = entry.HomeBbs.Length > 0 ? "  home " + entry.HomeBbs : "";
        return $"{entry.Call}{name}{home}  seen {entry.LastSeen}";
    }

    /// <summary>Month and year, because a day and a time are nobody's business.</summary>
    private static string Seen(DateTimeOffset when) => when.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    private static string Clip(string value, int limit)
    {
        string text = (value ?? "").Trim().Replace('\r', ' ').Replace('\n', ' ');
        return text.Length <= limit ? text : text[..limit];
    }
}
