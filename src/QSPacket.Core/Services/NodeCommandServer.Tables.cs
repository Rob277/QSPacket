using System.IO;
using System.Text;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.NetRom.Transport;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using static QSPacket.Core.Services.LlmCommandService;

namespace QSPacket.Core.Services;

public sealed partial class NodeCommandServer
{
    private void SendInfo(StationContext context)
    {
        var identity = _runtime.Identity;

        Send(context, $"{identity.NodeCall}" +
                      (identity.NodeAlias.Length > 0 ? $" ({identity.NodeAlias})" : ""));

        if (identity.MapComment.Length > 0) Send(context, identity.MapComment);
        if (identity.Locator.Length > 0) Send(context, $"Locator {identity.Locator}");

        Send(context, $"Ports: {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} up");
        Send(context, $"Nodes: {_runtime.RoutingTable.NodeCount}, routes: {_runtime.RoutingTable.RouteCount}");
        SendPrompt(context);
    }

    private void SendNodes(StationContext context)
    {
        var nodes = _runtime.RoutingTable.Nodes
            .OrderByDescending(n => n.Quality)
            .ThenBy(n => n.Callsign, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (nodes.Count == 0)
        {
            Send(context, "No nodes known.");
            SendPrompt(context);
            return;
        }

        Send(context, "Callsign     Alias    Quality  Routes");
        foreach (var n in nodes.Take(30))
        {
            Send(context, $"{n.Callsign,-12} {Truncate(n.Alias, 7),-8} {n.Quality,-8} {n.Routes.Count}");
        }

        if (nodes.Count > 30)
            Send(context, $"... and {nodes.Count - 30} more.");

        SendPrompt(context);
    }

    private void SendRoutes(StationContext context)
    {
        var routes = _runtime.RoutingTable.AllRoutes
            .OrderByDescending(r => r.Quality)
            .ThenBy(r => r.DestinationCall, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (routes.Count == 0)
        {
            Send(context, "No routes known.");
            SendPrompt(context);
            return;
        }

        Send(context, "Destination  Via          Port  Quality  Age");
        foreach (var r in routes.Take(30))
        {
            Send(context, $"{r.DestinationCall,-12} {r.NeighbourCall,-12} {r.Port,-5} {r.Quality,-8} {r.ObsolescenceCount}");
        }

        if (routes.Count > 30)
            Send(context, $"... and {routes.Count - 30} more.");

        SendPrompt(context);
    }

    private void SendPorts(StationContext context)
    {
        var ports = _runtime.Ports;
        if (ports.Count == 0)
        {
            Send(context, "No ports are configured.");
            SendPrompt(context);
            return;
        }

        Send(context, "#  Name                 State  Quality  Frames RX");
        foreach (var p in ports.OrderBy(p => p.PortNum))
        {
            Send(context, $"{p.PortNum,-2} {Truncate(p.Id, 20),-20} {(p.IsActive ? "UP" : "DOWN"),-6} " +
                          $"{p.Quality,-8} {p.FramesRx}");
        }

        SendPrompt(context);
    }

    private void SendMheard(StationContext context, string? portFilter)
    {
        var entries = _runtime.Mheard.Entries;

        if (portFilter is not null && int.TryParse(portFilter, out int portNum))
            entries = _runtime.Mheard.ForPort(portNum).ToList();

        if (entries.Count == 0)
        {
            Send(context, "Nothing heard yet.");
            SendPrompt(context);
            return;
        }

        Send(context, "Callsign     Port  Heard     Frames  Signal");
        foreach (var m in entries.Take(25))
        {
            // An unmeasured signal shows as a dash, never as a fabricated
            // number. The dash is plain ASCII: AX.25 carries bytes, and a
            // multi-byte character would arrive mangled on a station decoding
            // as ASCII, which is what most packet terminals do.
            string signal = m.SignalLevelDbm is { } dbm ? $"{dbm:F0} dBm" : "-";

            Send(context, $"{m.Call,-12} {m.Port,-5} {m.LastHeard.LocalDateTime:HH:mm:ss}  " +
                          $"{m.FrameCount,-7} {signal}");
        }

        SendPrompt(context);
    }

    private void SendLinks(StationContext context)
    {
        var links = _runtime.Links;
        if (links.Count == 0)
        {
            Send(context, "No links are connected.");
            SendPrompt(context);
            return;
        }

        Send(context, "Remote       Port  State         Outstanding");
        foreach (var l in links)
            Send(context, $"{l.RemoteCall,-12} {l.Port,-5} {l.State,-13} {l.FramesOutstanding}");

        SendPrompt(context);
    }

    private void SendUsers(StationContext context)
    {
        var users = _runtime.Users;
        var console = ConsoleStations();

        if (users.Count == 0 && console.Count == 0)
        {
            Send(context, "No users are connected.");
            SendPrompt(context);
            return;
        }

        Send(context, "Callsign     Port    Mode      Role    Connected");
        foreach (var u in users)
        {
            Send(context, $"{u.Call,-12} {u.Port,-7} {u.Mode,-9} {u.Role,-7} {u.ConnectedAt.LocalDateTime:HH:mm:ss}");
        }

        foreach (var station in console)
        {
            Send(context, $"{station.Callsign,-12} {"telnet",-7} {"console",-9} {"user",-7} " +
                          $"{station.ConnectedAt.LocalDateTime:HH:mm:ss}");
        }

        SendPrompt(context);
    }

    private void SendStatus(StationContext context)
    {
        var stats = _runtime.Stats;

        Send(context, $"Uptime    : {FormatUptime(stats.Uptime)}");
        Send(context, $"Ports     : {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} up");
        Send(context, $"Users     : {_runtime.Users.Count + ConsoleStations().Count}");
        Send(context, $"Links     : {_runtime.Links.Count}");
        Send(context, $"Frames TX : {stats.TotalFramesTx}");
        Send(context, $"Frames RX : {stats.TotalFramesRx}");
        SendPrompt(context);
    }

    private void SendLicenseStatus(StationContext context)
    {
        var config = _config();
        Send(context, $"Callsign database mode: {config.CallsignDbMode}");
        SendPrompt(context);
    }

    private void HandleLookup(StationContext context, string[] parts)
    {
        if (parts.Length < 2)
        {
            Send(context, "Usage: LOOKUP <callsign>");
            SendPrompt(context);
            return;
        }

        if (LicenseLookup is null)
        {
            Send(context, "No licence database is available on this node.");
            SendPrompt(context);
            return;
        }

        string call = LicenseDatabase.Bare(parts[1]);
        var result = LicenseLookup(call);

        if (result is null || !result.Found)
        {
            Send(context, $"{call}: no licence record found.");
            SendPrompt(context);
            return;
        }

        var record = result.Record!;
        string location = LicenseDisplay.FormatLocation(record.City, record.State);

        Send(context, $"{record.Callsign}: {record.Class.ToDisplayName()} ({record.Status.ToDisplayName()})");
        if (location.Length > 0) Send(context, $"Location: {location}");
        if (record.IsClub && record.TrusteeCallsign is { Length: > 0 } trustee)
            Send(context, $"Club station, trustee {trustee}");

        SendPrompt(context);
    }

    private void HandleLicenseCheck(StationContext context, string[] parts)
    {
        if (!context.IsSysop)
        {
            Send(context, "That command requires sysop privilege.");
            SendPrompt(context);
            return;
        }

        if (parts.Length < 3 || !int.TryParse(parts[2], out int portNum))
        {
            Send(context, "Usage: LICCHECK <callsign> <port>");
            SendPrompt(context);
            return;
        }

        var port = _config().FindPort(portNum);
        if (port is null)
        {
            Send(context, $"No port {portNum} is configured.");
            SendPrompt(context);
            return;
        }

        if (AccessCheck is null)
        {
            Send(context, "No licence database is loaded, so no check can be made.");
            SendPrompt(context);
            return;
        }

        var decision = AccessCheck(LicenseDatabase.Bare(parts[1]), port);
        Send(context, $"{(decision.IsAllowed ? "ALLOW" : "DENY")}: {decision.Reason}");
        SendPrompt(context);
    }

    /// <summary>
    /// Supplied by the host so the server can answer licence questions without
    /// holding a database itself.
    /// </summary>
    public Func<string, LicenseLookupResult?>? LicenseLookup { get; set; }

    /// <summary>Supplied by the host for the sysop-only access check.</summary>
    public Func<string, PortConfig, AccessDecision>? AccessCheck { get; set; }
}
