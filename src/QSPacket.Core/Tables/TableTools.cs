namespace QSPacket.Core.Tables;

using QSPacket.Core.Licensing;
using QSPacket.Core.Node;

/// <summary>Sort direction for a table column.</summary>
public enum TableSortDirection
{
    Ascending,
    Descending,
}

/// <summary>
/// Sorting for the table views.
/// <para>
/// A row with no value for the chosen column sorts last in either direction. A
/// station with no measured signal is not the best station when the sysop sorts
/// signal high to low, so treating null as a small number would quietly put it
/// at the top of the list.
/// </para>
/// <para>
/// The tiebreak is the input position, and LINQ's order is already stable, so a
/// redraw never shuffles rows that compare equal.
/// </para>
/// </summary>
public static class TableSort
{
    private static readonly Comparer<IComparable?> Comparer =
        Comparer<IComparable?>.Create((a, b) =>
        {
            if (a is null && b is null) return 0;
            if (a is null) return 1;
            if (b is null) return -1;
            return a.CompareTo(b);
        });

    /// <summary>
    /// Orders rows by a key. A null key means the table has no sort selected,
    /// and the rows come back in the order they arrived.
    /// </summary>
    public static IReadOnlyList<T> Apply<T>(
        IEnumerable<T> rows,
        Func<T, IComparable?>? key,
        TableSortDirection direction = TableSortDirection.Ascending)
    {
        var list = rows as IReadOnlyList<T> ?? rows.ToList();

        if (key is null) return list;

        var keyed = new List<(T Row, int Index, IComparable? Key)>(list.Count);
        for (int i = 0; i < list.Count; i++) keyed.Add((list[i], i, key(list[i])));

        // HasValue first so the empty cells fall to the bottom whichever way the
        // column is sorted; then the value, then the input position.
        return keyed
            .OrderBy(t => t.Key is null ? 1 : 0)
            .ThenBy(t => t.Key, direction == TableSortDirection.Descending
                ? Comparer<IComparable?>.Create((a, b) => Comparer.Compare(b, a))
                : Comparer)
            .ThenBy(t => t.Index)
            .Select(t => t.Row)
            .ToList();
    }
}

/// <summary>
/// The free-text part of a table filter: a call or alias typed by the sysop.
/// </summary>
public static class TableSearch
{
    /// <summary>
    /// True when the needle appears in any field, ignoring case. A blank needle
    /// matches every row, so an empty box is not a filter.
    /// </summary>
    public static bool Matches(string? needle, params string?[] fields)
    {
        string trimmed = (needle ?? "").Trim();
        if (trimmed.Length == 0) return true;

        foreach (string? field in fields)
        {
            if (field is not null && field.Contains(trimmed, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}

/// <summary>Counts for the line above a table, in the same words everywhere.</summary>
public static class TableCount
{
    public static string Line(int shown, int total) => $"showing {shown} of {total}";
}

/// <summary>
/// Copy and save text for the table views.
/// <para>
/// A copied row goes to the clipboard for a mail, a forum post or a support
/// message, so it is tab separated with a header: that pastes into a
/// spreadsheet and stays readable in a plain text box.
/// </para>
/// </summary>
public static class TableExport
{
    private const string LineEnding = "\r\n";

    /// <summary>Header and rows as tab-separated text for the clipboard.</summary>
    public static string ClipboardText(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var lines = new List<string> { Join(header) };
        foreach (var row in rows) lines.Add(Join(row));
        return string.Join(LineEnding, lines);
    }

    /// <summary>A CSV file. A field with a comma, a quote or a line break is quoted, and a quote inside it is doubled.</summary>
    public static string Csv(IReadOnlyList<string> header, IEnumerable<IReadOnlyList<string>> rows)
    {
        var lines = new List<string> { JoinCsv(header) };
        foreach (var row in rows) lines.Add(JoinCsv(row));
        return string.Join(LineEnding, lines) + LineEnding;
    }

    private static string Join(IReadOnlyList<string> fields) =>
        string.Join('\t', fields.Select(f => (f ?? "").Replace('\t', ' ')));

    private static string JoinCsv(IReadOnlyList<string> fields) =>
        string.Join(',', fields.Select(Quote));

    private static string Quote(string? field)
    {
        string value = field ?? "";
        bool needsQuotes = value.Contains(',') || value.Contains('"')
            || value.Contains('\r') || value.Contains('\n');

        return needsQuotes ? $"\"{value.Replace("\"", "\"\"")}\"" : value;
    }
}

/// <summary>
/// The three sort orders the MHEARD table offers. Each returns the same rows,
/// so the view swaps the order and not the list.
/// </summary>
public static class MheardSort
{
    /// <summary>Newest first, which is what a sysop checks first.</summary>
    public static IReadOnlyList<MheardEntry> ByRecency(IEnumerable<MheardEntry> rows) =>
        TableSort.Apply(rows, e => e.LastHeard, TableSortDirection.Descending);

    /// <summary>Strongest first, with a station that was not measured at the bottom.</summary>
    public static IReadOnlyList<MheardEntry> BySignal(IEnumerable<MheardEntry> rows) =>
        TableSort.Apply(rows, e => e.SignalLevelDbm, TableSortDirection.Descending);

    /// <summary>Shortest time since the last frame first.</summary>
    public static IReadOnlyList<MheardEntry> ByAge(IEnumerable<MheardEntry> rows, DateTimeOffset now) =>
        TableSort.Apply(rows, e => (now - e.LastHeard).TotalSeconds, TableSortDirection.Ascending);
}

/// <summary>
/// The licence hint shown for a station row.
/// <para>
/// Built from what the local cache already holds, never from a lookup. A row
/// that appears in a table should not start a network request because the
/// pointer passed over it.
/// </para>
/// </summary>
public static class LicenseTooltip
{
    public const string NotLookedUp = "Not looked up";

    public static string From(LicenseRecord? record) =>
        record is null
            ? NotLookedUp
            : $"{record.Callsign}: {record.Class.ToDisplayName()}";

    /// <summary>
    /// Only the class word, for a place that has room for one: the sessions strip
    /// and the console's connected line. Empty when the cache holds no record, so
    /// the caller writes nothing rather than "Unknown".
    /// </summary>
    public static string Word(LicenseRecord? record) =>
        record is null ? "" : record.Class.ToDisplayName();
}

/// <summary>
/// Everything the node knows about one station, for the one-station view.
/// <para>
/// The sections are already formatted lines. Empty sections carry a sentence
/// rather than nothing, so a blank panel is never mistaken for "still loading".
/// </para>
/// </summary>
public sealed record StationView(
    string Call,
    IReadOnlyList<string> Heard,
    IReadOnlyList<string> Routes,
    IReadOnlyList<string> Mail)
{
    public static StationView Empty(string call) => new(call, [], [], []);
}

public static class StationViews
{
    public const string NoHeard = "Not heard on any port.";
    public const string NoRoutes = "No route names this station.";
    public const string NoMail = "No mail for this station.";

    /// <summary>
    /// Builds the view from the stores the node already keeps. Mail arrives as
    /// finished lines, because the mailbox formats its own rows.
    /// </summary>
    public static StationView Build(
        string call,
        IEnumerable<MheardEntry> heard,
        IEnumerable<RouteEntry> routes,
        IEnumerable<string> mailLines)
    {
        string bare = Bare(call);

        var heardLines = MheardSort.ByRecency(
                heard.Where(e => Same(e.Call, bare)))
            .Select(e => e.SignalLevelDbm is { } dbm
                ? $"{e.PortId} {e.Call}, {e.FrameCount} frame(s), last {e.LastHeard:HH:mm:ss}, {dbm:0} dBm"
                : $"{e.PortId} {e.Call}, {e.FrameCount} frame(s), last {e.LastHeard:HH:mm:ss}")
            .ToList();

        var routeLines = TableSort.Apply(
                routes.Where(r => Same(r.DestinationCall, bare) || Same(r.NeighbourCall, bare)),
                r => r.DestinationCall, TableSortDirection.Ascending)
            .Select(r => $"{r.DestinationCall} via {r.NeighbourCall}, quality {r.Quality}, {r.PortId}, {r.ObsolescenceCount} interval(s) old")
            .ToList();

        var mail = mailLines.ToList();

        return new StationView(
            bare,
            heardLines.Count > 0 ? heardLines : [NoHeard],
            routeLines.Count > 0 ? routeLines : [NoRoutes],
            mail.Count > 0 ? mail : [NoMail]);
    }

    private static string Bare(string call)
    {
        int dash = call.IndexOf('-');
        return (dash > 0 ? call[..dash] : call).Trim().ToUpperInvariant();
    }

    private static bool Same(string? a, string b) =>
        a is not null && string.Equals(Bare(a), b, StringComparison.OrdinalIgnoreCase);
}
