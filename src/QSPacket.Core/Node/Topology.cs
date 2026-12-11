using System.Globalization;

namespace QSPacket.Core.Node;

/// <summary>
/// One route, as the topology view receives it. It is a copy of the routing
/// table's entry plus what the engine knows and the ROUTES table does not
/// store: the INP3 measured time and the hop count.
/// </summary>
public sealed record TopologyRouteInput(
    string Destination,
    string Alias,
    string Neighbour,
    int Port,
    string PortId,
    int Quality,
    int Obsolescence,
    uint? Inp3TimeMs,
    int? Hops);

/// <summary>
/// One neighbour: a station this node has a route through, with the port it was
/// heard on. <paramref name="LastHeard"/> is null when the station is in the
/// route table but not in the heard list, which is a real state and must not be
/// shown as "now".
/// </summary>
public sealed record TopologyNeighbourInput(
    string Call,
    int Port,
    string PortId,
    int Quality,
    uint? Inp3TimeMs,
    DateTimeOffset? LastHeard);

/// <summary>Everything the view needs before filtering, with no UI types.</summary>
public sealed record TopologySource(
    string LocalCall,
    string LocalAlias,
    string LocalLocator,
    IReadOnlyList<TopologyNeighbourInput> Neighbours,
    IReadOnlyList<TopologyRouteInput> Routes,
    IReadOnlyList<TopologyEventInput> Events,
    int NodesIntervalMinutes,
    int ObsInit,
    bool Inp3On)
{
    public static TopologySource Empty { get; } = new(
        "", "", "", [], [], [], 0, 0, false);
}

/// <summary>A retained log line about routing, in the smallest shape the view needs.</summary>
public sealed record TopologyEventInput(DateTimeOffset At, string Message);

/// <summary>
/// Which rows the sysop wants. A port of null means every port, and a minimum
/// quality of 0 means every quality, because 0 is the bottom of the range.
/// </summary>
public sealed record TopologyFilter(int? Port, int MinQuality, string Search)
{
    public static TopologyFilter All { get; } = new(null, 0, "");
}

/// <summary>One neighbour row, ready to draw.</summary>
public sealed record TopologyNeighbourRow(
    string Call,
    string PortLabel,
    string QualityText,
    string TimeText,
    string HeardText)
{
    public string Text => $"{Call}  {PortLabel}  q {QualityText}  {TimeText}  {HeardText}";
}

/// <summary>One route row, ready to draw.</summary>
public sealed record TopologyRouteRow(
    string Destination,
    string Alias,
    string Neighbour,
    string PortLabel,
    int Quality,
    string HopsText,
    string SourceText,
    string TimeText,
    string ExpiryText,
    bool InObsolescence,
    string Text)
{
    /// <summary>Hops as a number for sorting: 2 must come before 10, and a route
    /// with no measured count goes last.</summary>
    public int SortHops { get; init; } = int.MaxValue;

    /// <summary>Minutes left before the route goes, for sorting. A route due now
    /// sorts first.</summary>
    public double SortExpiryMinutes { get; init; }
}

/// <summary>One route-change line from the log.</summary>
public sealed record TopologyChangeRow(string Time, string Message, string Text);

/// <summary>A finished reading of the table, for the window to bind.</summary>
public sealed record TopologyReport(
    string LocalLine,
    string SummaryLine,
    string SummarySecondLine,
    string RouteCountLine,
    IReadOnlyList<TopologyNeighbourRow> Neighbours,
    IReadOnlyList<TopologyRouteRow> Routes,
    IReadOnlyList<TopologyChangeRow> Changes,
    IReadOnlyList<int> Ports,
    string NeighboursEmpty,
    string RoutesEmpty,
    string ChangesEmpty,
    bool AnyRoutes,
    bool AnyNeighbours,
    bool AnyChanges);

/// <summary>
/// Assembles the topology reading.
/// <para>
/// Expiry comes from the route's obsolescence count, which the engine sets to
/// OBSINIT when a NODES broadcast refreshes the route and lets fall with every
/// sweep; a route is gone at zero. So the count times the NODES interval is the
/// time left, and the count is shown as well as the minutes, because the count
/// is what the engine acts on. A route that has no count to show is shown as
/// due now rather than given an invented life.
/// </para>
/// </summary>
public static class TopologyView
{
    public const int MaxChanges = 200;

    public static TopologyReport Build(
        TopologySource source,
        TopologyFilter filter,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(source);
        filter ??= TopologyFilter.All;

        string localLine = Local(source);

        var neighbours = source.Neighbours
            .Where(n => filter.Port is null || n.Port == filter.Port)
            .Where(n => n.Quality >= filter.MinQuality)
            .Where(n => Matches(n.Call, filter.Search))
            .OrderBy(n => n.Port)
            .ThenBy(n => n.Call, StringComparer.OrdinalIgnoreCase)
            .Select(n => new TopologyNeighbourRow(
                n.Call,
                PortLabel(n.Port, n.PortId),
                n.Quality.ToString(CultureInfo.InvariantCulture),
                n.Inp3TimeMs is { } ms ? $"{ms} ms (INP3)" : "not measured",
                n.LastHeard is { } heard ? $"heard {Ago(heard, now)}" : "not in the heard list"))
            .ToList();

        var allRows = source.Routes
            .Select(r => (Input: r, Expiry: Expiry(r, source, now)))
            .ToList();

        var rows = allRows
            .Where(pair => filter.Port is null || pair.Input.Port == filter.Port)
            .Where(pair => pair.Input.Quality >= filter.MinQuality)
            .Where(pair => Matches(pair.Input.Destination, filter.Search)
                        || Matches(pair.Input.Alias, filter.Search)
                        || Matches(pair.Input.Neighbour, filter.Search))
            .OrderBy(pair => pair.Input.Destination, StringComparer.OrdinalIgnoreCase)
            .ThenByDescending(pair => pair.Input.Quality)
            .ThenBy(pair => pair.Input.Neighbour, StringComparer.OrdinalIgnoreCase)
            .Select(pair => ToRow(pair.Input, pair.Expiry))
            .ToList();

        int dueToExpire = allRows.Count(pair => pair.Expiry.Remaining <= TimeSpan.Zero);
        int inCountdown = allRows.Count(pair => pair.Expiry.InCountdown);
        int inp3 = allRows.Count(pair => pair.Input.Inp3TimeMs is not null);

        string summary = $"{Count(source.Routes.Select(r => r.Destination).Distinct(StringComparer.OrdinalIgnoreCase).Count(), "destination")}, "
                       + $"{Count(source.Routes.Count, "route")}, "
                       + $"{Count(source.Neighbours.Count, "neighbour")}";

        string summarySecond =
            $"{Count(inCountdown, "route")} in the expiry countdown"
            + (dueToExpire > 0 ? $" ({Count(dueToExpire, "route")} already due)" : "")
            + $"; {inp3} learned with INP3"
            + (source.Inp3On ? "" : "; INP3 is off")
            + $". NODES every {Math.Max(0, source.NodesIntervalMinutes)} min, "
            + $"a route is dropped after {Math.Max(0, source.ObsInit)} interval(s) without a refresh.";

        var changes = source.Events
            .Where(e => e.At >= now.AddHours(-1) && MentionsRouting(e.Message))
            .OrderByDescending(e => e.At)
            .Take(MaxChanges)
            .Select(e => new TopologyChangeRow(
                e.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                e.Message,
                $"{e.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {e.Message}"))
            .ToList();

        return new TopologyReport(
            localLine,
            summary,
            summarySecond,
            $"showing {rows.Count} of {allRows.Count} route(s)",
            neighbours,
            rows,
            changes,
            // The filter offers the ports that are in the table, unfiltered, so a
            // sysop can always get back to "all ports" from any filter.
            source.Routes.Select(r => r.Port).Distinct().Order().ToList(),
            "No neighbour is in the route table yet.",
            source.Routes.Count == 0
                ? "The route table is empty. A NODES broadcast from a neighbour fills it."
                : "No route matches the filter.",
            "No routing change in the last hour.",
            rows.Count > 0,
            neighbours.Count > 0,
            changes.Count > 0);
    }

    private static string Local(TopologySource source)
    {
        string call = source.LocalCall.Length > 0 ? source.LocalCall : "(no node callsign)";
        string alias = source.LocalAlias.Length > 0 ? source.LocalAlias : "no alias";
        string locator = source.LocalLocator.Length > 0 ? source.LocalLocator : "no locator";

        return $"{call}  {alias}  {locator}";
    }

    private static TopologyRouteRow ToRow(TopologyRouteInput route, ExpiryState expiry)
    {
        string port = PortLabel(route.Port, route.PortId);
        string hops = route.Hops is { } h ? $"{h} hop(s)" : "hops not known";
        string sourceText = route.Inp3TimeMs is not null ? "INP3" : "broadcast";

        string text = $"{route.Destination}"
                    + (route.Alias.Length > 0 ? $" ({route.Alias})" : "")
                    + $"  via {route.Neighbour}  {port}  q {route.Quality}  {hops}  {sourceText}  {expiry.Text}";

        return new TopologyRouteRow(
            route.Destination,
            route.Alias,
            route.Neighbour,
            port,
            route.Quality,
            hops,
            sourceText,
            route.Inp3TimeMs is { } ms ? $"{ms} ms" : "not measured",
            expiry.Text,
            expiry.InCountdown,
            text)
        {
            SortHops = route.Hops ?? int.MaxValue,
            SortExpiryMinutes = expiry.Remaining.TotalMinutes,
        };
    }

    private readonly record struct ExpiryState(string Text, TimeSpan Remaining, bool InCountdown);

    private static ExpiryState Expiry(TopologyRouteInput route, TopologySource source, DateTimeOffset _)
    {
        // A route with no countdown to run has nothing to expire against.
        if (source.NodesIntervalMinutes <= 0)
            return new ExpiryState("no expiry (NODES interval is off)", TimeSpan.MaxValue, false);

        int intervals = Math.Max(0, route.Obsolescence);
        TimeSpan remaining = TimeSpan.FromMinutes((double)source.NodesIntervalMinutes * intervals);

        if (intervals == 0)
            return new ExpiryState("due to expire now (0 intervals left)", TimeSpan.Zero, true);

        int minutes = (int)remaining.TotalMinutes;
        string span = minutes >= 60 ? $"{minutes / 60}h {minutes % 60:00}m" : $"{minutes} min";

        return new ExpiryState(
            $"{intervals} interval(s) left (about {span})",
            remaining,
            intervals <= 1);
    }

    private static bool Matches(string value, string search) =>
        string.IsNullOrWhiteSpace(search)
        || value.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool MentionsRouting(string message) =>
        message.Contains("route", StringComparison.OrdinalIgnoreCase)
        || message.Contains("INP3", StringComparison.OrdinalIgnoreCase)
        || message.Contains("NODES broadcast", StringComparison.OrdinalIgnoreCase);

    private static string PortLabel(int port, string portId) =>
        portId.Length > 0 ? $"port {port} ({portId})" : $"port {port}";

    private static string Ago(DateTimeOffset then, DateTimeOffset now)
    {
        TimeSpan age = now - then;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;

        if (age.TotalSeconds < 60) return $"{Math.Max(0, (int)age.TotalSeconds)}s ago";
        if (age.TotalMinutes < 60) return $"{(int)age.TotalMinutes} min ago";
        if (age.TotalHours < 24) return $"{(int)age.TotalHours}h ago";
        return $"{(int)age.TotalDays}d ago";
    }

    private static string Count(int count, string noun) =>
        count == 1 ? $"1 {noun}" : $"{count} {noun}s";
}
