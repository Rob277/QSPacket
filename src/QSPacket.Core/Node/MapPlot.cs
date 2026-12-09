using System.Globalization;
using QSPacket.Core.Internet;

namespace QSPacket.Core.Node;

/// <summary>Why a station is on the map. The order is also the drawing order.</summary>
public enum MapKind
{
    Own,
    Neighbour,
    Heard,
    Aprs,
}

/// <summary>One station the view knows about, before anything is worked out.</summary>
public sealed record MapStationInput(string Call, MapKind Kind, string Locator, DateTimeOffset? LastHeard);

/// <summary>
/// Which stations the sysop wants to see. A null kind means every kind;
/// <paramref name="IncludeWithoutLocator"/> keeps a station with no locator in
/// the list, where it can be read, instead of dropping it.
/// </summary>
public sealed record MapFilter(MapKind? Kind, bool IncludeWithoutLocator)
{
    public static MapFilter All { get; } = new(null, true);
}

/// <summary>One station ready to draw: kilometres from the node, and the words for it.</summary>
public sealed record MapPoint(
    string Call,
    MapKind Kind,
    string Locator,
    string KindWord,
    double X,
    double Y,
    double DistanceKm,
    int BearingDegrees,
    string DistanceText,
    string BearingText,
    string LastHeardText,
    bool Highlight)
{
    public string Text =>
        $"{Call}  {KindWord}  {Locator}  {DistanceText}  {BearingText}  {LastHeardText}";
}

/// <summary>A station that is listed but has no place on the grid.</summary>
public sealed record MapUnplotted(string Call, MapKind Kind, string KindWord, string LastHeardText)
{
    public string Text => $"{Call}  {KindWord}  no locator  {LastHeardText}";
}

/// <summary>Everything the map window draws, with no UI types in it.</summary>
public sealed record MapResult(
    bool HasOwn,
    string OwnCall,
    string OwnLocator,
    IReadOnlyList<MapPoint> Points,
    IReadOnlyList<MapUnplotted> Unplotted,
    IReadOnlyList<string> GridLabels,
    string ScaleText,
    double WidthKm,
    double HeightKm,
    string SummaryText,
    string EmptyText);

/// <summary>
/// Turns locators into points on a flat grid, and stations into rows a person
/// can read.
/// <para>
/// The plot is flat on purpose: at the scale of a packet network a few hundred
/// kilometres across, the error of an equal-scale plot is smaller than the
/// square a station is reported in. No imagery is fetched, so the map works in
/// a shack with no internet, and no licence is needed to show it.
/// </para>
/// </summary>
public static class MapPlot
{
    /// <summary>Kilometres in one degree of latitude, near enough at any latitude.</summary>
    private const double KmPerDegree = 111.32;

    /// <summary>The smallest plot, so one station is not drawn against the window edge.</summary>
    private const double MinimumExtentKm = 25;

    /// <summary>Reads a locator's centre, and the four-character square it sits in.</summary>
    public static bool TryLocate(string? locator, out double latitude, out double longitude, out string label)
    {
        latitude = 0;
        longitude = 0;
        label = "";

        if (!Maidenhead.TryParse(locator, out latitude, out longitude)) return false;

        // The four-character square is the published position at the precision
        // most stations use; the label says where the point is, roughly.
        label = Maidenhead.FromPosition(latitude, longitude);

        return true;
    }

    /// <summary>Great-circle distance in kilometres.</summary>
    public static double DistanceKm(double lat1, double lon1, double lat2, double lon2)
    {
        const double radius = 6371.0;

        double dLat = (lat2 - lat1) * Math.PI / 180;
        double dLon = (lon2 - lon1) * Math.PI / 180;

        double a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2)
            + Math.Cos(lat1 * Math.PI / 180) * Math.Cos(lat2 * Math.PI / 180)
            * Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

        return radius * 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));
    }

    /// <summary>Initial bearing in degrees from north, 0 to 359.</summary>
    public static int BearingDegrees(double lat1, double lon1, double lat2, double lon2)
    {
        double p1 = lat1 * Math.PI / 180;
        double p2 = lat2 * Math.PI / 180;
        double dLon = (lon2 - lon1) * Math.PI / 180;

        double y = Math.Sin(dLon) * Math.Cos(p2);
        double x = Math.Cos(p1) * Math.Sin(p2) - Math.Sin(p1) * Math.Cos(p2) * Math.Cos(dLon);

        double degrees = Math.Atan2(y, x) * 180 / Math.PI;

        return (int)Math.Round((degrees + 360) % 360, MidpointRounding.AwayFromZero) % 360;
    }

    /// <summary>The eight-point compass word for a bearing, for a row that has no room for degrees.</summary>
    public static string CompassWord(int bearing)
    {
        string[] words = ["N", "NE", "E", "SE", "S", "SW", "W", "NW"];

        return words[(int)Math.Round(bearing / 45.0, MidpointRounding.AwayFromZero) % 8];
    }

    /// <summary>Builds the map, with <paramref name="highlight"/> marking the chosen call.</summary>
    public static MapResult Build(
        string ownCall,
        string ownLocator,
        IEnumerable<MapStationInput> stations,
        MapFilter filter,
        DateTimeOffset now,
        string? highlight = null)
    {
        ArgumentNullException.ThrowIfNull(stations);

        filter ??= MapFilter.All;

        bool hasOwn = TryLocate(ownLocator, out double ownLat, out double ownLon, out string ownLabel);

        List<MapStationInput> chosen = stations
            .Where(s => s is not null)
            .Where(s => !string.IsNullOrWhiteSpace(s.Call))
            .Where(s => filter.Kind is null || s.Kind == filter.Kind)
            .Where(s => !string.Equals(s.Call, ownCall, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var points = new List<MapPoint>(chosen.Count);
        var unplotted = new List<MapUnplotted>(chosen.Count);

        foreach (MapStationInput station in chosen)
        {
            if (!hasOwn || !TryLocate(station.Locator, out double lat, out double lon, out string label))
            {
                // With no own locator nothing can be placed relative to anything,
                // so every station is listed instead of drawn at a guess.
                unplotted.Add(new MapUnplotted(
                    station.Call,
                    station.Kind,
                    KindWord(station.Kind),
                    HeardText(station.LastHeard, now)));

                continue;
            }

            double distance = DistanceKm(ownLat, ownLon, lat, lon);
            int bearing = BearingDegrees(ownLat, ownLon, lat, lon);

            double x = (lon - ownLon) * KmPerDegree * Math.Cos(ownLat * Math.PI / 180);
            double y = (lat - ownLat) * KmPerDegree;

            points.Add(new MapPoint(
                station.Call,
                station.Kind,
                label,
                KindWord(station.Kind),
                x,
                y,
                distance,
                bearing,
                DistanceText(distance),
                BearingText(bearing),
                HeardText(station.LastHeard, now),
                highlight is not null && string.Equals(highlight, station.Call, StringComparison.OrdinalIgnoreCase)));
        }

        points = points
            .OrderBy(p => p.DistanceKm)
            .ThenBy(p => p.Call, StringComparer.OrdinalIgnoreCase)
            .ToList();

        unplotted = filter.IncludeWithoutLocator
            ? unplotted.OrderBy(u => u.Call, StringComparer.OrdinalIgnoreCase).ToList()
            : [];

        double extent = Math.Max(
            MinimumExtentKm,
            points.Count == 0 ? 0 : points.Max(p => Math.Max(Math.Abs(p.X), Math.Abs(p.Y))) * 1.15);

        string summary = points.Count + unplotted.Count == 0
            ? "No stations to place."
            : $"{points.Count} placed, {unplotted.Count} with no locator";

        return new MapResult(
            hasOwn,
            ownCall,
            hasOwn ? ownLabel : "",
            points,
            unplotted,
            GridLabels(hasOwn, ownLat, ownLon, extent),
            ScaleText(extent),
            Math.Round(extent * 2, 1),
            Math.Round(extent * 2, 1),
            summary,
            hasOwn
                ? (points.Count == 0 ? "Nothing is placed yet: no station with a locator has been heard." : "")
                : "This node has no locator in Setup, so nothing can be placed.");
    }

    /// <summary>"5.3 km" under ten, "53 km" above: a person reads two digits, not five.</summary>
    public static string DistanceText(double km) =>
        km < 10
            ? FormattableString.Invariant($"{km:0.0} km")
            : FormattableString.Invariant($"{Math.Round(km)} km");

    /// <summary>"045 NE": the number for a bearing, because the word alone is coarse.</summary>
    public static string BearingText(int bearing) =>
        FormattableString.Invariant($"{bearing:000} {CompassWord(bearing)}");

    /// <summary>"heard 5 min ago", or "not in the heard list".</summary>
    public static string HeardText(DateTimeOffset? lastHeard, DateTimeOffset now)
    {
        if (lastHeard is null) return "not in the heard list";

        TimeSpan age = now - lastHeard.Value;

        if (age < TimeSpan.FromMinutes(1)) return "heard now";

        if (age < TimeSpan.FromHours(1))
            return FormattableString.Invariant($"heard {(int)age.TotalMinutes} min ago");

        if (age < TimeSpan.FromDays(1))
            return FormattableString.Invariant($"heard {(int)age.TotalHours} h ago");

        return FormattableString.Invariant($"heard {(int)age.TotalDays} d ago");
    }

    public static string KindWord(MapKind kind) => kind switch
    {
        MapKind.Own => "this node",
        MapKind.Neighbour => "neighbour",
        MapKind.Aprs => "APRS",
        _ => "heard",
    };

    /// <summary>
    /// A round scale for the bar: 1, 2, 5, 10 and so on, about a quarter of the
    /// plot. A bar with an odd length is no use for judging a distance.
    /// </summary>
    public static string ScaleText(double extentKm)
    {
        double target = extentKm / 2;

        double[] steps = [1, 2, 5, 10, 20, 50, 100, 200, 500, 1000, 2000, 5000];

        double best = steps[0];

        foreach (double step in steps)
            if (step <= target) best = step;

        return FormattableString.Invariant($"{best:0} km");
    }

    /// <summary>
    /// Square labels round the plot. Without a graticule the picture says
    /// nothing about where anything is.
    /// </summary>
    public static IReadOnlyList<string> GridLabels(bool hasOwn, double ownLat, double ownLon, double extentKm)
    {
        if (!hasOwn) return [];

        double dLat = extentKm / KmPerDegree;
        double dLon = extentKm / (KmPerDegree * Math.Max(0.1, Math.Cos(ownLat * Math.PI / 180)));

        var labels = new List<string>(5);

        foreach ((double lat, double lon) in new[]
        {
            (ownLat - dLat, ownLon - dLon),
            (ownLat - dLat, ownLon + dLon),
            (ownLat, ownLon),
            (ownLat + dLat, ownLon - dLon),
            (ownLat + dLat, ownLon + dLon),
        })
        {
            string label = Maidenhead.FromPosition(lat, lon);

            if (!labels.Contains(label)) labels.Add(label);
        }

        return labels;
    }
}
