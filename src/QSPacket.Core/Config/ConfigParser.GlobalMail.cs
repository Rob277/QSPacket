using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Mail, forwarding and bulletins: Winlink and the CMS, the HF bearer, and the forward and expiry rules.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<QspacketConfig, string, int>> MailGlobals() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["WINLINKRMS"] = (c, v, _) => c.WinlinkRmsEnabled = ParseBool(v),
            ["RMSACCESSKEY"] = (c, v, _) => c.RmsAccessKey = v,
            ["CMSPASSWORD"] = (c, v, _) => c.CmsPassword = v,
            ["CMSHOST"] = (c, v, _) => c.CmsHost = v.Trim(),
            ["CMSPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535) c.CmsPort = port;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, $"Invalid CMSPORT: {v}", line, v));
            },
            ["CMSPOLL"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int minutes) && minutes is >= 0 and <= 1440)
                    c.CmsPollMinutes = minutes;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid CMSPOLL: {v}. Use minutes between 0 (off) and 1440.", line, v));
            },
            ["RMSTELNETPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is >= 0 and <= 65535) c.RmsTelnetPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid RMSTELNETPORT: {v}", line, v));
            },
            ["RMSTELNETBIND"] = (c, v, _) => c.RmsTelnetBind = v,
            ["RMSTELNETPASSWORD"] = (c, v, _) => c.RmsTelnetPassword = v,
            ["ARDOPENABLED"] = (c, v, _) => c.ArdopEnabled = ParseBool(v),
            ["ARDOPCALL"] = (c, v, _) => c.ArdopCallsign = v,
            ["ARDOPHOST"] = (c, v, _) => c.ArdopHost = v,
            ["ARDOPCMDPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535)
                    c.ArdopCommandPort = port;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, $"Invalid ARDOPCMDPORT: {v}", line, v));
            },
            ["ARDOPDATAPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535)
                    c.ArdopDataPort = port;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, $"Invalid ARDOPDATAPORT: {v}", line, v));
            },
            ["ARDOPBW"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int hz) && hz is 200 or 500 or 1000 or 2000)
                    c.ArdopBandwidth = hz;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid ARDOPBW: {v}. ARDOP's ARQ bandwidth is 200, 500, 1000 or 2000 Hz.",
                        line, v));
            },
            ["ARDOPBUSYBLOCK"] = (c, v, _) => c.ArdopBusyBlock = ParseBool(v),
            ["ARDOPMODEM"] = (c, v, line) =>
            {
                string modem = v.Trim().ToUpperInvariant();
                if (modem is "EXTERNAL" or "INTERNAL") c.ArdopModem = modem;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid ARDOPMODEM: {v}. Use EXTERNAL for ardopcf or INTERNAL for the built-in modem.",
                        line, v));
            },
            ["ARDOPCAPTURE"] = (c, v, _) => c.ArdopCapture = v.Trim(),
            ["ARDOPPLAYBACK"] = (c, v, _) => c.ArdopPlayback = v.Trim(),
            ["ARDOPPTT"] = (c, v, line) =>
            {
                string ptt = v.Trim().ToUpperInvariant();
                if (ptt is "VOX" or "RTS" or "DTR") c.ArdopPtt = ptt;
                else
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid ARDOPPTT: {v}. Use VOX, RTS or DTR.", line, v));
            },
            ["ARDOPPTTPORT"] = (c, v, _) => c.ArdopPttPort = v.Trim(),
            ["ARDOPGRID"] = (c, v, _) => c.ArdopGrid = v.Trim().ToUpperInvariant(),
            // One line per peer: FORWARD=CALL[,PERSONAL][,PORT]. A repeated
            // directive, so the layout writer cannot compare it as a single
            // value; it is skipped there and written from the list instead.
            ["FORWARD"] = (c, v, line) =>
            {
                string[] parts = v.Split(',', StringSplitOptions.TrimEntries);
                string call = parts.Length > 0 ? parts[0].Trim().ToUpperInvariant() : "";

                if (call.Length == 0)
                {
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, "FORWARD needs a callsign.", line, v));
                    return;
                }

                bool personal = false;
                int port = 0;
                int peerInterval = 0;
                int windowStart = 0;
                int windowEnd = 0;
                int retryLimit = 0;

                foreach (string part in parts.Skip(1))
                {
                    if (part.Equals("PERSONAL", StringComparison.OrdinalIgnoreCase) ||
                        part.Equals("YES", StringComparison.OrdinalIgnoreCase))
                    {
                        personal = true;
                    }
                    else if (part.StartsWith("INTERVAL=", StringComparison.OrdinalIgnoreCase)
                             && int.TryParse(part[9..], out int interval)
                             && interval is >= 0 and <= Bbs.ForwardPolicies.MaxIntervalMinutes)
                    {
                        peerInterval = interval;
                    }
                    else if (part.StartsWith("RETRY=", StringComparison.OrdinalIgnoreCase)
                             && int.TryParse(part[6..], out int retry)
                             && retry is >= 1 and <= Bbs.ForwardPolicies.MaxRetryLimit)
                    {
                        retryLimit = retry;
                    }
                    else if (part.StartsWith("WINDOW=", StringComparison.OrdinalIgnoreCase)
                             && TryParseWindow(part[7..], out int start, out int end))
                    {
                        windowStart = start;
                        windowEnd = end;
                    }
                    else if (int.TryParse(part, out int number) && number is >= 0 and <= 64)
                    {
                        port = number;
                    }
                    else if (part.Length > 0)
                    {
                        c.Diagnostics.Add(new ConfigDiagnostic(
                            DiagnosticSeverity.Warning,
                            $"FORWARD {call}: did not understand '{part}' " +
                            "(expected PERSONAL, a port number, INTERVAL=, RETRY= or WINDOW=hh-hh).",
                            line, v));
                    }
                }

                if (c.ForwardPeers.Any(p =>
                        p.Callsign.Equals(call, StringComparison.OrdinalIgnoreCase)))
                {
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, $"FORWARD {call} is listed twice; the first is used.", line, v));
                    return;
                }

                c.ForwardPeers.Add(new ForwardPeerConfig
                {
                    Callsign = call,
                    ForwardPersonalMail = personal,
                    PortNum = port,
                    ForwardIntervalMinutes = peerInterval,
                    WindowStartHour = windowStart,
                    WindowEndHour = windowEnd,
                    RetryLimit = retryLimit,
                });
            },
            // How often the node forwards by itself. Zero keeps forwarding to
            // the FWD command, which is the default: nothing moves without a
            // sysop asking for it.
            ["FORWARDINTERVAL"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int minutes) && minutes is >= 0 and <= 1440)
                {
                    c.ForwardIntervalMinutes = minutes;
                }
                else
                {
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid FORWARDINTERVAL: {v}. Use minutes between 0 (off) and 1440.",
                        line, v));
                }
            },
            // How long mail is kept. Zero keeps everything: deleting a message
            // is the one irreversible thing here, so it is off until asked for.
            ["MAILEXPIRY"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int days) && days is >= 0 and <= Bbs.MailHousekeeping.MaxDays)
                {
                    c.MailExpiryDays = days;
                }
                else
                {
                    c.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning,
                        $"Invalid MAILEXPIRY: {v}. Use days between 0 (off) and {Bbs.MailHousekeeping.MaxDays}.",
                        line, v));
                }
            },
            // Per-area expiry for bulletins: AREAEXPIRY=GENERAL,30|LOCAL,90.
            // A pipe, not a semicolon: a semicolon starts a comment in this file.
            // One line rather than one per area, so a config diff can show a
            // change to the whole set in one place.
            ["AREAEXPIRY"] = (c, v, line) =>
            {
                foreach (string part in v.Split('|', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    int comma = part.LastIndexOf(',');
                    string name = comma > 0 ? part[..comma].Trim().ToUpperInvariant() : "";
                    string number = comma > 0 ? part[(comma + 1)..].Trim() : "";

                    var (nameOk, nameError) = Bbs.MailHousekeeping.ValidateAreaName(name);
                    if (!nameOk || !int.TryParse(number, out int days) ||
                        !Bbs.MailHousekeeping.ValidateDays(days).Ok || days == 0)
                    {
                        c.Diagnostics.Add(new ConfigDiagnostic(
                            DiagnosticSeverity.Warning,
                            $"Invalid AREAEXPIRY part '{part}'. Use AREA,DAYS with days 1 to {Bbs.MailHousekeeping.MaxDays}." +
                            (nameError is null ? "" : " " + nameError),
                            line, part));
                        continue;
                    }

                    if (c.AreaExpiries.Any(a => string.Equals(a.Area, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        c.Diagnostics.Add(new ConfigDiagnostic(
                            DiagnosticSeverity.Warning, $"AREAEXPIRY {name} is listed twice; the first is used.", line, part));
                        continue;
                    }

                    c.AreaExpiries.Add(new AreaExpiryConfig { Area = name, Days = days });
                }
            },
        };
}
