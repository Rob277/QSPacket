using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Internet services: APRS-IS, the DX cluster, the node map and SNMP.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> NetworkGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["APRSISGATE"] = (c, v, _) => c.AprsIsGateEnabled = ParseBool(v),
            ["APRSISHOST"] = (c, v, _) => c.AprsIsHost = v.Trim(),
            ["APRSISNETPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535) c.AprsIsPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid APRSISNETPORT: {v}", line, v));
            },
            ["APRSISFILTER"] = (c, v, _) => c.AprsIsFilter = v.Trim(),
            ["APRSISRFPORT"] = (c, v, line) =>
            {
                // Zero is the honest default: a gateway with no port to gate on
                // is not gating anything, and the startup log says so.
                if (int.TryParse(v, out int port) && port is >= 0 and <= 64) c.AprsRfPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid APRSISRFPORT: {v}", line, v));
            },
            // The internet gateway never had a service behind it, so the
            // directive is gone rather than kept as an inert switch. A
            // configuration carried over from before is told once, and the line
            // is not written back.
            ["INTERNETGATEWAY"] = (c, v, line) =>
            {
                if (ParseBool(v))
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        "INTERNETGATEWAY has been removed: no service implements IP over AX.25, " +
                        "so the line is ignored and will not be written back.",
                        line, v));
            },
            ["DXCLUSTER"] = (c, v, _) => c.DxClusterEnabled = ParseBool(v),
            ["DXCLUSTERHOST"] = (c, v, _) => c.DxClusterHost = v,
            ["DXCLUSTERPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535) c.DxClusterPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid DXCLUSTERPORT: {v}", line, v));
            },
            ["NODEMAP"] = (c, v, _) => c.NodeMapEnabled = ParseBool(v),
            ["NODEMAPSERVER"] = (c, v, _) => c.NodeMapServer = v.Trim(),
            ["NODEMAPPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535) c.NodeMapPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid NODEMAPPORT: {v}", line, v));
            },
            ["NODEMAPINTERVAL"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int minutes) && minutes is >= 1 and <= 1440)
                    c.NodeMapIntervalMinutes = minutes;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning,
                    $"Invalid NODEMAPINTERVAL: {v}. Use minutes between 1 and 1440.", line, v));
            },
            ["SNMP"] = (c, v, _) => c.SnmpEnabled = ParseBool(v),
            ["SNMPPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535) c.SnmpPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid SNMPPORT: {v}", line, v));
            },
            ["SNMPBIND"] = (c, v, _) => c.SnmpBind = v.Trim(),
            ["SNMPCOMMUNITY"] = (c, v, _) => c.SnmpCommunity = v.Trim(),
        };
}
