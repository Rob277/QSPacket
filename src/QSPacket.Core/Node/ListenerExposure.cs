using System.Net;

namespace QSPacket.Core.Node;

/// <summary>
/// Names a listener that is reachable from outside this computer.
/// <para>
/// Every listener starts on loopback, so a sysop who never changes an address
/// has nothing open. When an address does change, the node has to say which
/// listener is now exposed and what it lets a stranger do, at the moment it
/// opens - not in a manual nobody reads. The host's log also reaches the
/// runtime feed, so the warning stays findable after the console scrolls past.
/// </para>
/// </summary>
public static class ListenerExposure
{
    /// <summary>True for an address only this computer can reach.</summary>
    public static bool IsLoopback(IPAddress bind) => IPAddress.IsLoopback(bind);

    /// <summary>
    /// A warning sentence for a listener outside loopback, or null when the
    /// listener is on loopback and needs no line.
    /// </summary>
    /// <param name="name">What the listener is, as the sysop named it in Setup.</param>
    /// <param name="bind">The address it bound.</param>
    /// <param name="port">The port it bound.</param>
    /// <param name="detail">What a caller who reaches it can do.</param>
    public static string? Warning(string name, IPAddress bind, int port, string detail)
    {
        if (IsLoopback(bind)) return null;

        string sentence = $"{name} is reachable from the network on {bind}:{port}.";
        return string.IsNullOrWhiteSpace(detail) ? sentence : sentence + " " + detail;
    }
}
