namespace QSPacket.Core.Internet;

/// <summary>
/// What the RMS application can honestly say today.
/// <para>
/// Winlink needs two things from outside this node before it can pass a single
/// message: an active Winlink account for the gateway callsign, and the
/// gateway account's Winlink password for the CMS secure login (plus the
/// team's authorisation to act as a gateway). None can be invented here, and a
/// gateway that answers and then quietly drops mail is worse than one that
/// explains what it is waiting for. So the application reports its own
/// readiness and the exact steps, and changes its answer as each one is done.
/// </para>
/// </summary>
public static class RmsSetup
{
    /// <summary>The config directive the CMS password belongs in.</summary>
    public const string CmsPasswordDirective = "CMSPASSWORD";

    /// <summary>
    /// The lines a station dialling the RMS callsign sees.
    /// </summary>
    /// <param name="callsign">The gateway callsign, as configured.</param>
    /// <param name="enabled">The WINLINKRMS switch.</param>
    /// <param name="hasCmsPassword">Whether the CMS password has been entered.</param>
    /// <param name="p2pReady">
    /// Whether the packet (peer-to-peer) gateway is running. That part needs no
    /// key from anyone: two B2F clients can exchange mail directly.
    /// </param>
    /// <param name="cmsReady">
    /// Whether the CMS relay is configured and running. It needs both the
    /// credential and a poll interval.
    /// </param>
    public static IReadOnlyList<string> Status(
        string callsign, bool enabled, bool hasCmsPassword, bool p2pReady = false,
        bool cmsReady = false)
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
            lines.Add("No Winlink password is needed for this: the password is only for the CMS link.");
            lines.Add(cmsReady
                ? "Internet mail is exchanged with the CMS by the running relay."
                : "Mail for an internet address is held here until a CMS relay is configured.");
        }
        else
        {
            lines.Add("Message transfer is not running yet: this node cannot reach the Winlink CMS.");
        }

        lines.Add("To reach the Winlink CMS as a gateway:");
        lines.Add($"  1. Winlink account for {callsign} (winlink.org)");
        lines.Add("  2. The account's Winlink password (the same one WebMail uses)");
        lines.Add($"  3. Put it in Setup > Network, or {CmsPasswordDirective}= in the configuration");
        lines.Add($"  4. Ask Winlink to authorise {callsign} as a gateway");
        lines.Add("  5. Leave this application switched on and answering");

        lines.Add(hasCmsPassword
            ? cmsReady
                ? "CMS password: present. The CMS relay is running."
                : "CMS password: present. Set CMSPOLL to exchange mail with the CMS."
            : p2pReady
                ? "CMS password: not set. Packet mail still flows; only the CMS link waits for it."
                : "CMS password: not set. Nothing else can happen until it is.");

        return lines;
    }
}
