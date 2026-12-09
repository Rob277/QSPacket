using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Ports and links at global scope: the telnet console, AXUDP, and the NET/ROM timers and limits.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> LinksGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["AXIPUDP"] = (c, v, _) => c.AxipUdpEnabled = ParseBool(v),
            ["TELNET"] = (c, v, _) => c.TelnetEnabled = ParseBool(v),
            ["TELNETPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is >= 0 and <= 65535) c.TelnetPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid TELNETPORT: {v}", line, v));
            },
            ["TELNETBIND"] = (c, v, _) => c.TelnetBind = v.Trim(),
            ["NETROMONHF"] = (c, v, _) => c.NetRomOnHfEnabled = ParseBool(v),
            ["INP3"] = (c, v, _) => c.Inp3Enabled = ParseBool(v),
            ["NODESINTERVAL"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int m) && m > 0) c.NodesIntervalMinutes = m;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid NODESINTERVAL: {v}", line, v));
            },
            ["OBSINIT"] = (c, v, line) => c.NetRomObsInit = ParseQuality(v, "OBSINIT", line, c),
            ["OBSMIN"] = (c, v, line) => c.NetRomObsMin = ParseQuality(v, "OBSMIN", line, c),
            ["MINQUAL"] = (c, v, line) => c.NetRomMinQuality = ParseQuality(v, "MINQUAL", line, c),
            ["MAXNODES"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int n) && n > 0) c.NetRomMaxNodes = n;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid MAXNODES: {v}", line, v));
            },
            ["NODESPACLEN"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int n) && n > 0) c.NetRomNodesPacLen = n;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid NODESPACLEN: {v}", line, v));
            },
        };
}
