namespace QSPacket.Core.Bbs;

/// <summary>
/// Comparing BBS callsigns. A mailbox is often reached on a service SSID, and
/// operators write their home BBS with or without one, so a bare call and the
/// same call with any SSID mean the same board.
/// </summary>
public static class BbsCalls
{
    /// <summary>The call without its SSID: GB7TST-1 becomes GB7TST.</summary>
    public static string BaseCall(string callsign)
    {
        int dash = callsign.IndexOf('-');
        return dash > 0 ? callsign[..dash] : callsign;
    }

    /// <summary>Whether two callsigns name the same board, ignoring SSIDs.</summary>
    public static bool SameBoard(string left, string right) =>
        BaseCall(left).Equals(BaseCall(right), StringComparison.OrdinalIgnoreCase);
}
