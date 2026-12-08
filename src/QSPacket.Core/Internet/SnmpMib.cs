namespace QSPacket.Core.Internet;

/// <summary>What kind of value an object holds, and therefore how it is encoded.</summary>
public enum SnmpValueKind
{
    Integer,
    OctetString,
    TimeTicks,
    Counter32,
}

/// <summary>A value on the agent's table. Numbers carry counters and ticks; text carries strings.</summary>
public sealed record SnmpValue(SnmpValueKind Kind, long Number = 0, string Text = "")
{
    public static SnmpValue OfText(string text) => new(SnmpValueKind.OctetString, Text: text ?? "");

    public static SnmpValue OfInteger(long value) => new(SnmpValueKind.Integer, value);

    public static SnmpValue OfTimeTicks(long ticks) => new(SnmpValueKind.TimeTicks, ticks);

    public static SnmpValue OfCounter(long count) => new(SnmpValueKind.Counter32, count);
}

/// <summary>One object in the agent's table: its OID and its current value.</summary>
public sealed record SnmpObject(int[] Oid, SnmpValue Value);

/// <summary>
/// A port as the agent reports it. The octet counts are the node's own frame
/// totals, which is exactly what ifInOctets and ifOutOctets mean.
/// </summary>
public sealed record SnmpPort(
    int Index,
    string Description,
    bool Up,
    ulong OctetsIn,
    ulong OctetsOut,
    ulong PacketsIn = 0,
    ulong PacketsOut = 0);

/// <summary>
/// The live state the agent answers from.
/// <para>
/// This is a plain snapshot, not a reference to the running node: the agent
/// then has no opinion about how the node is built, and a test can supply a
/// table without starting radios.
/// </para>
/// </summary>
public sealed record SnmpSnapshot(
    string NodeCall,
    string Alias,
    string Description,
    string Contact,
    string Location,
    TimeSpan Uptime,
    IReadOnlyList<SnmpPort> Ports);

/// <summary>
/// The agent's object table: MIB-II's system group and the interfaces group.
/// <para>
/// Nothing here is invented. The system group identifies the node, and the
/// interfaces group is the standard place to put per-port counters, so a
/// monitoring system reads them with no private MIB to install.
/// </para>
/// <para>
/// Two MIB-II objects are deliberately absent. <c>sysObjectID</c> names the
/// product by an enterprise arc, and this project has no IANA enterprise
/// number, so any value would be made up. <c>ifInUcastPkts</c> and
/// <c>ifOutUcastPkts</c> count unicast packets only; the node knows its frame
/// totals but not how they split, and a total reported as unicast would be a
/// lie a manager cannot detect. The octet counters carry the traffic volume
/// instead, and <see cref="SnmpPort.PacketsIn"/> is kept for a future object
/// that can state it honestly.
/// </para>
/// </summary>
public static class SnmpMib
{
    /// <summary>OID of sysDescr, the first object in the table.</summary>
    public static readonly int[] SysDescr = [1, 3, 6, 1, 2, 1, 1, 1, 0];

    /// <summary>OID of sysUpTime.</summary>
    public static readonly int[] SysUpTime = [1, 3, 6, 1, 2, 1, 1, 3, 0];

    /// <summary>OID of ifNumber, the count of ports.</summary>
    public static readonly int[] IfNumber = [1, 3, 6, 1, 2, 1, 2, 1, 0];

    /// <summary>
    /// Builds the table from a snapshot, sorted the way GETNEXT must walk it.
    /// The ordering is numeric by arc, which is why 1.3.6.1.2.1.2.2.1.8.2 comes
    /// before 1.3.6.1.2.1.2.2.1.10.2: 8 sorts before 10 even though "8" is the
    /// shorter string.
    /// </summary>
    public static IReadOnlyList<SnmpObject> Build(SnmpSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var objects = new List<SnmpObject>
        {
            new([1, 3, 6, 1, 2, 1, 1, 1, 0],
                SnmpValue.OfText(snapshot.Description.Length > 0
                    ? snapshot.Description
                    : "QSPacket packet radio node")),
            new([1, 3, 6, 1, 2, 1, 1, 3, 0], SnmpValue.OfTimeTicks(Ticks(snapshot.Uptime))),
            new([1, 3, 6, 1, 2, 1, 1, 4, 0], SnmpValue.OfText(snapshot.Contact)),
            new([1, 3, 6, 1, 2, 1, 1, 5, 0],
                SnmpValue.OfText(snapshot.Alias.Length > 0 ? snapshot.Alias : snapshot.NodeCall)),
            new([1, 3, 6, 1, 2, 1, 1, 6, 0], SnmpValue.OfText(snapshot.Location)),
            new([1, 3, 6, 1, 2, 1, 2, 1, 0], SnmpValue.OfInteger(snapshot.Ports.Count)),
        };

        foreach (var port in snapshot.Ports)
        {
            // A port index of zero would collide with ifNumber's own ".0";
            // the caller's numbering is kept, and anything unusable is skipped
            // rather than renumbered behind its back.
            if (port.Index <= 0) continue;

            objects.Add(new SnmpObject(
                [1, 3, 6, 1, 2, 1, 2, 2, 1, 1, port.Index], SnmpValue.OfInteger(port.Index)));
            objects.Add(new SnmpObject(
                [1, 3, 6, 1, 2, 1, 2, 2, 1, 2, port.Index],
                SnmpValue.OfText(port.Description.Length > 0 ? port.Description : $"port {port.Index}")));
            objects.Add(new SnmpObject(
                [1, 3, 6, 1, 2, 1, 2, 2, 1, 8, port.Index],
                SnmpValue.OfInteger(port.Up ? 1 : 2)));
            objects.Add(new SnmpObject(
                [1, 3, 6, 1, 2, 1, 2, 2, 1, 10, port.Index],
                SnmpValue.OfCounter(unchecked((long)port.OctetsIn))));
            objects.Add(new SnmpObject(
                [1, 3, 6, 1, 2, 1, 2, 2, 1, 16, port.Index],
                SnmpValue.OfCounter(unchecked((long)port.OctetsOut))));
        }

        objects.Sort((left, right) => CompareOid(left.Oid, right.Oid));

        return objects;
    }

    /// <summary>The object at exactly this OID, or null.</summary>
    public static SnmpObject? Get(IReadOnlyList<SnmpObject> table, IReadOnlyList<int> oid)
    {
        foreach (var item in table)
            if (CompareOid(item.Oid, oid) == 0) return item;

        return null;
    }

    /// <summary>
    /// The object after this OID in lexicographic order, or null at the end of
    /// the table. The empty OID starts a walk.
    /// </summary>
    public static SnmpObject? Next(IReadOnlyList<SnmpObject> table, IReadOnlyList<int> oid)
    {
        foreach (var item in table)
            if (CompareOid(item.Oid, oid) > 0) return item;

        return null;
    }

    /// <summary>Numeric OID order: arc by arc, and a shorter prefix sorts first.</summary>
    public static int CompareOid(IReadOnlyList<int> left, IReadOnlyList<int> right)
    {
        int shared = Math.Min(left.Count, right.Count);

        for (int i = 0; i < shared; i++)
            if (left[i] != right[i]) return left[i] < right[i] ? -1 : 1;

        return left.Count.CompareTo(right.Count);
    }

    /// <summary>
    /// Uptime in hundredths of a second, the unit sysUpTime is defined in.
    /// A node up for longer than 497 days is reported at the 32-bit maximum
    /// rather than wrapped, so a monitor sees a large steady value instead of
    /// a counter that appears to have reset.
    /// </summary>
    private static long Ticks(TimeSpan uptime)
    {
        double hundredths = uptime.TotalSeconds * 100.0;

        if (double.IsNaN(hundredths) || hundredths <= 0) return 0;
        if (hundredths >= uint.MaxValue) return uint.MaxValue;

        return (long)hundredths;
    }
}
