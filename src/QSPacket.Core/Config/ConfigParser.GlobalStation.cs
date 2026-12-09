using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Station and identity: the call sign other stations see, and the session they meet.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> StationGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["NODECALL"] = (c, v, _) => c.NodeCall = v,
            ["NODEALIAS"] = (c, v, _) => c.NodeAlias = v,
            ["LOCATOR"] = (c, v, _) => c.Locator = v,
            ["MAPCOMMENT"] = (c, v, _) => c.MapComment = v,
            // The settings the Setup screens have always offered. Without a
            // directive the screen accepts a change, Save writes nothing, and
            // the next start brings the old value back.
            ["SYSOPPASSWORD"] = (c, v, _) => c.SysopPassword = v,
            // One line in the file, however many lines the sysop typed. Backslash
            // and newline are escaped, so a connect text keeps its blank lines.
            ["CONNECTTEXT"] = (c, v, _) => c.ConnectText = UnescapeText(v),
            ["IDLETIMEOUTMINUTES"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int minutes) && minutes is >= 0 and <= 1440)
                {
                    c.IdleTimeoutMinutes = minutes;
                }
                else
                {
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid IDLETIMEOUTMINUTES: {v}. Use minutes between 0 (no timeout) and 1440.",
                        line, v));
                }
            },
        };
}
