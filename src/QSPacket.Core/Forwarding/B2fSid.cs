namespace QSPacket.Core.Forwarding;

/// <summary>
/// The SID flags this node puts on the wire.
/// <para>
/// Packet.Fbb builds a SID from <c>OfferB2</c> as <c>B12</c>: the B1 flag plus a
/// digit. That reads as "B1, and 2" to code that understands the flags as
/// tokens, but a Winlink client does not parse them that way: Pat and wl2k-go
/// require the literal substring <c>B2</c> to accept a peer as B2F-capable, and
/// <c>B12</c> does not contain it. A real Pat client therefore hangs up on the
/// gateway's own SID. We advertise B2 only - B1 mail is refused elsewhere in
/// this host - so this rewrites the generated line to the flags a Winlink client
/// expects.
/// </para>
/// </summary>
public static class B2fSid
{
    /// <summary>The flags advertised by this node.</summary>
    public const string Flags = "B2FHM$";

    /// <summary>
    /// Rewrites a generated SID line to <c>[author-version-B2FHM$]</c>, leaving
    /// anything that is not a SID alone.
    /// </summary>
    public static string Line(string line)
    {
        if (!line.StartsWith('[') || !line.EndsWith(']')) return line;

        int flags = line.LastIndexOf('-');
        if (flags < 0 || flags == line.Length - 2) return line;

        return line[..(flags + 1)] + Flags + "]";
    }
}
