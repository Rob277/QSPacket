namespace QSPacket.Core.Internet;

/// <summary>
/// What the RMS application can honestly say today.
/// <para>
/// Winlink needs two things from outside this node before it can pass a single
/// message: an active Winlink account for the gateway callsign, and an access
/// key issued by the Winlink team. Neither can be invented here, and a gateway
/// that answers and then quietly drops mail is worse than one that explains
/// what it is waiting for. So the application reports its own readiness and
/// the exact steps, and changes its answer as each one is done.
/// </para>
/// </summary>
public static class RmsSetup
{
    /// <summary>The config directive the access key belongs in.</summary>
    public const string AccessKeyDirective = "RMSACCESSKEY";

    /// <summary>
    /// The lines a station dialling the RMS callsign sees.
    /// </summary>
    /// <param name="callsign">The gateway callsign, as configured.</param>
    /// <param name="enabled">The WINLINKRMS switch.</param>
    /// <param name="hasAccessKey">Whether an access key has been entered.</param>
    /// <param name="p2pReady">
    /// Whether the packet (peer-to-peer) gateway is running. That part needs no
    /// key from anyone: two B2F clients can exchange mail directly.
    /// </param>
    public static IReadOnlyList<string> Status(
        string callsign, bool enabled, bool hasAccessKey, bool p2pReady = false)
    {
        var lines = new List<string>();

        if (callsign.Length == 0)
        {
            lines.Add("No RMS gateway callsign is configured.");
            lines.Add("Give this application a callsign in File > Applications and switch it on.");
            return lines;
        }

        lines.Add($"Winlink RMS gateway for {callsign}.");

        if (!enabled)
        {
            lines.Add("The gateway is switched off. Setup > Network > Winlink RMS turns it on.");
            return lines;
        }

        if (p2pReady)
        {
            lines.Add("Packet (peer-to-peer) B2F is running: Winlink Express, Pat and");
            lines.Add("Paclink can connect here and exchange mail with this node directly.");
            lines.Add("No Winlink key is needed for this: the key below is only for the CMS link.");
            lines.Add("Mail for an internet address is held here, not relayed: the CMS link is not built.");
        }
        else
        {
            lines.Add("Message transfer is not running yet: this node cannot reach the Winlink CMS.");
        }

        lines.Add("To reach the Winlink CMS as a gateway:");
        lines.Add($"  1. Winlink account for {callsign} (winlink.org)");
        lines.Add("  2. Access key from the Winlink Development Team");
        lines.Add($"  3. Put it in Setup > Network, or {AccessKeyDirective}= in the configuration");
        lines.Add($"  4. Ask Winlink to authorise {callsign} as a gateway");
        lines.Add("  5. Leave this application switched on and answering");

        lines.Add(hasAccessKey
            ? "Access key: present. The remaining step is the CMS transfer itself, which is not built."
            : p2pReady
                ? "Access key: not set. Packet mail still flows; only the CMS link waits for it."
                : "Access key: not set. Nothing else can happen until it is.");

        return lines;
    }
}
