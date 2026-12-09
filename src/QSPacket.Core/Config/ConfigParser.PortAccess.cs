using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Port access and beacons: who may use a port, and what it transmits on a timer.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<PortConfig, string, int>> PortAccessHandlers() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["BAND"] = (p, v, line) =>
            {
                if (Enum.TryParse<PortBand>(v, ignoreCase: true, out var band))
                    p.Band = band;
                else
                    p.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Unknown BAND '{v}'; expected HF, VhfUhf or NonRadio. Keeping {p.Band}.",
                        line, v));
            },
            ["ALLOWRESTRICTEDCLASSES"] = (p, v, _) => p.AllowRestrictedClasses = ParseBool(v),
            ["ALLOWCALLS"] = (p, v, _) => p.AllowCallsigns = ParseCallsignList(v),
            ["DENYCALLS"] = (p, v, _) => p.DenyCallsigns = ParseCallsignList(v),
            ["BEACON"] = (p, v, _) => p.BeaconEnabled = ParseBool(v),
            ["BEACONTEXT"] = (p, v, _) => p.BeaconText = v,
            ["BEACONINTERVAL"] = (p, v, line) =>
            {
                if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out int m) && m >= 0)
                    p.BeaconIntervalMinutes = m;
                else
                    p.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, $"Invalid BEACONINTERVAL: {v}", line, v));
            },
            ["BEACONRADIO"] = (p, v, _) => p.BeaconRadioGroup = v.Trim(),
        };
}
