namespace QSPacket.Core.Aprs;

/// <summary>
/// The positions the gateway has seen lately, keyed by call sign.
/// <para>
/// The APRS bridge gated packets and kept nothing, so a map had nothing to draw.
/// This keeps the last position of each station, bounded, and forgets one that
/// has not been heard for a day: a station that moved yesterday should not sit
/// at yesterday's square as though it were still there.
/// </para>
/// </summary>
public sealed class AprsPositionStore
{
    /// <summary>How many stations are remembered. Older hears roll off.</summary>
    public int Capacity { get; init; } = 200;

    /// <summary>How long a position stays worth drawing.</summary>
    public TimeSpan MaxAge { get; init; } = TimeSpan.FromHours(24);

    private readonly Dictionary<string, AprsPosition> _positions =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _gate = new();

    /// <summary>Records one packet if it carries a position this code understands.</summary>
    public bool Record(AprsPacket packet, DateTimeOffset at)
    {
        if (!AprsPosition.TryParse(packet, at, out AprsPosition position)) return false;

        lock (_gate)
        {
            // A station heard again replaces its own point; nothing else moves.
            _positions[position.Call] = position;

            if (_positions.Count > Capacity) TrimOldest();

            return true;
        }
    }

    /// <summary>
    /// The positions still worth drawing, newest first. Expired entries are
    /// dropped here so a store left running for days does not grow.
    /// </summary>
    public IReadOnlyList<AprsPosition> Snapshot(DateTimeOffset now)
    {
        lock (_gate)
        {
            List<AprsPosition> live = _positions.Values
                .Where(p => now - p.At <= MaxAge)
                .OrderByDescending(p => p.At)
                .ToList();

            foreach (AprsPosition gone in _positions.Values.Where(p => now - p.At > MaxAge).ToList())
                _positions.Remove(gone.Call);

            return live;
        }
    }

    /// <summary>How many positions are held, expired or not.</summary>
    public int Count
    {
        get { lock (_gate) return _positions.Count; }
    }

    private void TrimOldest()
    {
        while (_positions.Count > Capacity)
        {
            KeyValuePair<string, AprsPosition> oldest = _positions
                .OrderBy(pair => pair.Value.At)
                .First();

            _positions.Remove(oldest.Key);
        }
    }
}
