using QSPacket.Core.Config;

namespace QSPacket.Core.Ports;

/// <summary>
/// Computes beacon transmit staggering for ports that share one radio, so two
/// ports on the same transmitter never key up at the same instant.
/// <para>
/// The schedule is pure data: it returns, for each port, the number of seconds
/// to wait before the first beacon and between subsequent beacons' offsets.
/// The caller (a beacon service, when wired) applies these offsets to its
/// timers. Ports on different radios (or in different radio groups) are not
/// staggered against each other.
/// </para>
/// </summary>
public static class BeaconScheduler
{
    /// <summary>Default gap between two ports sharing one radio.</summary>
    public const int DefaultStaggerSeconds = 30;

    /// <summary>
    /// Returns the stagger offset, in seconds, for each port that has a beacon
    /// enabled. Ports sharing a radio group are spread across the group's
    /// interval; ports on their own radio get zero.
    /// </summary>
    public static IReadOnlyDictionary<int, int> ComputeStagger(
        IEnumerable<PortConfig> ports, int staggerSeconds = DefaultStaggerSeconds)
    {
        var result = new Dictionary<int, int>();

        // Group enabled-beacon ports by their radio group. An empty group means
        // "own radio": never staggered against anything.
        var groups = ports
            .Where(p => p.BeaconEnabled && p.BeaconIntervalMinutes > 0 && !PortTypes.IsVara(p.Type))
            .GroupBy(p => p.BeaconRadioGroup, StringComparer.Ordinal);

        foreach (var group in groups)
        {
            if (string.IsNullOrEmpty(group.Key))
            {
                foreach (var p in group) result[p.PortNum] = 0;
                continue;
            }

            int i = 0;
            foreach (var p in group.OrderBy(p => p.PortNum))
            {
                result[p.PortNum] = i * staggerSeconds;
                i++;
            }
        }

        return result;
    }

    /// <summary>
    /// True when two ports share a radio group and at least one has a beacon
    /// enabled, i.e. their beacons must be staggered.
    /// </summary>
    public static bool ShareRadio(PortConfig a, PortConfig b) =>
        !string.IsNullOrEmpty(a.BeaconRadioGroup) &&
        string.Equals(a.BeaconRadioGroup, b.BeaconRadioGroup, StringComparison.Ordinal);
}