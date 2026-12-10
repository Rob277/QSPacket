using QSPacket.Core.Config;

namespace QSPacket.Core.Ports;

/// <summary>
/// One Mercury or Data2G channel as the node sees it: which port it is, which
/// modem, its role, and what it is doing.
/// </summary>
public sealed record VaraChannelInfo(
    int PortNum,
    string Id,
    string Program,
    string Role,
    VaraChannelStatus Status,
    string StateText);

/// <summary>
/// The rules for choosing a VARA channel for outbound work, and the words used
/// to show its state.
/// <para>
/// The rules live here, apart from the sockets and the windows, so the same
/// decision is made by the console's <c>C</c> command, by <c>FWD</c> and by the
/// status lines. A channel that is busy or down is never chosen: a VARA modem
/// carries one session at a time, and pretending otherwise would make the node
/// look connected when the modem has refused the call.
/// </para>
/// </summary>
public static class VaraChannels
{
    /// <summary>ACTIVE is the preferred channel; anything else is STANDBY.</summary>
    public static string RoleOf(PortConfig port) =>
        port.VaraRole.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase)
            ? "ACTIVE"
            : "STANDBY";

    /// <summary>The state in words, for a status line or a setup row.</summary>
    public static string StateWord(VaraChannelStatus status) => status switch
    {
        VaraChannelStatus.Listening => "listening",
        VaraChannelStatus.Busy => "busy on a session",
        VaraChannelStatus.Faulted => "faulted",
        _ => "down",
    };

    /// <summary>
    /// One line naming the channel, its role and its state, as a sysop reads it.
    /// </summary>
    public static string StateLine(PortConfig port, VaraChannelStatus status) =>
        $"{port.Id} (port {port.PortNum}, {RoleOf(port)}): {StateWord(status)}";

    public static VaraChannelInfo Describe(PortConfig port, VaraChannelStatus status) =>
        new(
            port.PortNum,
            port.Id,
            port.VaraProgram,
            RoleOf(port),
            status,
            StateLine(port, status));

    /// <summary>
    /// True while the channel can take a new outbound call. A modem in a
    /// session, or one that is down or faulted, cannot.
    /// </summary>
    public static bool CanCarry(VaraChannelStatus status) =>
        status == VaraChannelStatus.Listening;

    /// <summary>
    /// Picks the channel for an outbound connect or a forwarding poll.
    /// <para>
    /// The ACTIVE channel wins when it is listening. If it is busy, down or
    /// faulted, another listening channel is used and
    /// <paramref name="reason"/> says why. When no channel can carry the call,
    /// this returns null and the caller keeps its old behaviour.
    /// </para>
    /// </summary>
    public static PortConfig? ChooseForOutbound(
        IEnumerable<PortConfig> ports,
        Func<int, VaraChannelStatus> statusOf,
        out string reason)
    {
        var channels = ports
            .Where(p => PortTypes.IsVara(p.Type))
            .OrderBy(p => p.PortNum)
            .ToList();

        if (channels.Count == 0)
        {
            reason = "no VARA channel is configured";
            return null;
        }

        var active = channels.FirstOrDefault(p =>
            RoleOf(p) == "ACTIVE" && CanCarry(statusOf(p.PortNum)));

        if (active is not null)
        {
            reason = $"{active.Id} is the ACTIVE channel and is listening";
            return active;
        }

        var other = channels.FirstOrDefault(p => CanCarry(statusOf(p.PortNum)));

        if (other is not null)
        {
            reason = $"{other.Id} is listening; the ACTIVE channel cannot take the call";
            return other;
        }

        var preferred = channels.FirstOrDefault(p => RoleOf(p) == "ACTIVE") ?? channels[0];
        reason = $"{preferred.Id} is {StateWord(statusOf(preferred.PortNum))}";
        return null;
    }
}
