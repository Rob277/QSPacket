using System.Globalization;
using System.Text;

namespace QSPacket.Core.Logs;

/// <summary>
/// One line of the node's log, as the file wrote it. The file's format is the
/// node's, not the viewer's, so nothing here may change it.
/// </summary>
public sealed record LogEntry(DateTimeOffset? At, string Severity, string Text, string Category)
{
    /// <summary>
    /// The time of day, or the words `no time` for a line written without one.
    /// A row of dashes reads as a broken column; the words say what happened.
    /// </summary>
    public string Time => At is { } when ? when.LocalDateTime.ToString("HH:mm:ss", CultureInfo.InvariantCulture) : "no time";
}

/// <summary>The log as read, with the reason when it could not be.</summary>
public sealed record LogSnapshot(
    IReadOnlyList<LogEntry> Lines, int Total, bool Truncated, string? Problem)
{
    public static LogSnapshot None(string problem) => new([], 0, false, problem);
}

/// <summary>
/// Reads <c>qspacket.log</c> without changing it and without holding it open.
/// <para>
/// The node writes "yyyy-MM-dd HH:mm:ss SEVERITY text" and keeps a few rotated
/// files. The viewer reads the current one, takes the last few thousand lines,
/// and says so when it does. A half-written last line is dropped rather than
/// shown as a broken entry: it is a line the writer had not finished, and a
/// reader cannot fix it.
/// </para>
/// </summary>
public static class LogRead
{
    public const int DefaultMaxLines = 5000;

    public static LogSnapshot Read(string path, int maxLines = DefaultMaxLines)
    {
        if (maxLines <= 0) maxLines = DefaultMaxLines;

        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
            return LogSnapshot.None("The log file is not there yet. It appears after the node writes its first line.");

        string text;

        try
        {
            // Share everything: the node keeps writing while the viewer reads,
            // and a sysop must never be the reason a log line is lost.
            using var stream = new FileStream(
                path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);

            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);

            text = reader.ReadToEnd();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return LogSnapshot.None($"The log could not be read: {ex.Message}");
        }

        var all = Parse(text);

        bool truncated = all.Count > maxLines;

        var lines = truncated ? all.Skip(all.Count - maxLines).ToList() : all;

        return new LogSnapshot(lines, all.Count, truncated, null);
    }

    /// <summary>The lines in a block of log text, oldest first.</summary>
    public static List<LogEntry> Parse(string text)
    {
        var lines = new List<LogEntry>();
        if (string.IsNullOrEmpty(text)) return lines;

        var raw = text.Split('\n');

        for (int index = 0; index < raw.Length; index++)
        {
            string line = raw[index].TrimEnd('\r');

            if (line.Length == 0) continue;

            bool last = index == raw.Length - 1;

            if (last && !text.EndsWith('\n'))
            {
                // No newline means the writer may not have finished this line.
                // Keep it only when it carries a time, which the writer puts
                // first: a cut "...14:00:0" is half a line, not an entry.
                if (ParseLine(line) is not { At: not null, Text.Length: > 0 } whole) continue;

                lines.Add(whole);
                continue;
            }

            if (ParseLine(line) is { } entry) lines.Add(entry);
        }

        return lines;
    }

    /// <summary>
    /// One line of the file. A line without a time is still shown, with no time:
    /// an older file or a line from another writer is better read than dropped.
    /// </summary>
    public static LogEntry? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;

        DateTimeOffset? at = null;
        string rest = line;

        if (line.Length > 19
            && DateTime.TryParseExact(
                line[..19], "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeLocal, out var parsed))
        {
            at = new DateTimeOffset(parsed);
            rest = line[19..].TrimStart();
        }

        string severity = "INFO";
        string message = rest;

        int space = rest.IndexOf(' ');

        if (space > 0)
        {
            string word = rest[..space].Trim();

            if (SeverityRank(word) < 0)
            {
                // Not a severity word: the whole rest is the message.
            }
            else
            {
                severity = word.ToUpperInvariant();
                message = rest[(space + 1)..].TrimStart();
            }
        }

        return new LogEntry(at, severity, message, LogCategories.Classify(message));
    }

    /// <summary>How bad a severity word is; unknown words rank as info.</summary>
    public static int SeverityRank(string severity) => severity.Trim().ToUpperInvariant() switch
    {
        "INFO" => 0,
        "COMMAND" or "ECHO" => 0,
        "WARNING" or "WARN" => 1,
        "ERROR" or "FAULT" => 2,
        _ => -1,
    };
}

/// <summary>
/// Names a group for a log line.
/// <para>
/// The log has no category field, so one is read from the first word of the
/// message: "Port 2 down" is a Port line, "BBS started" is a BBS line. That is a
/// rule a reader can check by eye, which is the only honest way to group a file
/// that was not written with groups.
/// </para>
/// </summary>
public static class LogCategories
{
    public const string Other = "Other";

    /// <summary>The words the node puts at the start of the lines it writes.</summary>
    public static IReadOnlyList<string> Known { get; } =
    [
        "Port", "BBS", "Chat", "RMS", "Forward", "Scheduled", "NET/ROM", "LLM",
        "Licence", "License", "Config", "Mailbox", "ARDOP", "NODES", "Safe",
    ];

    public static string Classify(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return Other;

        string trimmed = message.TrimStart();

        foreach (var word in Known)
        {
            if (!trimmed.StartsWith(word, StringComparison.OrdinalIgnoreCase)) continue;

            // "Portable" must not become a Port line.
            if (trimmed.Length > word.Length && char.IsLetter(trimmed[word.Length])) continue;

            return word switch
            {
                "Scheduled" => "Forward",
                "License" => "Licence",
                _ => word,
            };
        }

        return Other;
    }

    /// <summary>Every category present, plus the fixed list, for a filter box.</summary>
    public static IReadOnlyList<string> From(IEnumerable<LogEntry> lines)
    {
        var found = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var line in lines) found.Add(line.Category);

        return [.. found];
    }
}
