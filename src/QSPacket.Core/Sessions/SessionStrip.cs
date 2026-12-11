using QSPacket.Core.Node;

namespace QSPacket.Core.Sessions;

/// <summary>One connected station as the sessions strip shows it.</summary>
public sealed record SessionLine(
    string Call, string Application, string PortId, string Duration, string Role,
    string Licence = "")
{
    /// <summary>
    /// The line as one string, for a tooltip or a saved trace. The licence class
    /// follows the call when the cache holds one, and is left out when it does
    /// not: an empty word is not written as "Unknown".
    /// </summary>
    public string Text =>
        Licence.Length > 0
            ? $"{Call} ({Licence}) · {Application} · {PortId} · {Duration}"
            : $"{Call} · {Application} · {PortId} · {Duration}";

    /// <summary>True when the station came in with sysop rights already granted.</summary>
    public bool IsSysop => Role.Equals("Sysop", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// The strip of live sessions: who is on, doing what, on which port, and for
/// how long.
/// <para>
/// Duration is worked out from the connect time rather than kept as a counter,
/// so it cannot drift, and the caller supplies "now" so a test does not depend
/// on the clock.
/// </para>
/// </summary>
public static class SessionStrip
{
    public const string NoStations = "No sessions.";

    /// <summary>Oldest first, so a strip does not reshuffle as stations come and go.</summary>
    public static IReadOnlyList<SessionLine> Build(
        IEnumerable<UserSession> users, Func<int, string> portIdFor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(users);
        ArgumentNullException.ThrowIfNull(portIdFor);

        return users
            .OrderBy(u => u.ConnectedAt)
            .ThenBy(u => u.Call, StringComparer.OrdinalIgnoreCase)
            .Select(u => new SessionLine(
                u.Call,
                u.Mode.Length > 0 ? u.Mode : "Node",
                u.PortId.Length > 0 ? u.PortId : portIdFor(u.Port),
                Duration(now - u.ConnectedAt),
                u.Role == UserRole.Sysop ? "Sysop" : "User"))
            .ToList();
    }

    /// <summary>
    /// A duration a person reads: seconds under a minute, then minutes and
    /// seconds, then hours and minutes. The small unit is dropped once it would
    /// be noise.
    /// </summary>
    public static string Duration(TimeSpan span)
    {
        if (span < TimeSpan.Zero) span = TimeSpan.Zero;

        if (span.TotalDays >= 1) return $"{(int)span.TotalDays}d {span.Hours}h";
        if (span.TotalHours >= 1) return $"{(int)span.TotalHours}h {span.Minutes:00}m";
        if (span.TotalMinutes >= 1) return $"{(int)span.TotalMinutes}m {span.Seconds:00}s";

        return $"{(int)span.TotalSeconds}s";
    }

    public static string Summary(int count) => count switch
    {
        0 => NoStations,
        1 => "1 station connected.",
        _ => $"{count} stations connected.",
    };

    /// <summary>The whole strip as one line, or the empty sentence.</summary>
    public static string Text(IReadOnlyList<SessionLine> lines) =>
        lines.Count == 0 ? NoStations : string.Join("   ", lines.Select(l => l.Text));
}
