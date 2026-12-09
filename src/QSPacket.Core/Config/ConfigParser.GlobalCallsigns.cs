using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Callsign database and licence lookups.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> CallsignsGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["CALLSIGNDBMODE"] = (c, v, line) =>
            {
                if (Enum.TryParse<CallsignDbMode>(v, ignoreCase: true, out var mode))
                    c.CallsignDbMode = mode;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Unknown CALLSIGNDBMODE '{v}'; expected one of " +
                        $"{string.Join(", ", Enum.GetNames<CallsignDbMode>())}. Keeping {c.CallsignDbMode}.",
                        line, v));
            },
            ["CALLSIGNDBREFRESH"] = (c, v, line) =>
            {
                // Backwards compatible: old configs store a boolean (weekly on/off).
                // A truthy value means the traditional weekly (7-day) refresh;
                // otherwise the value is read as a number of days (0 = off).
                string trimmed = v.Trim();
                if (trimmed.Equals("1", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("Y", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("YES", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("TRUE", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("ON", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("ENABLE", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("ENABLED", StringComparison.OrdinalIgnoreCase))
                {
                    c.CallsignDbRefreshIntervalDays = 7;
                    return;
                }
                if (trimmed.Equals("0", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("N", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("NO", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("FALSE", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Equals("OFF", StringComparison.OrdinalIgnoreCase) ||
                    trimmed.Length == 0)
                {
                    c.CallsignDbRefreshIntervalDays = 0;
                    return;
                }
                if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int days) && days >= 0)
                    c.CallsignDbRefreshIntervalDays = days;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, $"Invalid CALLSIGNDBREFRESH: {v}", line, v));
            },
            ["CALLSIGNDBLOOKUP"] = (c, v, _) => c.CallsignDbOnDemandLookupEnabled = ParseBool(v),
        };
}
