namespace QSPacket.Core.Ports;

/// <summary>
/// Port type names, in one place.
/// <para>
/// The factory, the parser's validation and the editors all have to agree on
/// which <c>TYPE=</c> values mean an AX.25-over-UDP link. Keeping that decision
/// here stops the four copies drifting apart.
/// </para>
/// </summary>
public static class PortTypes
{
    /// <summary>
    /// True for the AX.25-over-UDP link types. <c>AXIP</c> is accepted as a
    /// spelling of the same thing: AXIP proper (IP protocol 93) is not
    /// implemented, but BPQ configs use both names for a UDP link, and refusing
    /// the port outright would be less useful than opening it over UDP.
    /// </summary>
    public static bool IsUdpLink(string type) =>
        type.Equals("AXUDP", StringComparison.OrdinalIgnoreCase) ||
        type.Equals("AXIP", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True for a VARA channel: an HF link carried by Mercury or Data2G over
    /// their TCP control and data sockets. It is point-to-point, so it is not
    /// a KISS port and not a tunnel over IP.
    /// </summary>
    public static bool IsVara(string type) =>
        type.Equals("VARA", StringComparison.OrdinalIgnoreCase);
}
