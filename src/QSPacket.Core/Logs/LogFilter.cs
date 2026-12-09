namespace QSPacket.Core.Logs;

/// <summary>
/// What the log viewer is asked to show: a floor on severity, one category or
/// all of them, and a piece of text.
/// <para>
/// All three combine, and the count line comes from the same pass, so the "of N"
/// a sysop reads is the number of lines that were actually looked at rather than
/// a second guess.
/// </para>
/// </summary>
public sealed record LogFilter(string Severity = LogFilter.AnySeverity, string Category = LogFilter.AnyCategory, string Search = "")
{
    public const string AnySeverity = "All";

    public const string AnyCategory = "All";

    /// <summary>The severity choices the viewer offers, worst last.</summary>
    public static IReadOnlyList<string> Severities { get; } = [AnySeverity, "Warnings", "Errors"];

    public bool IsSet =>
        !Severity.Equals(AnySeverity, StringComparison.OrdinalIgnoreCase)
        || !Category.Equals(AnyCategory, StringComparison.OrdinalIgnoreCase)
        || Search.Trim().Length > 0;

    /// <summary>True when the line passes every part of the filter.</summary>
    public bool Matches(LogEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        int floor = Severity.Equals("Errors", StringComparison.OrdinalIgnoreCase) ? 2
            : Severity.Equals("Warnings", StringComparison.OrdinalIgnoreCase) ? 1
            : 0;

        if (LogRead.SeverityRank(entry.Severity) < floor) return false;

        if (!Category.Equals(AnyCategory, StringComparison.OrdinalIgnoreCase)
            && !entry.Category.Equals(Category, StringComparison.OrdinalIgnoreCase))
            return false;

        string text = Search.Trim();

        if (text.Length == 0) return true;

        return entry.Text.Contains(text, StringComparison.OrdinalIgnoreCase)
            || entry.Severity.Contains(text, StringComparison.OrdinalIgnoreCase)
            || entry.Category.Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    public IReadOnlyList<LogEntry> Apply(IReadOnlyList<LogEntry> lines)
    {
        ArgumentNullException.ThrowIfNull(lines);

        return lines.Where(Matches).ToList();
    }
}
