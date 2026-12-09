namespace QSPacket.Core.Node;

/// <summary>
/// One short fact for the status bar, with a colour hint.
/// <para>
/// The status bar is read in a glance from across the room, so a chip says the
/// state as words: "2 of 12 down" rather than a number with no unit, and "no
/// stations" rather than a zero.
/// </para>
/// </summary>
public sealed record StatusChip(string Text, bool IsWarning)
{
    /// <summary>The fact on its own, for a test that does not care about colour.</summary>
    public override string ToString() => Text;
}

public static class StatusChips
{
    public static StatusChip Ports(int up, int total) => total switch
    {
        0 => new StatusChip("no ports configured", true),
        _ when up == total => new StatusChip(total == 1 ? "port up" : $"{total} ports up", false),
        _ => new StatusChip($"{total - up} of {total} down", true),
    };

    public static StatusChip Sessions(int count) => count switch
    {
        0 => new StatusChip("no stations", false),
        1 => new StatusChip("1 station", false),
        _ => new StatusChip($"{count} stations", false),
    };

    public static StatusChip Forwards(int pending) => pending switch
    {
        0 => new StatusChip("no mail waiting", false),
        1 => new StatusChip("1 message waiting", false),
        _ => new StatusChip($"{pending} messages waiting", false),
    };

    /// <summary>
    /// The chips in reading order: the radios first, then who is on, then the
    /// queue. A sysop looks along the same line every time.
    /// </summary>
    public static IReadOnlyList<StatusChip> Build(int up, int total, int sessions, int pending) =>
        [Ports(up, total), Sessions(sessions), Forwards(pending)];
}
