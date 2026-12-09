namespace QSPacket.Core.Config;

/// <summary>
/// Copies the configuration beside itself before a save, and keeps the last few.
/// <para>
/// A save is atomic, so a crash during the write cannot leave half a file. It
/// cannot help with the other kind of loss: a sysop saves a setting they did not
/// mean to change, or a bad import replaces a port that took an evening to get
/// right. So every save leaves the previous file behind, named by the time, and
/// the ten newest copies are kept.
/// </para>
/// </summary>
public static class ConfigBackups
{
    /// <summary>How many copies to keep. Enough for an evening of edits.</summary>
    public const int Keep = 10;

    private const string Marker = ".bak-";

    /// <summary>The copies that exist, newest first.</summary>
    public static IReadOnlyList<string> Copies(string configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath)) return [];

        string folder = Path.GetDirectoryName(configPath) ?? ".";
        string name = Path.GetFileName(configPath);

        try
        {
            if (!Directory.Exists(folder)) return [];

            return [.. Directory
                .EnumerateFiles(folder, name + Marker + "*")
                .OrderByDescending(path => path, StringComparer.Ordinal)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>
    /// Copies the configuration before it is overwritten, then drops all but the
    /// newest <see cref="Keep"/> copies. Answers the copy's path, or null when
    /// there was no file to copy or the copy failed.
    /// </summary>
    public static string? CopyBeforeSave(string configPath, DateTimeOffset? now = null)
    {
        if (string.IsNullOrWhiteSpace(configPath) || !File.Exists(configPath)) return null;

        string copy = configPath + Marker + (now ?? DateTimeOffset.Now).ToString("yyyyMMdd-HHmmss");

        try
        {
            File.Copy(configPath, copy, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only folder is a fault the save itself will report. The
            // copy is a convenience, never a reason to refuse the save.
            return null;
        }

        Prune(configPath);
        return copy;
    }

    /// <summary>Drops the oldest copies beyond the limit.</summary>
    private static void Prune(string configPath)
    {
        var copies = Copies(configPath);

        foreach (string old in copies.Skip(Keep))
        {
            try { File.Delete(old); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }
}

/// <summary>
/// Compares the configuration the node is running with the file on disk.
/// <para>
/// A sysop may edit the file by hand, or another program may write it. Reloading
/// then applies changes nobody saw. This gives the window the changed lines, so
/// it can show them and let the reload be cancelled.
/// </para>
/// </summary>
public static class ConfigDiff
{
    /// <summary>How many changed lines to name before summarising the rest.</summary>
    private const int Shown = 12;

    /// <summary>True when the two texts do not hold the same settings.</summary>
    public static bool HasChanges(string before, string after)
    {
        var (added, removed) = Compare(before, after);
        return added.Count > 0 || removed.Count > 0;
    }

    /// <summary>
    /// The lines only in <paramref name="after"/> and the lines only in
    /// <paramref name="before"/>. Order and comments do not count as changes.
    /// </summary>
    public static (IReadOnlyList<string> Added, IReadOnlyList<string> Removed) Compare(
        string before, string after)
    {
        var oldLines = Normalise(before).Split('\n').ToHashSet(StringComparer.Ordinal);
        var newLines = Normalise(after).Split('\n').ToHashSet(StringComparer.Ordinal);

        var added = newLines.Where(line => !oldLines.Contains(line)).Order(StringComparer.Ordinal).ToList();
        var removed = oldLines.Where(line => !newLines.Contains(line)).Order(StringComparer.Ordinal).ToList();

        return (added, removed);
    }

    /// <summary>
    /// A short description of what changed, or an empty string when nothing
    /// did. Ready for a dialog or the console: one line per change.
    /// </summary>
    public static string Describe(string before, string after)
    {
        var (added, removed) = Compare(before, after);

        if (added.Count == 0 && removed.Count == 0) return "";

        var sb = new System.Text.StringBuilder();
        sb.Append($"{added.Count + removed.Count} line(s) in the file differ from what the node is running:");

        int shown = 0;

        foreach (string line in removed)
        {
            if (shown++ >= Shown) break;
            sb.Append('\n').Append("  - ").Append(line);
        }

        foreach (string line in added)
        {
            if (shown++ >= Shown) break;
            sb.Append('\n').Append("  + ").Append(line);
        }

        int rest = added.Count + removed.Count - Math.Min(shown, Shown);
        if (rest > 0) sb.Append($"\n  and {rest} more");

        return sb.ToString();
    }

    /// <summary>Comments, blank lines and the order of settings are not changes.</summary>
    private static string Normalise(string text) =>
        string.Join('\n', text
            .Replace("\r\n", "\n")
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0 && !line.StartsWith('#') && !line.StartsWith(';')));
}

/// <summary>
/// One port's directives as a file of their own, so a working port can be moved
/// to another node, or copied to a second channel on this one.
/// <para>
/// The block is taken from the same serialiser the node writes with, so the
/// names, order and escaping are the ones the parser reads. The rest of the
/// configuration is never in the file: an import changes one port and nothing
/// else.
/// </para>
/// </summary>
public static class PortBlock
{
    /// <summary>The suffix a port block file usually carries.</summary>
    public const string FileExtension = ".port";

    /// <summary>
    /// The lines that belong to one port, from its <c>PORT</c> to its
    /// <c>ENDPORT</c>, with a header saying what the file is. Empty when that
    /// port has no block in this configuration.
    /// </summary>
    public static string Export(string configText, int portNum)
    {
        var lines = Split(configText);
        var block = Blocks(lines).FirstOrDefault(b => b.Number == portNum);

        if (block.Number is null) return "";

        var sb = new System.Text.StringBuilder();
        sb.Append("# QSPacket port ").Append(portNum)
          .Append(" - import this file in Setup > Ports to add or replace that port.\n");
        sb.Append($"# Written {DateTimeOffset.Now:yyyy-MM-dd HH:mm}.\n");

        for (int i = block.Start; i <= block.End; i++) sb.Append(lines[i]).Append('\n');

        return sb.ToString();
    }

    /// <summary>The port number a block describes, or null when it names none.</summary>
    public static int? PortNumber(string blockText) =>
        Split(blockText)
            .Select(line => line.Trim())
            .Where(text => text.StartsWith("PORTNUM=", StringComparison.OrdinalIgnoreCase))
            .Select(text => int.TryParse(text[8..].Trim(), out int number) ? number : (int?)null)
            .FirstOrDefault();

    /// <summary>
    /// Puts a block into a whole configuration: the port's old block is dropped
    /// and the new one is added at the end. A file that names no port is
    /// returned unchanged, so a wrong file cannot quietly rewrite the settings.
    /// </summary>
    public static string Replace(string configText, string blockText)
    {
        int? number = PortNumber(blockText);
        if (number is null) return configText;

        var lines = Split(configText);
        var existing = Blocks(lines).FirstOrDefault(b => b.Number == number);

        var kept = new List<string>();

        for (int i = 0; i < lines.Count; i++)
        {
            if (existing.Number is not null && i >= existing.Start && i <= existing.End) continue;
            kept.Add(lines[i]);
        }

        while (kept.Count > 0 && kept[^1].Trim().Length == 0) kept.RemoveAt(kept.Count - 1);

        kept.Add("");

        foreach (string line in Split(blockText))
        {
            if (line.Trim().Length == 0 || line.TrimStart().StartsWith('#')) continue;
            kept.Add(line);
        }

        string newline = configText.Contains("\r\n") ? "\r\n" : "\n";
        return string.Join(newline, kept) + newline;
    }

    private static List<string> Split(string text) =>
        [.. text.Replace("\r\n", "\n").Split('\n')];

    /// <summary>One <c>PORT</c> to <c>ENDPORT</c> run, and the number it names.</summary>
    private readonly record struct Block(int Start, int End, int? Number);

    private static List<Block> Blocks(IReadOnlyList<string> lines)
    {
        var blocks = new List<Block>();
        int? start = null;
        int? number = null;

        for (int i = 0; i < lines.Count; i++)
        {
            string text = lines[i].Trim();

            if (text.Equals("PORT", StringComparison.OrdinalIgnoreCase))
            {
                // A block with no ENDPORT still ends where the next one starts:
                // the parser accepts that, so an export must too.
                if (start is not null) blocks.Add(new Block(start.Value, i - 1, number));

                start = i;
                number = null;
                continue;
            }

            if (start is null) continue;

            if (text.StartsWith("PORTNUM=", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(text[8..].Trim(), out int parsed))
                number = parsed;

            if (text.Equals("ENDPORT", StringComparison.OrdinalIgnoreCase))
            {
                blocks.Add(new Block(start.Value, i, number));
                start = null;
                number = null;
            }
        }

        // A file that was cut short still describes something; take it to the
        // end rather than losing the sysop's work.
        if (start is not null) blocks.Add(new Block(start.Value, lines.Count - 1, number));

        return blocks;
    }
}
