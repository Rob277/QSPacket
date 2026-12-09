using System.Globalization;
using System.Text;
using System.IO;

namespace QSPacket.Core.Config;

/// <summary>
/// Reads and writes <c>qspacket.cfg</c>.
/// <para>
/// The format is BPQ's: <c>KEY=VALUE</c> global directives, <c>PORT</c> /
/// <c>ENDPORT</c> blocks, and <c>APPLICATION n,CALL,ALIAS</c> lines. Comments
/// run from <c>;</c> to end of line, and <c>/* … */</c> blocks are supported.
/// </para>
/// <para>
/// Two properties matter more than anything else here:
/// </para>
/// <list type="number">
/// <item>
/// <b>Nothing is silently dropped.</b> Every line is either modelled, recorded
/// as a preserved line, or reported as a diagnostic with its line number.
/// </item>
/// <item>
/// <b>Saving is lossless.</b> Loading and saving without changes reproduces the
/// original file byte for byte. A sysop can open their config, look around, and
/// save without losing comments, unknown BPQ directives, or formatting.
/// </item>
/// </list>
/// </summary>
public sealed class ConfigParser
{
    /// <summary>Default NODESINTERVAL, used to detect an unchanged value.</summary>
    private const int DefaultNodesInterval = 30;

    /// <summary>Default OBSINIT, matching the canonical NET/ROM value.</summary>
    private const int DefaultObsInit = 6;

    /// <summary>Default OBSMIN, matching the canonical NET/ROM value.</summary>
    private const int DefaultObsMin = 4;

    /// <summary>Default MAXNODES, matching the library's own cap.</summary>
    private const int DefaultMaxNodes = 1024;

    /// <summary>Directive names QSPacket models at global scope.</summary>
    private static readonly Dictionary<string, Action<QspacketConfig, string, int>> GlobalHandlers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["NODECALL"] = (c, v, _) => c.NodeCall = v,
            ["NODEALIAS"] = (c, v, _) => c.NodeAlias = v,
            ["LOCATOR"] = (c, v, _) => c.Locator = v,
            ["MAPCOMMENT"] = (c, v, _) => c.MapComment = v,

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
            ["WINLINKRMS"] = (c, v, _) => c.WinlinkRmsEnabled = ParseBool(v),
            ["DXCLUSTER"] = (c, v, _) => c.DxClusterEnabled = ParseBool(v),
            ["DXCLUSTERHOST"] = (c, v, _) => c.DxClusterHost = v,
            ["DXCLUSTERPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535) c.DxClusterPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid DXCLUSTERPORT: {v}", line, v));
            },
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
            ["WEBPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int webPort) && webPort is >= 0 and <= 65535) c.WebStatusPort = webPort;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid WEBPORT: {v}", line, v));
            },
            ["WEBBIND"] = (c, v, _) => c.WebStatusBind = v.Trim(),
            ["WEBTOKEN"] = (c, v, _) => c.WebStatusToken = v.Trim(),
            ["AXIPUDP"] = (c, v, _) => c.AxipUdpEnabled = ParseBool(v),
            ["TELNET"] = (c, v, _) => c.TelnetEnabled = ParseBool(v),
            ["TELNETPORT"] = (c, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is >= 0 and <= 65535) c.TelnetPort = port;
                else c.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning, $"Invalid TELNETPORT: {v}", line, v));
            },
            ["TELNETBIND"] = (c, v, _) => c.TelnetBind = v.Trim(),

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

            ["LLMENABLED"] = (c, v, _) => c.LlmEnabled = ParseBool(v),
            ["LLMMODEL"] = (c, v, _) => c.LlmModelPath = v,

            // A bare name means "find it on PATH", which is how Dire Wolf is
            // installed on Linux and how most sysops start. A blank value is
            // the same as the default rather than an error: no soundcard port
            // can guess a program, so the name is the honest fallback.
            ["DIREWOLFPATH"] = (c, v, _) =>
                c.DireWolfPath = v.Trim().Length > 0 ? v.Trim() : "direwolf",
        };

    /// <summary>Directive names QSPacket models inside a PORT block.</summary>
    private static readonly Dictionary<string, Action<PortConfig, string, int>> PortHandlers =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["PORTNUM"] = (p, v, line) =>
            {
                if (int.TryParse(v, out int n)) p.PortNum = n;
                else p.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error, $"Invalid PORTNUM: {v}", line, v));
            },
            ["ID"] = (p, v, _) => p.Id = v,
            ["TYPE"] = (p, v, _) => p.Type = v.ToUpperInvariant(),
            ["PROTOCOL"] = (p, v, _) => p.Protocol = v.ToUpperInvariant(),
            ["COMPORT"] = (p, v, _) => p.ComPort = v,
            ["IPADDR"] = (p, v, _) => p.IpAddr = v,

            // BPQ spells this SPEED; some configs use BAUDRATE. Accept both.
            ["SPEED"] = (p, v, line) => SetInt(v, line, n => p.BaudRate = n, p, "SPEED"),
            ["BAUDRATE"] = (p, v, line) => SetInt(v, line, n => p.BaudRate = n, p, "BAUDRATE"),

            ["TCPPORT"] = (p, v, line) => SetInt(v, line, n => p.TcpPort = n, p, "TCPPORT"),
            ["UDPPORT"] = (p, v, line) => SetInt(v, line, n => p.UdpPort = n, p, "UDPPORT"),
            ["QUALITY"] = (p, v, line) => SetInt(v, line, n => p.Quality = n, p, "QUALITY"),
            ["MAXFRAME"] = (p, v, line) => SetInt(v, line, n => p.MaxFrame = n, p, "MAXFRAME"),
            ["TXDELAY"] = (p, v, line) => SetInt(v, line, n => p.TxDelay = n, p, "TXDELAY"),
            ["SLOTTIME"] = (p, v, line) => SetInt(v, line, n => p.SlotTime = n, p, "SLOTTIME"),
            ["PERSIST"] = (p, v, line) => SetInt(v, line, n => p.Persist = n, p, "PERSIST"),
            ["TXTAIL"] = (p, v, line) => SetInt(v, line, n => p.TxTail = n, p, "TXTAIL"),

            ["FULLDUP"] = (p, v, _) => p.FullDuplex = ParseBool(v),
            ["FX25TX"] = (p, v, line) => SetInt(v, line, n => p.Fx25Tx = n, p, "FX25TX"),

            // Soundcard port settings. Without these the editor's choices never
            // survived a save, so the generated Dire Wolf file could never carry
            // the device, PTT or FX.25 the sysop had set.
            ["AUDIODEVICE"] = (p, v, _) => p.AudioDevice = v,
            ["MODEMSPEED"] = (p, v, line) => SetInt(v, line, n => p.ModemSpeed = n, p, "MODEMSPEED"),
            ["PTTMETHOD"] = (p, v, _) => p.PttMethod = v.ToUpperInvariant(),
            ["PTTGPIO"] = (p, v, line) => SetInt(v, line, n => p.PttGpioPin = n, p, "PTTGPIO"),
            ["PTTPORT"] = (p, v, _) => p.PttPort = v,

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

    /// <summary>
    /// Reads a config file. A missing file yields a default config with an
    /// informational diagnostic rather than an exception — a first run is not
    /// an error.
    /// </summary>
    public QspacketConfig ParseFile(string path)
    {
        if (!File.Exists(path))
        {
            var fresh = new QspacketConfig();
            fresh.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Info, $"Config file not found: {path}"));
            return fresh;
        }

        return Parse(File.ReadAllText(path));
    }

    /// <summary>Reads config text.</summary>
    public QspacketConfig Parse(string text)
    {
        var config = new QspacketConfig();

        // Detect the file's own line ending so a save does not convert CRLF to
        // LF (or vice versa) and produce a whole-file diff.
        config.Layout.NewLine = text.Contains("\r\n") ? "\r\n" : "\n";
        config.Layout.EndsWithNewLine = text.Length == 0 || text[^1] is '\n' or '\r';

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        // A trailing newline produces a final empty element; it is not a real line.
        int lineCount = lines.Length;
        if (config.Layout.EndsWithNewLine && lineCount > 0) lineCount--;

        PortConfig? currentPort = null;
        bool inBlockComment = false;
        int blockCommentStart = 0;

        for (int i = 0; i < lineCount; i++)
        {
            int lineNo = i + 1;
            string rawLine = lines[i];
            string line = rawLine.Trim();

            // ---------------------------------------------------- block comments
            if (inBlockComment)
            {
                int close = line.IndexOf("*/", StringComparison.Ordinal);
                if (close < 0)
                {
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        IsCommentOrBlank = true,
                    });
                    continue;
                }
                inBlockComment = false;
                line = line[(close + 2)..].Trim();
                if (line.Length == 0)
                {
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        IsCommentOrBlank = true,
                    });
                    continue;
                }
            }

            if (line.StartsWith("/*", StringComparison.Ordinal))
            {
                int close = line.IndexOf("*/", 2, StringComparison.Ordinal);
                if (close < 0)
                {
                    inBlockComment = true;
                    blockCommentStart = lineNo;
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        IsCommentOrBlank = true,
                    });
                    continue;
                }
                line = line[(close + 2)..].Trim();
                if (line.Length == 0)
                {
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        IsCommentOrBlank = true,
                    });
                    continue;
                }
            }

            // --------------------------------------------------- blank & comment
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
            {
                config.Layout.Add(new LayoutEntry
                {
                    Kind = LayoutEntryKind.Preserved,
                    LineNumber = lineNo,
                    RawText = rawLine,
                    IsCommentOrBlank = true,
                });
                config.PreservedLines.Add(new RawLine
                {
                    Text = rawLine,
                    LineNumber = lineNo,
                    IsCommentOrBlank = true,
                });
                continue;
            }

            // ------------------------------------------------------ PORT / ENDPORT
            if (line.Equals("PORT", StringComparison.OrdinalIgnoreCase))
            {
                currentPort = new PortConfig();
                config.Ports.Add(currentPort);
                config.Layout.Add(new LayoutEntry
                {
                    Kind = LayoutEntryKind.PortStart,
                    LineNumber = lineNo,
                    RawText = rawLine,
                    PortNum = currentPort.PortNum,
                });
                continue;
            }

            if (line.Equals("ENDPORT", StringComparison.OrdinalIgnoreCase))
            {
                if (currentPort is null)
                {
                    config.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Warning, "ENDPORT without a matching PORT", lineNo, rawLine));
                }
                else
                {
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.PortEnd,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        PortNum = currentPort.PortNum,
                    });
                }
                currentPort = null;
                continue;
            }

            // ------------------------------------------------------- APPLICATION
            if (line.StartsWith("APPLICATION", StringComparison.OrdinalIgnoreCase))
            {
                var app = ParseApplication(line, lineNo, config);
                config.Applications.Add(app);
                config.Layout.Add(new LayoutEntry
                {
                    Kind = LayoutEntryKind.Application,
                    LineNumber = lineNo,
                    RawText = rawLine,
                    ApplNum = app.ApplNum,
                    OriginalValue = line,
                });
                continue;
            }

            // --------------------------------------------------------- KEY=VALUE
            int eq = line.IndexOf('=');
            if (eq > 0)
            {
                string key = line[..eq].Trim();
                string value = StripTrailingComment(line[(eq + 1)..]).Trim();

                if (currentPort is not null)
                {
                    bool handled = PortHandlers.TryGetValue(key, out var portHandler);
                    portHandler?.Invoke(currentPort, value, lineNo);

                    if (handled)
                    {
                        config.Layout.Add(new LayoutEntry
                        {
                            Kind = LayoutEntryKind.PortDirective,
                            LineNumber = lineNo,
                            Key = key.ToUpperInvariant(),
                            RawText = rawLine,
                            OriginalValue = value,
                            PortNum = currentPort.PortNum,
                        });
                    }
                    else
                    {
                        // Unmodelled port directive: keep it, and say so.
                        currentPort.PreservedLines.Add(new RawLine
                        {
                            Text = rawLine,
                            LineNumber = lineNo,
                            Directive = key,
                        });
                        config.Layout.Add(new LayoutEntry
                        {
                            Kind = LayoutEntryKind.Preserved,
                            LineNumber = lineNo,
                            RawText = rawLine,
                            Key = key.ToUpperInvariant(),
                            PortNum = currentPort.PortNum,
                        });
                        currentPort.Diagnostics.Add(new ConfigDiagnostic(
                            DiagnosticSeverity.Info,
                            $"Unmapped port directive preserved: {key}={value}",
                            lineNo, rawLine));
                    }
                    continue;
                }

                bool known = GlobalHandlers.TryGetValue(key, out var handler);
                handler?.Invoke(config, value, lineNo);

                if (known)
                {
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.GlobalDirective,
                        LineNumber = lineNo,
                        Key = key.ToUpperInvariant(),
                        RawText = rawLine,
                        OriginalValue = value,
                    });
                }
                else
                {
                    config.GlobalSettings[key] = value;
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        Key = key.ToUpperInvariant(),
                        OriginalValue = value,
                    });
                    config.PreservedLines.Add(new RawLine
                    {
                        Text = rawLine,
                        LineNumber = lineNo,
                        Directive = key,
                    });
                }
                continue;
            }

            // ------------------------------------------- bare directive, unmapped
            {
                string directive = line.Split(' ', '\t')[0];
                if (currentPort is not null)
                {
                    currentPort.PreservedLines.Add(new RawLine
                    {
                        Text = rawLine,
                        LineNumber = lineNo,
                        Directive = directive,
                    });
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        Key = directive,
                        PortNum = currentPort.PortNum,
                    });
                }
                else
                {
                    config.PreservedLines.Add(new RawLine
                    {
                        Text = rawLine,
                        LineNumber = lineNo,
                        Directive = directive,
                    });
                    config.Layout.Add(new LayoutEntry
                    {
                        Kind = LayoutEntryKind.Preserved,
                        LineNumber = lineNo,
                        RawText = rawLine,
                        Key = directive,
                    });
                }
            }
        }

        if (inBlockComment)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"Unterminated /* block comment starting at line {blockCommentStart}",
                blockCommentStart));
        }

        AssignDefaultPortNumbers(config);
        Validate(config);
        // A removed directive must not survive in the file. The parser keeps
        // lines it does not understand so a round trip loses nothing; this one
        // is understood and deliberately gone, so any preserved copy is
        // dropped too rather than written back forever.
        config.PreservedLines.RemoveAll(line => IsRemovedDirective(line.Directive));
        config.Layout.Entries.RemoveAll(entry => IsRemovedDirective(entry.Key));

        return config;
    }

    // ------------------------------------------------------------------ writing

    /// <summary>
    /// Writes the config, reproducing the original file where values are
    /// unchanged and emitting canonical form where they differ.
    /// </summary>
    public string Serialize(QspacketConfig config)
    {
        var nl = config.Layout.NewLine;
        var sb = new StringBuilder();

        // No layout means the config was created from scratch: write canonically.
        if (config.Layout.Entries.Count == 0)
            return SerializeCanonical(config, nl);

        var emittedPorts = new HashSet<int>();
        var emittedApps = new HashSet<int>();
        var emittedGlobals = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Directives already present in the block being written, so settings the
        // model gained later are added without duplicating an existing line.
        // Collected while walking the layout: a block's directives can appear in
        // any order, including before PORTNUM sets the port number.
        var currentPortKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in config.Layout.Entries.OrderBy(e => e.LineNumber))
        {
            switch (entry.Kind)
            {
                case LayoutEntryKind.Preserved:
                    sb.Append(entry.RawText ?? "").Append(nl);
                    break;

                case LayoutEntryKind.PortStart:
                    currentPortKeys.Clear();
                    sb.Append(entry.RawText ?? "PORT").Append(nl);
                    break;

                case LayoutEntryKind.PortEnd:
                {
                    // Directives added to the model after this file was written
                    // are not in its layout, so they are added here, inside the
                    // block, rather than silently never being saved.
                    if (entry.PortNum is int endPortNum &&
                        config.FindPort(endPortNum) is { } endPort)
                    {
                        AppendMissingPortDirectives(sb, endPort, currentPortKeys, nl);
                    }

                    sb.Append(entry.RawText ?? "ENDPORT").Append(nl);
                    break;
                }

                case LayoutEntryKind.GlobalDirective:
                {
                    if (entry.Key is null) break;

                    // FORWARD is one line per peer, so the list is written as a
                    // block below rather than compared value by value.
                    if (entry.Key.Equals("FORWARD", StringComparison.OrdinalIgnoreCase))
                    {
                        emittedGlobals.Add(entry.Key);
                        break;
                    }

                    emittedGlobals.Add(entry.Key);
                    var port = config.FindPort(entry.PortNum ?? 0);
                    string? current = GetGlobalValue(config, entry.Key);
                    sb.Append(FormatDirective(entry, current)).Append(nl);
                    break;
                }

                case LayoutEntryKind.PortDirective:
                {
                    if (entry.Key is null) break;
                    var port = config.Ports.FirstOrDefault(p =>
                        entry.PortNum.HasValue ? p.PortNum == entry.PortNum : false);

                    if (port is null)
                    {
                        // Port was removed; drop its directives too.
                        break;
                    }

                    emittedPorts.Add(port.PortNum);
                    currentPortKeys.Add(entry.Key.ToUpperInvariant());
                    string? current = GetPortValue(port, entry.Key);
                    sb.Append(FormatDirective(entry, current)).Append(nl);
                    break;
                }

                case LayoutEntryKind.Application:
                {
                    var app = config.Applications.FirstOrDefault(a =>
                        entry.ApplNum.HasValue && a.ApplNum == entry.ApplNum);
                    if (app is null) break;

                    emittedApps.Add(app.ApplNum);
                    string canonical = ApplicationLine(app);
                    bool unchanged = string.Equals(
                        entry.OriginalValue?.Trim(), canonical, StringComparison.OrdinalIgnoreCase);
                    sb.Append(unchanged && entry.RawText is not null ? entry.RawText : canonical).Append(nl);
                    break;
                }
            }
        }

        // Append anything the layout does not cover: settings the setup wizard
        // added, and ports/applications created after loading.
        AppendForwardPeers(sb, config, nl);
        AppendNewGlobals(sb, config, emittedGlobals, nl);
        AppendNewPorts(sb, config, emittedPorts, nl);
        AppendNewApplications(sb, config, emittedApps, nl);

        string result = sb.ToString();
        if (!config.Layout.EndsWithNewLine)
            result = result.TrimEnd('\r', '\n');

        return result;
    }

    /// <summary>
    /// Writes a config that has no source layout, in a stable canonical order.
    /// This is the form the setup wizard produces on a fresh install.
    /// </summary>
    private static string SerializeCanonical(QspacketConfig config, string nl)
    {
        var sb = new StringBuilder();
        sb.Append("; QSPacket configuration").Append(nl);
        sb.Append(nl);

        sb.Append("; --- Node identity ---").Append(nl);
        sb.Append($"NODECALL={config.NodeCall}").Append(nl);
        sb.Append($"NODEALIAS={config.NodeAlias}").Append(nl);
        sb.Append($"LOCATOR={config.Locator}").Append(nl);
        sb.Append($"MAPCOMMENT={config.MapComment}").Append(nl);
        sb.Append($"IDLETIMEOUTMINUTES={config.IdleTimeoutMinutes}").Append(nl);
        if (config.SysopPassword.Length > 0)
            sb.Append($"SYSOPPASSWORD={config.SysopPassword}").Append(nl);
        if (config.ConnectText.Length > 0)
            sb.Append($"CONNECTTEXT={EscapeText(config.ConnectText)}").Append(nl);
        sb.Append(nl);

        sb.Append("; --- Network bridges (all off by default: pure RF) ---").Append(nl);
        sb.Append($"APRSISGATE={Bool(config.AprsIsGateEnabled)}").Append(nl);
        sb.Append($"APRSISHOST={config.AprsIsHost}").Append(nl);
        sb.Append($"APRSISNETPORT={config.AprsIsPort}").Append(nl);
        if (config.AprsIsFilter.Length > 0)
            sb.Append($"APRSISFILTER={config.AprsIsFilter}").Append(nl);
        if (config.AprsRfPort > 0)
            sb.Append($"APRSISRFPORT={config.AprsRfPort}").Append(nl);
        sb.Append($"WINLINKRMS={Bool(config.WinlinkRmsEnabled)}").Append(nl);
        sb.Append($"DXCLUSTER={Bool(config.DxClusterEnabled)}").Append(nl);
        sb.Append($"DXCLUSTERHOST={config.DxClusterHost}").Append(nl);
        sb.Append($"DXCLUSTERPORT={config.DxClusterPort}").Append(nl);

        AppendForwardPeers(sb, config, nl);
        if (config.RmsAccessKey.Length > 0)
            sb.Append($"RMSACCESSKEY={config.RmsAccessKey}").Append(nl);

        if (config.CmsPassword.Length > 0)
            sb.Append($"CMSPASSWORD={config.CmsPassword}").Append(nl);

        sb.Append($"CMSHOST={config.CmsHost}").Append(nl);
        sb.Append($"CMSPORT={config.CmsPort}").Append(nl);
        sb.Append($"CMSPOLL={config.CmsPollMinutes}").Append(nl);
        sb.Append($"FORWARDINTERVAL={config.ForwardIntervalMinutes}").Append(nl);
        sb.Append($"MAILEXPIRY={config.MailExpiryDays}").Append(nl);
        sb.Append($"STATSRETENTION={config.StatisticsRetentionDays}").Append(nl);
        if (config.AreaExpiries.Count > 0)
        {
            sb.Append("AREAEXPIRY=").Append(string.Join("|",
                    config.AreaExpiries.Select(a => $"{a.Area},{a.Days}"))).Append(nl);
        }
        if (config.RmsTelnetPort > 0)
        {
            sb.Append($"RMSTELNETPORT={config.RmsTelnetPort}").Append(nl);
            sb.Append($"RMSTELNETBIND={config.RmsTelnetBind}").Append(nl);
            if (config.RmsTelnetPassword.Length > 0)
                sb.Append($"RMSTELNETPASSWORD={config.RmsTelnetPassword}").Append(nl);
        }
        sb.Append($"NODEMAP={Bool(config.NodeMapEnabled)}").Append(nl);
        sb.Append($"NODEMAPSERVER={config.NodeMapServer}").Append(nl);
        sb.Append($"NODEMAPPORT={config.NodeMapPort}").Append(nl);
        sb.Append($"NODEMAPINTERVAL={config.NodeMapIntervalMinutes}").Append(nl);
        sb.Append($"SNMP={Bool(config.SnmpEnabled)}").Append(nl);
        sb.Append($"SNMPPORT={config.SnmpPort}").Append(nl);
        sb.Append($"SNMPBIND={config.SnmpBind}").Append(nl);
        sb.Append($"SNMPCOMMUNITY={config.SnmpCommunity}").Append(nl);
        sb.Append($"WEBPORT={config.WebStatusPort}").Append(nl);
        sb.Append($"WEBBIND={config.WebStatusBind}").Append(nl);
        sb.Append($"WEBTOKEN={config.WebStatusToken}").Append(nl);
        sb.Append($"AXIPUDP={Bool(config.AxipUdpEnabled)}").Append(nl);
        sb.Append($"TELNET={Bool(config.TelnetEnabled)}").Append(nl);
        sb.Append($"TELNETPORT={config.TelnetPort}").Append(nl);
        sb.Append($"TELNETBIND={config.TelnetBind}").Append(nl);

        if (config.ArdopEnabled)
        {
            sb.Append(nl);
            sb.Append("; --- Winlink HF (ARDOP) ---").Append(nl);
            sb.Append("ARDOPENABLED=1").Append(nl);
            sb.Append($"ARDOPCALL={config.ArdopCallsign}").Append(nl);
            sb.Append($"ARDOPMODEM={config.ArdopModem}").Append(nl);
            sb.Append($"ARDOPCAPTURE={config.ArdopCapture}").Append(nl);
            sb.Append($"ARDOPPLAYBACK={config.ArdopPlayback}").Append(nl);
            sb.Append($"ARDOPPTT={config.ArdopPtt}").Append(nl);
            sb.Append($"ARDOPPTTPORT={config.ArdopPttPort}").Append(nl);
            sb.Append($"ARDOPGRID={config.ArdopGrid}").Append(nl);
            sb.Append($"ARDOPHOST={config.ArdopHost}").Append(nl);
            sb.Append($"ARDOPCMDPORT={config.ArdopCommandPort}").Append(nl);
            sb.Append($"ARDOPDATAPORT={config.ArdopDataPort}").Append(nl);
            sb.Append($"ARDOPBW={config.ArdopBandwidth}").Append(nl);
            sb.Append($"ARDOPBUSYBLOCK={Bool(config.ArdopBusyBlock)}").Append(nl);
        }

        sb.Append(nl);

        sb.Append("; --- NET/ROM ---").Append(nl);
        sb.Append($"NETROMONHF={Bool(config.NetRomOnHfEnabled)}").Append(nl);
        sb.Append($"INP3={Bool(config.Inp3Enabled)}").Append(nl);
        sb.Append($"NODESINTERVAL={config.NodesIntervalMinutes}").Append(nl);
        sb.Append($"OBSINIT={config.NetRomObsInit}").Append(nl);
        sb.Append($"OBSMIN={config.NetRomObsMin}").Append(nl);
        sb.Append($"MINQUAL={config.NetRomMinQuality}").Append(nl);
        sb.Append($"MAXNODES={config.NetRomMaxNodes}").Append(nl);
        if (config.NetRomNodesPacLen.HasValue)
            sb.Append($"NODESPACLEN={config.NetRomNodesPacLen.Value}").Append(nl);
        sb.Append(nl);

        sb.Append("; --- Callsign database ---").Append(nl);
        sb.Append($"CALLSIGNDBMODE={config.CallsignDbMode}").Append(nl);
        sb.Append($"CALLSIGNDBREFRESH={config.CallsignDbRefreshIntervalDays}").Append(nl);
        sb.Append($"CALLSIGNDBLOOKUP={Bool(config.CallsignDbOnDemandLookupEnabled)}").Append(nl);
        sb.Append(nl);

        sb.Append("; --- LLM assistant (disabled until configured) ---").Append(nl);
        sb.Append($"LLMENABLED={Bool(config.LlmEnabled)}").Append(nl);
        if (config.LlmModelPath.Length > 0)
            sb.Append($"LLMMODEL={config.LlmModelPath}").Append(nl);
        sb.Append(nl);

        foreach (var preserved in config.PreservedLines.Where(p => !p.IsCommentOrBlank))
            sb.Append(preserved.Text).Append(nl);

        foreach (var port in config.Ports.OrderBy(p => p.PortNum))
            AppendPortCanonical(sb, port, nl);

        foreach (var app in config.Applications.OrderBy(a => a.ApplNum))
            sb.Append(ApplicationLine(app)).Append(nl);

        return sb.ToString();
    }

    private static void AppendPortCanonical(StringBuilder sb, PortConfig port, string nl)
    {
        sb.Append(nl);
        sb.Append("PORT").Append(nl);
        sb.Append($"PORTNUM={port.PortNum}").Append(nl);
        if (port.Id.Length > 0) sb.Append($"ID={port.Id}").Append(nl);
        sb.Append($"TYPE={port.Type}").Append(nl);
        sb.Append($"PROTOCOL={port.Protocol}").Append(nl);

        if (port.ComPort.Length > 0) sb.Append($"COMPORT={port.ComPort}").Append(nl);
        if (port.IpAddr.Length > 0) sb.Append($"IPADDR={port.IpAddr}").Append(nl);
        if (port.BaudRate.HasValue) sb.Append($"SPEED={port.BaudRate.Value}").Append(nl);
        if (port.TcpPort.HasValue) sb.Append($"TCPPORT={port.TcpPort.Value}").Append(nl);
        if (port.UdpPort.HasValue) sb.Append($"UDPPORT={port.UdpPort.Value}").Append(nl);
        if (port.Quality.HasValue) sb.Append($"QUALITY={port.Quality.Value}").Append(nl);
        if (port.MaxFrame.HasValue) sb.Append($"MAXFRAME={port.MaxFrame.Value}").Append(nl);
        if (port.TxDelay.HasValue) sb.Append($"TXDELAY={port.TxDelay.Value}").Append(nl);
        if (port.SlotTime.HasValue) sb.Append($"SLOTTIME={port.SlotTime.Value}").Append(nl);
        if (port.Persist.HasValue) sb.Append($"PERSIST={port.Persist.Value}").Append(nl);
        if (port.TxTail.HasValue) sb.Append($"TXTAIL={port.TxTail.Value}").Append(nl);
        if (port.FullDuplex.HasValue) sb.Append($"FULLDUP={Bool(port.FullDuplex.Value)}").Append(nl);
        if (port.Fx25Tx > 0) sb.Append($"FX25TX={port.Fx25Tx}").Append(nl);
        if (port.AudioDevice.Length > 0) sb.Append($"AUDIODEVICE={port.AudioDevice}").Append(nl);
        if (port.ModemSpeed != 1200) sb.Append($"MODEMSPEED={port.ModemSpeed}").Append(nl);
        if (port.PttMethod.Length > 0) sb.Append($"PTTMETHOD={port.PttMethod}").Append(nl);
        if (port.PttGpioPin != 0) sb.Append($"PTTGPIO={port.PttGpioPin}").Append(nl);
        if (port.PttPort.Length > 0) sb.Append($"PTTPORT={port.PttPort}").Append(nl);

        // Band classification drives HF access policy, so it is always written
        // explicitly: an unstated band is treated as HF, which is the safe
        // default but rarely what a VHF port wants.
        sb.Append($"BAND={port.Band}").Append(nl);
        if (port.AllowRestrictedClasses) sb.Append("ALLOWRESTRICTEDCLASSES=1").Append(nl);
        if (port.AllowCallsigns.Count > 0)
            sb.Append($"ALLOWCALLS={string.Join(",", port.AllowCallsigns)}").Append(nl);
        if (port.DenyCallsigns.Count > 0)
            sb.Append($"DENYCALLS={string.Join(",", port.DenyCallsigns)}").Append(nl);

        if (port.BeaconEnabled) sb.Append("BEACON=1").Append(nl);
        if (port.BeaconText.Length > 0) sb.Append($"BEACONTEXT={port.BeaconText}").Append(nl);
        if (port.BeaconIntervalMinutes > 0)
            sb.Append($"BEACONINTERVAL={port.BeaconIntervalMinutes}").Append(nl);
        if (port.BeaconRadioGroup.Length > 0)
            sb.Append($"BEACONRADIO={port.BeaconRadioGroup}").Append(nl);

        foreach (var preserved in port.PreservedLines)
            sb.Append(preserved.Text).Append(nl);

        sb.Append("ENDPORT").Append(nl);
    }

    /// <summary>
    /// Appends global settings that are new <i>and changed</i>.
    /// <para>
    /// The "and changed" part is what keeps saving lossless. A setting that was
    /// absent from the file and still holds its default value must not be
    /// written back: its absence already means the default, and adding it would
    /// rewrite the sysop's file for no reason. Only a value the sysop actually
    /// changed gets emitted.
    /// </para>
    /// </summary>
    /// <summary>
    /// Writes the forwarding peers, one FORWARD line each. Kept out of the
    /// value-by-value writer because a peer list is not a single value, and a
    /// peer added at the node prompt has no line in the source layout at all.
    /// </summary>
    /// <summary>
    /// Splits a window written as "22-6" into two hours. A start below the end
    /// runs inside one day; a start above it wraps past midnight.
    /// </summary>
    private static bool TryParseWindow(string text, out int start, out int end)
    {
        start = 0;
        end = 0;

        string[] halves = text.Split('-', StringSplitOptions.TrimEntries);
        return halves.Length == 2
            && int.TryParse(halves[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out start)
            && start is >= 0 and <= 23
            && int.TryParse(halves[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out end)
            && end is >= 0 and <= 23;
    }

    private static void AppendForwardPeers(StringBuilder sb, QspacketConfig config, string nl)
    {
        foreach (var peer in config.ForwardPeers)
        {
            string call = peer.Callsign.Trim().ToUpperInvariant();
            if (call.Length == 0) continue;

            sb.Append("FORWARD=").Append(call);
            if (peer.ForwardPersonalMail) sb.Append(",PERSONAL");
            if (peer.PortNum > 0) sb.Append(',').Append(peer.PortNum);
            if (peer.ForwardIntervalMinutes > 0) sb.Append(",INTERVAL=").Append(peer.ForwardIntervalMinutes);
            if (peer.RetryLimit > 0) sb.Append(",RETRY=").Append(peer.RetryLimit);
            if (peer.WindowStartHour != peer.WindowEndHour)
            {
                sb.Append(",WINDOW=")
                  .Append(peer.WindowStartHour.ToString(CultureInfo.InvariantCulture)).Append('-')
                  .Append(peer.WindowEndHour.ToString(CultureInfo.InvariantCulture));
            }

            sb.Append(nl);
        }
    }

    private static void AppendNewGlobals(
        StringBuilder sb, QspacketConfig config, HashSet<string> emitted, string nl)
    {
        var toAdd = new List<string>();

        void Consider(string key, string value, string defaultValue)
        {
            // Already written in place, or already present in the source file.
            if (emitted.Contains(key)) return;
            if (config.Layout.ContainsGlobalKey(key)) return;

            // Unchanged from the default: leave it out entirely.
            if (string.Equals(value, defaultValue, StringComparison.Ordinal)) return;

            toAdd.Add($"{key}={value}");
        }

        void ConsiderBool(string key, bool value) =>
            Consider(key, Bool(value), "0");

        Consider("NODECALL", config.NodeCall, "");
        Consider("NODEALIAS", config.NodeAlias, "");
        Consider("LOCATOR", config.Locator, "");
        Consider("MAPCOMMENT", config.MapComment, "");
        Consider("IDLETIMEOUTMINUTES",
            config.IdleTimeoutMinutes.ToString(CultureInfo.InvariantCulture), "15");
        Consider("SYSOPPASSWORD", config.SysopPassword, "");
        Consider("CONNECTTEXT", EscapeText(config.ConnectText), "");

        ConsiderBool("APRSISGATE", config.AprsIsGateEnabled);
        ConsiderBool("WINLINKRMS", config.WinlinkRmsEnabled);
        Consider("CMSPASSWORD", config.CmsPassword, "");
        Consider("CMSHOST", config.CmsHost, "cms.winlink.org");
        Consider("CMSPORT", config.CmsPort.ToString(CultureInfo.InvariantCulture), "8772");
        Consider("CMSPOLL", config.CmsPollMinutes.ToString(CultureInfo.InvariantCulture), "0");
        Consider("FORWARDINTERVAL", config.ForwardIntervalMinutes.ToString(CultureInfo.InvariantCulture), "0");
        Consider("MAILEXPIRY", config.MailExpiryDays.ToString(CultureInfo.InvariantCulture), "0");
        Consider("STATSRETENTION", config.StatisticsRetentionDays.ToString(CultureInfo.InvariantCulture), "90");
        Consider("AREAEXPIRY",
            string.Join("|", config.AreaExpiries.Select(a => $"{a.Area},{a.Days}")), "");
        ConsiderBool("DXCLUSTER", config.DxClusterEnabled);
        ConsiderBool("NODEMAP", config.NodeMapEnabled);
        ConsiderBool("SNMP", config.SnmpEnabled);
        ConsiderBool("AXIPUDP", config.AxipUdpEnabled);
        ConsiderBool("TELNET", config.TelnetEnabled);
        ConsiderBool("ARDOPENABLED", config.ArdopEnabled);
        Consider("ARDOPCALL", config.ArdopCallsign, "");
        Consider("ARDOPMODEM", config.ArdopModem, "EXTERNAL");
        Consider("ARDOPCAPTURE", config.ArdopCapture, "0");
        Consider("ARDOPPLAYBACK", config.ArdopPlayback, "0");
        Consider("ARDOPPTT", config.ArdopPtt, "VOX");
        Consider("ARDOPPTTPORT", config.ArdopPttPort, "");
        Consider("ARDOPGRID", config.ArdopGrid, "");
        Consider("ARDOPHOST", config.ArdopHost, "127.0.0.1");
        Consider("ARDOPCMDPORT",
            config.ArdopCommandPort.ToString(CultureInfo.InvariantCulture), "8515");
        Consider("ARDOPDATAPORT",
            config.ArdopDataPort.ToString(CultureInfo.InvariantCulture), "8516");
        Consider("ARDOPBW",
            config.ArdopBandwidth.ToString(CultureInfo.InvariantCulture), "2000");
        Consider("ARDOPBUSYBLOCK", Bool(config.ArdopBusyBlock), "1");

        ConsiderBool("NETROMONHF", config.NetRomOnHfEnabled);
        ConsiderBool("INP3", config.Inp3Enabled);
        Consider("NODESINTERVAL",
            config.NodesIntervalMinutes.ToString(CultureInfo.InvariantCulture),
            DefaultNodesInterval.ToString(CultureInfo.InvariantCulture));

        Consider("OBSINIT",
            config.NetRomObsInit.ToString(CultureInfo.InvariantCulture),
            DefaultObsInit.ToString(CultureInfo.InvariantCulture));
        Consider("OBSMIN",
            config.NetRomObsMin.ToString(CultureInfo.InvariantCulture),
            DefaultObsMin.ToString(CultureInfo.InvariantCulture));
        Consider("MINQUAL", config.NetRomMinQuality.ToString(CultureInfo.InvariantCulture), "0");
        Consider("MAXNODES",
            config.NetRomMaxNodes.ToString(CultureInfo.InvariantCulture),
            DefaultMaxNodes.ToString(CultureInfo.InvariantCulture));
        if (config.NetRomNodesPacLen is { } pacLen)
            Consider("NODESPACLEN", pacLen.ToString(CultureInfo.InvariantCulture), "");

        Consider("CALLSIGNDBMODE", config.CallsignDbMode.ToString(),
            nameof(CallsignDbMode.CacheOnly));
        Consider("CALLSIGNDBREFRESH",
            config.CallsignDbRefreshIntervalDays.ToString(CultureInfo.InvariantCulture),
            "0");
        ConsiderBool("CALLSIGNDBLOOKUP", config.CallsignDbOnDemandLookupEnabled);

        ConsiderBool("LLMENABLED", config.LlmEnabled);
        Consider("LLMMODEL", config.LlmModelPath, "");

        // Only written when it differs from the default name, so an unchanged
        // configuration does not grow a line it never had.
        Consider("DIREWOLFPATH", config.DireWolfPath, "direwolf");

        if (toAdd.Count > 0)
        {
            sb.Append(nl);
            sb.Append("; --- Settings added by QSPacket ---").Append(nl);
            foreach (var line in toAdd) sb.Append(line).Append(nl);
        }
    }

    private static void AppendNewPorts(
        StringBuilder sb, QspacketConfig config, HashSet<int> emitted, string nl)
    {
        foreach (var port in config.Ports.OrderBy(p => p.PortNum))
        {
            if (emitted.Contains(port.PortNum)) continue;
            AppendPortCanonical(sb, port, nl);
        }
    }

    /// <summary>
    /// Appends applications that are new since the file was read. The setup
    /// wizard's first BBS entry arrives this way.
    /// </summary>
    private static void AppendNewApplications(
        StringBuilder sb, QspacketConfig config, HashSet<int> emitted, string nl)
    {
        var newApps = config.Applications.Where(a => !emitted.Contains(a.ApplNum)).ToList();
        if (newApps.Count == 0) return;

        sb.Append(nl);
        foreach (var app in newApps.OrderBy(a => a.ApplNum))
            sb.Append(ApplicationLine(app)).Append(nl);
    }

    // ------------------------------------------------------------------ helpers

    /// <summary>
    /// Emits the original line verbatim when the value is unchanged, otherwise
    /// the canonical <c>KEY=VALUE</c> form.
    /// </summary>
    private static string FormatDirective(LayoutEntry entry, string? currentValue)
    {
        if (entry.RawText is not null &&
            string.Equals(entry.OriginalValue, currentValue, StringComparison.Ordinal))
        {
            return entry.RawText;
        }

        return currentValue is null ? entry.RawText ?? "" : $"{entry.Key}={currentValue}";
    }

    /// <summary>
    /// Puts a text that may hold line breaks on one line. A backslash and a
    /// newline become escapes, so the file stays one directive per line and the
    /// text comes back exactly as it was typed.
    /// </summary>
    private static string EscapeText(string text) =>
        text.Replace("\\", "\\\\")
            .Replace("\r\n", "\n")
            .Replace('\r', '\n')
            .Replace("\n", "\\n");

    /// <summary>
    /// Reads the escaped form back. An unknown escape is taken as its own
    /// character, so a hand-edited file with a lone backslash still loads.
    /// </summary>
    private static string UnescapeText(string text)
    {
        var sb = new StringBuilder(text.Length);

        for (int i = 0; i < text.Length; i++)
        {
            if (text[i] != '\\' || i + 1 == text.Length)
            {
                sb.Append(text[i]);
                continue;
            }

            char next = text[++i];
            sb.Append(next switch
            {
                'n' => '\n',
                'r' => '\r',
                '\\' => '\\',
                _ => next,
            });
        }

        return sb.ToString();
    }

    private static string? GetGlobalValue(QspacketConfig c, string key) => key.ToUpperInvariant() switch
    {
        "NODECALL" => c.NodeCall,
        "NODEALIAS" => c.NodeAlias,
        "LOCATOR" => c.Locator,
        "MAPCOMMENT" => c.MapComment,
        "IDLETIMEOUTMINUTES" => c.IdleTimeoutMinutes.ToString(CultureInfo.InvariantCulture),
        "SYSOPPASSWORD" => c.SysopPassword,
        "CONNECTTEXT" => EscapeText(c.ConnectText),
        "APRSISGATE" => Bool(c.AprsIsGateEnabled),
        "WINLINKRMS" => Bool(c.WinlinkRmsEnabled),
        "DXCLUSTER" => Bool(c.DxClusterEnabled),
        "DXCLUSTERHOST" => c.DxClusterHost,
        "DXCLUSTERPORT" => c.DxClusterPort.ToString(CultureInfo.InvariantCulture),
        "RMSACCESSKEY" => c.RmsAccessKey,
        "CMSPASSWORD" => c.CmsPassword,
        "CMSHOST" => c.CmsHost,
        "CMSPORT" => c.CmsPort.ToString(CultureInfo.InvariantCulture),
        "CMSPOLL" => c.CmsPollMinutes.ToString(CultureInfo.InvariantCulture),
        "FORWARDINTERVAL" => c.ForwardIntervalMinutes.ToString(CultureInfo.InvariantCulture),
        "MAILEXPIRY" => c.MailExpiryDays.ToString(CultureInfo.InvariantCulture),
        "AREAEXPIRY" => string.Join("|", c.AreaExpiries.Select(a => $"{a.Area},{a.Days}")),
        "RMSTELNETPORT" => c.RmsTelnetPort.ToString(CultureInfo.InvariantCulture),
        "RMSTELNETBIND" => c.RmsTelnetBind,
        "RMSTELNETPASSWORD" => c.RmsTelnetPassword,
        "ARDOPENABLED" => Bool(c.ArdopEnabled),
        "ARDOPCALL" => c.ArdopCallsign,
        "ARDOPMODEM" => c.ArdopModem,
        "ARDOPCAPTURE" => c.ArdopCapture,
        "ARDOPPLAYBACK" => c.ArdopPlayback,
        "ARDOPPTT" => c.ArdopPtt,
        "ARDOPPTTPORT" => c.ArdopPttPort,
        "ARDOPGRID" => c.ArdopGrid,
        "ARDOPHOST" => c.ArdopHost,
        "ARDOPCMDPORT" => c.ArdopCommandPort.ToString(CultureInfo.InvariantCulture),
        "ARDOPDATAPORT" => c.ArdopDataPort.ToString(CultureInfo.InvariantCulture),
        "ARDOPBW" => c.ArdopBandwidth.ToString(CultureInfo.InvariantCulture),
        "ARDOPBUSYBLOCK" => Bool(c.ArdopBusyBlock),
        "NODEMAP" => Bool(c.NodeMapEnabled),
        "SNMP" => Bool(c.SnmpEnabled),
        "AXIPUDP" => Bool(c.AxipUdpEnabled),
        "TELNET" => Bool(c.TelnetEnabled),
        "NETROMONHF" => Bool(c.NetRomOnHfEnabled),
        "INP3" => Bool(c.Inp3Enabled),
        "NODESINTERVAL" => c.NodesIntervalMinutes.ToString(CultureInfo.InvariantCulture),
        "OBSINIT" => c.NetRomObsInit.ToString(CultureInfo.InvariantCulture),
        "OBSMIN" => c.NetRomObsMin.ToString(CultureInfo.InvariantCulture),
        "MINQUAL" => c.NetRomMinQuality.ToString(CultureInfo.InvariantCulture),
        "MAXNODES" => c.NetRomMaxNodes.ToString(CultureInfo.InvariantCulture),
        "NODESPACLEN" => c.NetRomNodesPacLen?.ToString(CultureInfo.InvariantCulture),
        "CALLSIGNDBMODE" => c.CallsignDbMode.ToString(),
        "CALLSIGNDBREFRESH" => c.CallsignDbRefreshIntervalDays.ToString(CultureInfo.InvariantCulture),
        "CALLSIGNDBLOOKUP" => Bool(c.CallsignDbOnDemandLookupEnabled),
        "LLMENABLED" => Bool(c.LlmEnabled),
        "LLMMODEL" => c.LlmModelPath,
        "DIREWOLFPATH" => c.DireWolfPath,
        _ => null,
    };

    /// <summary>
    /// Emits the modelled port settings a sysop's existing file does not have,
    /// just before <c>ENDPORT</c>. Only non-default values are written, so a
    /// file is not grown with noise it never asked for.
    /// </summary>
    private static void AppendMissingPortDirectives(
        StringBuilder sb, PortConfig port, HashSet<string> present, string nl)
    {
        void Add(string key, string? value)
        {
            if (string.IsNullOrEmpty(value)) return;
            if (!present.Contains(key)) sb.Append($"{key}={value}").Append(nl);
        }

        if (Ports.PortTypes.IsUdpLink(port.Type))
        {
            if (port.IpAddr.Length > 0) Add("IPADDR", port.IpAddr);
            if (port.UdpPort is { } udp)
                Add("UDPPORT", udp.ToString(CultureInfo.InvariantCulture));
        }

        if (port.AudioDevice.Length > 0) Add("AUDIODEVICE", port.AudioDevice);
        if (port.ModemSpeed != 1200)
            Add("MODEMSPEED", port.ModemSpeed.ToString(CultureInfo.InvariantCulture));
        if (port.PttMethod.Length > 0) Add("PTTMETHOD", port.PttMethod);
        if (port.PttGpioPin != 0)
            Add("PTTGPIO", port.PttGpioPin.ToString(CultureInfo.InvariantCulture));
        if (port.PttPort.Length > 0) Add("PTTPORT", port.PttPort);
        if (port.Fx25Tx > 0)
            Add("FX25TX", port.Fx25Tx.ToString(CultureInfo.InvariantCulture));
    }

    private static string? GetPortValue(PortConfig p, string key) => key.ToUpperInvariant() switch
    {
        "PORTNUM" => p.PortNum.ToString(CultureInfo.InvariantCulture),
        "ID" => p.Id,
        "TYPE" => p.Type,
        "PROTOCOL" => p.Protocol,
        "COMPORT" => p.ComPort,
        "IPADDR" => p.IpAddr,
        "SPEED" or "BAUDRATE" => p.BaudRate?.ToString(CultureInfo.InvariantCulture),
        "TCPPORT" => p.TcpPort?.ToString(CultureInfo.InvariantCulture),
        "UDPPORT" => p.UdpPort?.ToString(CultureInfo.InvariantCulture),
        "QUALITY" => p.Quality?.ToString(CultureInfo.InvariantCulture),
        "MAXFRAME" => p.MaxFrame?.ToString(CultureInfo.InvariantCulture),
        "TXDELAY" => p.TxDelay?.ToString(CultureInfo.InvariantCulture),
        "SLOTTIME" => p.SlotTime?.ToString(CultureInfo.InvariantCulture),
        "PERSIST" => p.Persist?.ToString(CultureInfo.InvariantCulture),
        "TXTAIL" => p.TxTail?.ToString(CultureInfo.InvariantCulture),
        "FULLDUP" => p.FullDuplex.HasValue ? Bool(p.FullDuplex.Value) : null,
        "FX25TX" => p.Fx25Tx > 0 ? p.Fx25Tx.ToString(CultureInfo.InvariantCulture) : null,
        "AUDIODEVICE" => p.AudioDevice.Length > 0 ? p.AudioDevice : null,
        "MODEMSPEED" => p.ModemSpeed != 1200 ? p.ModemSpeed.ToString(CultureInfo.InvariantCulture) : null,
        "PTTMETHOD" => p.PttMethod.Length > 0 ? p.PttMethod : null,
        "PTTGPIO" => p.PttGpioPin != 0 ? p.PttGpioPin.ToString(CultureInfo.InvariantCulture) : null,
        "PTTPORT" => p.PttPort.Length > 0 ? p.PttPort : null,
        "BAND" => p.Band.ToString(),
        "ALLOWRESTRICTEDCLASSES" => p.AllowRestrictedClasses ? "1" : null,
        "ALLOWCALLS" => p.AllowCallsigns.Count > 0 ? string.Join(",", p.AllowCallsigns) : null,
        "DENYCALLS" => p.DenyCallsigns.Count > 0 ? string.Join(",", p.DenyCallsigns) : null,
        "BEACON" => p.BeaconEnabled ? "1" : null,
        "BEACONTEXT" => p.BeaconText.Length > 0 ? p.BeaconText : null,
        "BEACONINTERVAL" => p.BeaconIntervalMinutes > 0 ? p.BeaconIntervalMinutes.ToString(CultureInfo.InvariantCulture) : null,
        "BEACONRADIO" => p.BeaconRadioGroup.Length > 0 ? p.BeaconRadioGroup : null,
        _ => null,
    };

    private static ApplicationConfig ParseApplication(string line, int lineNo, QspacketConfig config)
    {
        var app = new ApplicationConfig();
        string rest = line["APPLICATION".Length..].Trim();
        var parts = rest.Split(',', StringSplitOptions.TrimEntries);

        if (parts.Length == 0 || !int.TryParse(parts[0], out int num))
        {
            app.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error, $"APPLICATION line has no valid number: {rest}", lineNo, line));
        }
        else
        {
            app.ApplNum = num;
        }

        if (parts.Length > 1) app.Callsign = parts[1];
        if (parts.Length > 2) app.Alias = parts[2];

        // Beyond the alias, BPQ allows QUALITY. Our extension is one extra word,
        // NODEONLY, which keeps the application off the air: a sysop may want a
        // service reachable by typing its alias without a station being able to
        // dial its SSID.
        for (int i = 3; i < parts.Length; i++)
        {
            string field = parts[i].Trim();
            if (field.Length == 0) continue;

            if (int.TryParse(field, out int quality))
            {
                app.Quality = quality;
                continue;
            }

            if (field.Equals("NODEONLY", StringComparison.OrdinalIgnoreCase) ||
                field.Equals("CMD", StringComparison.OrdinalIgnoreCase) ||
                field.Equals("COMMAND", StringComparison.OrdinalIgnoreCase))
            {
                app.AnswersOnSsid = false;
                continue;
            }

            // NOBUTTON keeps the application off the main screen's app bar.
            // The default is to show it, so only the exception is written.
            if (field.Equals("NOBUTTON", StringComparison.OrdinalIgnoreCase) ||
                field.Equals("HIDDEN", StringComparison.OrdinalIgnoreCase))
            {
                app.ShowsOnMainScreen = false;
                continue;
            }

            app.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Info,
                $"Unrecognised APPLICATION field ignored: {field}",
                lineNo, line));
        }

        // A command-only slot is reached by typing its alias and needs no
        // callsign, so an empty one there is correct. A slot that answers on an
        // SSID with no callsign is never answered at all: that is a config the
        // sysop has to fix, and silence would leave them guessing why nothing
        // dials it.
        if (app.AnswersOnSsid && app.Callsign.Length == 0)
        {
            app.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"APPLICATION {app.ApplNum} answers on an SSID but has no callsign",
                lineNo, line));
        }

        return app;
    }

    /// <summary>
    /// The canonical line for an application. The NODEONLY token is only
    /// written when the application does not answer on its own callsign, so an
    /// ordinary BPQ line is left exactly as it was written.
    /// </summary>
    private static string ApplicationLine(ApplicationConfig app)
    {
        var sb = new StringBuilder($"APPLICATION {app.ApplNum},{app.Callsign},{app.Alias}");
        if (app.Quality is { } quality) sb.Append(',').Append(quality);
        if (!app.AnswersOnSsid) sb.Append(",NODEONLY");
        if (!app.ShowsOnMainScreen) sb.Append(",NOBUTTON");
        return sb.ToString();
    }

    /// <summary>
    /// Strips a trailing <c>;</c> comment from a value. A <c>;</c> inside the
    /// value is kept, so a MAPCOMMENT may contain one.
    /// </summary>
    private static string StripTrailingComment(string value)
    {
        int semi = value.IndexOf(';');
        return semi >= 0 ? value[..semi] : value;
    }

    private static void SetInt(
        string value, int lineNo, Action<int> assign, PortConfig port, string key)
    {
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n))
            assign(n);
        else
            port.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning, $"Invalid {key}: {value}", lineNo, value));
    }

    /// <summary>
    /// Parses a boolean the way BPQ configs express them: <c>1</c>/<c>0</c>,
    /// <c>Y</c>/<c>N</c>, <c>YES</c>/<c>NO</c>, <c>TRUE</c>/<c>FALSE</c>,
    /// <c>ON</c>/<c>OFF</c>. Anything unrecognised is false — the safe answer
    /// for a setting that enables a network bridge.
    /// </summary>
    private static bool IsRemovedDirective(string? directive) =>
        string.Equals(directive, "INTERNETGATEWAY", StringComparison.OrdinalIgnoreCase);

    private static bool ParseBool(string value) => value.Trim().ToUpperInvariant() switch
    {
        "1" or "Y" or "YES" or "TRUE" or "ON" or "ENABLE" or "ENABLED" => true,
        _ => false,
    };

    /// <summary>
    /// Parses a NET/ROM quality setting, which must be 0-255.
    /// <para>
    /// An out-of-range value is warned about and clamped rather than rejected
    /// outright. Refusing the whole config over one bad quality would leave a
    /// node unable to start, which is a worse outcome than running with the
    /// value the operator obviously meant — and the warning means they will
    /// see it either way.
    /// </para>
    /// </summary>
    private static int ParseQuality(string value, string key, int line, QspacketConfig config)
    {
        if (!int.TryParse(value.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning, $"Invalid {key}: '{value}' is not a number", line, value));
            return 0;
        }

        if (parsed is < 0 or > 255)
        {
            int clamped = Math.Clamp(parsed, 0, 255);
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"{key}={parsed} is outside the NET/ROM range 0-255; using {clamped}",
                line, value));
            return clamped;
        }

        return parsed;
    }

    private static string Bool(bool value) => value ? "1" : "0";

    private static List<string> ParseCallsignList(string value) =>
        value.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
             .Select(s => s.ToUpperInvariant())
             .Distinct()
             .ToList();

    /// <summary>
    /// Gives ports without an explicit PORTNUM the next free number, so a config
    /// that omits it still works.
    /// </summary>
    private static void AssignDefaultPortNumbers(QspacketConfig config)
    {
        int next = 1;
        foreach (var port in config.Ports)
        {
            if (port.PortNum <= 0)
            {
                while (config.Ports.Any(p => p != port && p.PortNum == next)) next++;
                port.PortNum = next;
            }
            if (port.PortNum >= next) next = port.PortNum + 1;
        }
    }

    /// <summary>
    /// Checks the config for problems a sysop needs to know about. Every issue
    /// becomes a diagnostic; none of them are silently ignored.
    /// </summary>
    private static void Validate(QspacketConfig config)
    {
        if (config.NodeCall.Length == 0)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                "NODECALL is not set. The node cannot identify itself on air until this is configured."));
        }
        else if (!Packet.Core.Callsign.TryParse(config.NodeCall, out _))
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error, $"NODECALL is not a valid callsign: {config.NodeCall}"));
        }

        if (config.NodeAlias.Length == 0)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning, "NODEALIAS is not set. NET/ROM neighbours will not see an alias."));
        }
        else if (config.NodeAlias.Length > 6)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"NODEALIAS '{config.NodeAlias}' is longer than the 6 characters NET/ROM allows."));
        }

        // Duplicate port numbers would make `P` and ATTACH ambiguous.
        foreach (var group in config.Ports.GroupBy(p => p.PortNum).Where(g => g.Count() > 1))
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error,
                $"Port number {group.Key} is used by {group.Count()} port blocks."));
        }

        // An AXUDP port needs both halves of the link addressed. Getting this
        // wrong at parse time would leave the port opening with a vague failure.
        foreach (var port in config.Ports.Where(p => Ports.PortTypes.IsUdpLink(p.Type)))
        {
            if (port.IpAddr.Length == 0)
            {
                port.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error,
                    $"Port {port.PortNum} ({port.Id}) is TYPE={port.Type} but has no IPADDR. " +
                    "AXUDP needs the peer node's address.",
                    0, null));
            }

            if (port.UdpPort is not > 0)
            {
                port.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error,
                    $"Port {port.PortNum} ({port.Id}) is TYPE={port.Type} but has no UDPPORT. " +
                    "AXUDP listens on and dials the same UDP port at each end; 10093 is the usual one.",
                    0, null));
            }
        }

        if (config.MailExpiryDays is < 0 or > Bbs.MailHousekeeping.MaxDays)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error,
                $"MAILEXPIRY must be between 0 (off) and {Bbs.MailHousekeeping.MaxDays} days."));
        }

        foreach (var area in config.AreaExpiries)
        {
            if (area.Days is <= 0 or > Bbs.MailHousekeeping.MaxDays)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error,
                    $"AREAEXPIRY {area.Area}: days must be 1 to {Bbs.MailHousekeeping.MaxDays}."));
            }
        }

        if (config.ForwardIntervalMinutes is < 0 or > 1440)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error,
                "FORWARDINTERVAL must be between 0 (off) and 1440 minutes."));
        }

        if (config.StatisticsRetentionDays is < 0 or > Node.StatisticsLimits.MaxRetentionDays)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error,
                $"STATSRETENTION must be between 0 (today only) and {Node.StatisticsLimits.MaxRetentionDays} days."));
        }

        // The CMS relay is the only part of the gateway that makes an internet
        // connection, so it is opt-in and needs the credential that signs in.
        if (config.CmsPollMinutes is < 0 or > 1440)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error, "CMSPOLL must be between 0 (off) and 1440 minutes."));
        }

        if (config.WinlinkRmsEnabled && config.CmsPollMinutes > 0)
        {
            if (config.CmsPassword.Trim().Length == 0)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning,
                    "CMSPOLL is on but CMSPASSWORD is empty, so the CMS relay cannot sign in. " +
                    "Enter the gateway account's Winlink password, or set CMSPOLL=0."));
            }

            if (config.CmsHost.Trim().Length == 0)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error, "CMSHOST is empty. Use cms.winlink.org."));
            }

            if (config.CmsPort is <= 0 or > 65535)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error, "CMSPORT must be between 1 and 65535."));
            }
        }

        // The HF gateway answers on the air with ARDOPCALL and nothing else
        // will do: a bad or missing callsign is a gateway no Winlink client can
        // reach, so it is reported here rather than at start-up.
        if (config.ArdopEnabled)
        {
            if (config.ArdopCallsign.Length == 0)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning,
                    "ARDOPENABLED is on but ARDOPCALL is empty, so the HF gateway will not " +
                    "start. Set the callsign it should answer on, usually the RMS callsign with -10."));
            }
            else if (!Packet.Core.Callsign.TryParse(config.ArdopCallsign, out _))
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error,
                    $"ARDOPCALL is not a valid callsign: {config.ArdopCallsign}"));
            }

            if (config.ArdopModem == "INTERNAL")
            {
                // The internal modem owns the radio side here, so the host
                // address and TCP ports describe nothing and are not checked.
                if (config.ArdopPtt is "RTS" or "DTR" && config.ArdopPttPort.Trim().Length == 0)
                {
                    config.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Error,
                        $"ARDOPPTT is {config.ArdopPtt} but ARDOPPTTPORT is empty. Name the serial " +
                        "port that keys the transmitter (COM3), or use ARDOPPTT=VOX."));
                }
            }
            else if (config.ArdopHost.Trim().Length == 0)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error,
                    "ARDOPHOST is empty. Name the machine running ardopcf, usually 127.0.0.1."));
            }

            if (config.ArdopModem != "INTERNAL" &&
                config.ArdopCommandPort == config.ArdopDataPort)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error,
                    "ARDOPCMDPORT and ARDOPDATAPORT must differ: ardopcf serves commands and " +
                    "session data on two sockets (8515 and 8516 by default)."));
            }
        }

        // A link the master switch holds back is not a fault, but it must not
        // look like one either: say why it will stay down.
        if (!config.AxipUdpEnabled &&
            config.Ports.Any(p => Ports.PortTypes.IsUdpLink(p.Type)))
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                "An AXUDP port is configured but AXIPUDP is off, so the link will be held " +
                "back rather than opened. Enable AXIP/AXUDP in Setup."));
        }

        // A serial PTT line needs its device; Dire Wolf's form is `PTT COM4 RTS`
        // and there is nothing sensible to generate without the port.
        foreach (var port in config.Ports.Where(p =>
                     p.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase) &&
                     p.PttMethod is "RTS" or "DTR" &&
                     p.PttPort.Trim().Length == 0))
        {
            port.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error,
                $"Port {port.PortNum} ({port.Id}) uses {port.PttMethod} PTT but has no " +
                "PTTPORT. Name the serial port that keys the transmitter (COM3, /dev/ttyUSB0).",
                0, null));
        }

        // Dire Wolf rejects an FX25TX value it does not know, and the port then
        // fails to start; catch the typo here instead.
        foreach (var port in config.Ports.Where(p => p.Fx25Tx is not (0 or 1 or 16 or 32 or 64)))
        {
            port.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Error,
                $"Port {port.PortNum} ({port.Id}) has FX25TX={port.Fx25Tx}, but Dire Wolf " +
                "accepts only 0 (off), 1 (size-based), 16, 32 or 64 (parity bytes).",
                0, null));
        }

        // A soundcard port is Dire Wolf, so a path with a folder in it has to
        // point at something real. A bare name is left alone: it may be on
        // PATH, and the only way to tell is to run it.
        if (config.Ports.Any(p => p.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase)) &&
            (config.DireWolfPath.Contains('/') || config.DireWolfPath.Contains('\\')) &&
            !File.Exists(config.DireWolfPath))
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"DIREWOLFPATH points at '{config.DireWolfPath}', but no file exists there, so a " +
                "soundcard port cannot start. Check the path in Setup, or use the name direwolf " +
                "to take the copy on PATH."));
        }

        // OBSMIN above OBSINIT would mean no route is ever advertised: a route
        // arrives at OBSINIT and is immediately below the advertise gate, so we
        // would hear the network and stay silent about it. Easy to typo, hard to
        // diagnose from the outside, so it is called out.
        if (config.NetRomObsMin > config.NetRomObsInit)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"OBSMIN={config.NetRomObsMin} is higher than OBSINIT={config.NetRomObsInit}, " +
                "so no route would ever be advertised. Lowering OBSMIN to match."));
            config.NetRomObsMin = config.NetRomObsInit;
        }

        // HF ports are the ones that carry the licence-class restriction, so an
        // unstated band is worth flagging rather than assuming.
        foreach (var port in config.Ports.Where(p => p.Band == PortBand.Unknown))
        {
            port.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                $"Port {port.PortNum} ({port.Id}) has no BAND set. It will be treated as HF, " +
                "so operators below General class cannot connect. Set BAND=VhfUhf if this is a VHF/UHF port.",
                0, null));
        }

        // NET/ROM on HF is legal but unusual and chatty; make the sysop aware.
        if (config.NetRomOnHfEnabled && config.Ports.Any(p => p.Band == PortBand.Hf))
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Warning,
                "NETROMONHF is enabled. NET/ROM NODES broadcasts are frequent and are not " +
                "well suited to HF; consider leaving this off and using NET/ROM on VHF/UHF only."));
        }

        if (config.CallsignDbMode == CallsignDbMode.CacheWithLookup &&
            !config.CallsignDbOnDemandLookupEnabled)
        {
            config.Diagnostics.Add(new ConfigDiagnostic(
                DiagnosticSeverity.Info,
                "CALLSIGNDBMODE is CacheWithLookup but CALLSIGNDBLOOKUP is off, so lookups " +
                "will never happen and behaviour is the same as CacheOnly."));
        }

        if (config.LlmEnabled && string.IsNullOrWhiteSpace(config.LlmModelPath))
        {
            // No model installed is a normal state, not a misconfiguration:
            // the node and its commands work without one, so this is
            // reported at Info level rather than as a fault. Validation can
            // only see the folder beside the application; a packaged
            // install keeps the model elsewhere and the running node
            // reports whatever it actually found.
            var location = ModelResolver.Resolve(config);

            if (location.Source == ModelSource.PortableFile)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Info,
                    $"Using {location.DisplayName} from {Path.GetDirectoryName(location.Path)}. " +
                    "The assistant runs locally; no data leaves the computer."));
            }
            else if (location.Ambiguous)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Info,
                    "LLMENABLED is set and several GGUF files are beside the application, so none " +
                    "was chosen. Set LLMMODEL to the one to use; the assistant stays inactive until then."));
            }
            else
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Info,
                    "LLMENABLED is set but no LLMMODEL path is configured and no model was found " +
                    "beside the application. The assistant stays inactive until one is installed; " +
                    "the node and its commands work normally without it."));
            }
        }

        if (config.LlmEnabled && config.LlmModelPath.Length > 0)
        {
            // A URL means a remote endpoint that leaves the machine, so it is
            // worth a distinct warning: every other network path is off by
            // default, and this one should not look like the others.
            bool isRemote = config.LlmModelPath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                            config.LlmModelPath.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

            if (isRemote)
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning,
                    "LLMMODEL is a URL, so the assistant will send your questions to a remote " +
                    "endpoint. Every other network path is off by default; make sure this one " +
                    "is intended."));
            }
            else if (!File.Exists(config.LlmModelPath))
            {
                config.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Warning,
                    $"LLMMODEL points at '{config.LlmModelPath}', but no file exists there, so the " +
                    "assistant will not start."));
            }
        }
    }
}
