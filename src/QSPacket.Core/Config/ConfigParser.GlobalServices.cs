using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Statistics and the web status page.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> ServicesGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["WEBPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int webPort) && webPort is >= 0 and <= 65535) c.WebStatusPort = webPort;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid WEBPORT: {v}", line, v));
            },
            ["WEBBIND"] = (c, v, _) => c.WebStatusBind = v.Trim(),
            ["WEBTOKEN"] = (c, v, _) => c.WebStatusToken = v.Trim(),
            // How many daily statistics days are kept. One line, because the
            // file it governs is one file and a retention is a single number.
            ["STATSRETENTION"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int days) && days is >= 0 and <= Node.StatisticsLimits.MaxRetentionDays)
                {
                    c.StatisticsRetentionDays = days;
                }
                else
                {
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid STATSRETENTION: {v}. Use days between 0 (today only) and {Node.StatisticsLimits.MaxRetentionDays}.",
                        line, v));
                }
            },
        };
}
