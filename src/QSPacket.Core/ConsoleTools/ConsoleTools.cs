using System.Text.RegularExpressions;

namespace QSPacket.Core.ConsoleTools;

/// <summary>
/// Searching the command history by text, not only by up and down.
/// <para>
/// Newest first, because the command a sysop wants is nearly always one they
/// used recently. The order comes from the list the window already keeps, so
/// pressing Up on an idle console behaves exactly as it did before.
/// </para>
/// </summary>
public static class HistorySearch
{
    /// <summary>
    /// Entries whose text contains the query, ignoring case, newest first.
    /// A blank query matches nothing: an empty search box should not look like
    /// a list of every command ever typed.
    /// </summary>
    public static IReadOnlyList<string> Matches(
        IReadOnlyList<string> history,
        string query,
        int max = 50)
    {
        if (history.Count == 0 || string.IsNullOrWhiteSpace(query)) return [];

        string needle = query.Trim();
        var hits = new List<string>();
        string? previous = null;

        for (int i = history.Count - 1; i >= 0 && hits.Count < max; i--)
        {
            string entry = history[i];

            // The same command twice in a row is one memory, not two.
            if (string.Equals(entry, previous, StringComparison.Ordinal)) continue;
            previous = entry;

            if (entry.Contains(needle, StringComparison.OrdinalIgnoreCase)) hits.Add(entry);
        }

        return hits;
    }
}

/// <summary>What a console line names, when it names something clickable.</summary>
public enum ConsoleTokenKind
{
    Call,
    Port,
}

public sealed record ConsoleToken(ConsoleTokenKind Kind, string Text, int Number);

/// <summary>
/// Finds the call signs and port references in a console line.
/// <para>
/// The console is where the node explains itself, so the words in it are the
/// only thing a sysop can follow to the station or port behind them. The
/// patterns are deliberately strict: a token that is not certainly a call sign
/// is better left as text than offered as a menu item that opens nothing.
/// </para>
/// </summary>
public static class ConsoleTokens
{
    // An amateur call sign: one or two letters, a digit, one to four letters,
    // then an optional SSID. Anchored on word boundaries so "W1ABC-7," works.
    private static readonly Regex CallPattern = new(
        @"\b[A-Za-z]{1,2}[0-9][A-Za-z]{1,4}(?:-[0-9]{1,2})?\b",
        RegexOptions.Compiled);

    // "port 3" and "PORT 3", the way the node writes it in its own messages.
    private static readonly Regex PortPattern = new(
        @"\bport\s+([0-9]{1,3})\b",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<ConsoleToken> Find(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return [];

        var tokens = new List<ConsoleToken>();

        foreach (Match match in PortPattern.Matches(line))
        {
            int number = int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            tokens.Add(new ConsoleToken(ConsoleTokenKind.Port, match.Value, number));
        }

        foreach (Match match in CallPattern.Matches(line))
        {
            // "Port" would match the call pattern, and it is not a station.
            if (match.Value.StartsWith("port", StringComparison.OrdinalIgnoreCase)) continue;

            // Six characters is a call; some rigs repeat one in a single line.
            tokens.Add(new ConsoleToken(ConsoleTokenKind.Call, match.Value, 0));
        }

        return tokens;
    }
}

/// <summary>
/// The result of searching the console for a string.
/// <para>
/// The index is a position among the matches, not among the lines, so new lines
/// arriving do not move the match the sysop is reading.
/// </para>
/// </summary>
public sealed record FindResult(int Count, int Index, int LineIndex)
{
    public static readonly FindResult None = new(0, -1, -1);
}

public static class ConsoleFind
{
    /// <summary>
    /// Searches for <paramref name="query"/> in the line texts, starting at
    /// <paramref name="index"/> and wrapping. A blank query finds nothing.
    /// </summary>
    public static FindResult Search(IReadOnlyList<string> lines, string query, int index)
    {
        if (string.IsNullOrWhiteSpace(query)) return FindResult.None;

        var hits = MatchingLines(lines, query);
        if (hits.Count == 0) return FindResult.None;

        // Wrap in both directions, so Next on the last match is the first one.
        int position = index % hits.Count;
        if (position < 0) position += hits.Count;

        return new FindResult(hits.Count, position, hits[position]);
    }

    /// <summary>Every line number whose text contains the query, in order.</summary>
    public static IReadOnlyList<int> MatchingLines(IReadOnlyList<string> lines, string query)
    {
        if (string.IsNullOrWhiteSpace(query)) return [];

        var hits = new List<int>();
        for (int i = 0; i < lines.Count; i++)
            if (lines[i].Contains(query, StringComparison.OrdinalIgnoreCase)) hits.Add(i);

        return hits;
    }

    /// <summary>The words a find bar shows beside its buttons.</summary>
    public static string Status(int count, int index) => count switch
    {
        0 => "No matches",
        _ => $"{index + 1} of {count}",
    };
}

/// <summary>Sentences for the pause control under the console.</summary>
public static class ConsolePauseText
{
    public static string Banner(int pendingLines) => pendingLines switch
    {
        0 => "Paused — the console stays where it is",
        1 => "Paused — 1 new line held",
        _ => $"Paused — {pendingLines} new lines held",
    };
}

/// <summary>
/// The sentence above the command line that says where typing goes.
/// <para>
/// The console and a station session share one input box, and sending a command
/// to the wrong one is a mistake a sysop should never have to make.
/// </para>
/// </summary>
public static class ConsoleTargets
{
    public static string Describe(bool isConsole, string call, string application, int port)
    {
        if (isConsole) return "Typing to the local console";

        if (string.IsNullOrWhiteSpace(call)) return "Typing to the open session";

        string where = string.IsNullOrWhiteSpace(application)
            ? $"Typing to {call}"
            : $"Typing to {call} ({application})";

        return port > 0 ? $"{where} on port {port}" : where;
    }
}
