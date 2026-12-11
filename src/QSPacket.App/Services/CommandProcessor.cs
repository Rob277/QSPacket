using System.Text;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Services;

namespace QSPacket.App.Services;

/// <summary>
/// The traditional node command set.
/// <para>
/// A sysop coming from BPQ expects <c>PORTS</c>, <c>NODES</c>, <c>MHEARD</c> and
/// the rest to behave the way they always have. These commands work on the core
/// directly, so the same command surface can later be served over RF to a
/// connecting station without any of this changing.
/// </para>
/// </summary>
public sealed class CommandProcessor
{
    private readonly NodeRuntime _runtime;
    private QspacketConfig _config;
    private LicenseDatabase? _licenses;
    private AccessPolicy? _policy;
    private readonly Func<int, bool>? _isPortRunning;

    /// <summary>
    /// NET/ROM routing, when it is running. Null before startup, and after a
    /// shutdown, which is what the NETROM command reports rather than pretending
    /// routing is active.
    /// </summary>
    public NetRomService? NetRom { get; set; }

    /// <summary>LLM assistant, when configured and enabled.</summary>
    public LlmCommandService? Llm { get; set; }

    public CommandProcessor(
        NodeRuntime runtime,
        QspacketConfig config,
        LicenseDatabase? licenses = null,
        Func<int, bool>? isPortRunning = null)
    {
        _runtime = runtime;
        _config = config;
        _licenses = licenses;
        _isPortRunning = isPortRunning;
    }

    public void UpdateConfig(QspacketConfig config) => _config = config;

    /// <summary>
    /// The configuration in force. NET/ROM reports the tuning currently active,
    /// and a config reload changes it without restarting the node.
    /// </summary>
    private QspacketConfig CurrentConfig() => _config;

    /// <summary>
    /// Points the processor at the licence database.
    /// <para>
    /// Separate from the constructor because the database is loaded
    /// asynchronously after startup, and an import can replace it at any time.
    /// Without this, LOOKUP would report no database even once one is loaded.
    /// </para>
    /// </summary>
    public void UpdateLicenses(LicenseDatabase? licenses)
    {
        _licenses = licenses;
        _policy = licenses is null ? null : new AccessPolicy(licenses);
    }

    /// <summary>True when a licence database is available to query.</summary>
    public bool HasLicenses => _licenses is not null;

    /// <summary>
    /// How many licence checks were asked for while no record could answer them:
    /// either no database is loaded or it holds no records. The assistant's
    /// rules read this, so an empty file that quietly blocks every lookup is
    /// raised once rather than never.
    /// </summary>
    public int LicenceChecksWithEmptyDatabase { get; private set; }

    private void NoteLicenceCheckIfEmpty()
    {
        if (_licenses is null || _licenses.RecordCount == 0)
            LicenceChecksWithEmptyDatabase++;
    }

    /// <summary>
    /// Runs a command and returns its output, or null when the command is not
    /// recognised. Returning null rather than throwing lets the caller offer
    /// the assistant as a fallback.
    /// </summary>
    public async Task<string?> ExecuteAsync(string input, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;

        var parts = input.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string command = parts[0].ToUpperInvariant();

        return command switch
        {
            "STATUS" or "S" => Status(),
            "PORTS" or "P" => Ports(),
            "APPS" or "APPLICATIONS" => Applications(),
            "NODES" or "N" => Nodes(),
            "ROUTES" or "R" => Routes(),
            "MHEARD" or "MH" => Mheard(parts.Length > 1 ? parts[1] : null),
            "LINKS" or "L" => Links(),
            "USERS" => Users(),
            "INFO" or "I" => Info(),
            "WARNINGS" => Warnings(),
            "UNMAPPED" => Unmapped(),
            "STATS" => Stats(),
            "LOOKUP" or "LICENCE" or "LICENSE" => await LookupAsync(parts, cancellationToken),
            "LICSTATUS" or "LICENSESTATUS" or "DBSTATUS" => LicenseStatus(),
            "LICCHECK" => await LicenseCheckAsync(parts, cancellationToken),
            "NETROM" or "NODESINFO" => NetRomInfo(),
            "NODESTEST" => NodesTest(),
            "FWD" or "FORWARD" => ForwardList(),
            "FWDLIST" => ForwardList(),
            "ASK" => await AskAsync(input, cancellationToken),
            "CONFIRM" => ConfirmAction(),
            "HELP" or "?" => Help(),
            _ => null,
        };
    }

    /// <summary>Commands the console offers for completion.</summary>
    public static IReadOnlyList<string> CommandNames { get; } =
    [
        "STATUS", "PORTS", "APPS", "NODES", "ROUTES", "MHEARD", "LINKS",
        "USERS", "INFO", "WARNINGS", "UNMAPPED", "STATS",
        "LOOKUP", "LICSTATUS", "LICCHECK", "NETROM", "NODESTEST",
        "FWD", "FWDLIST", "ASK", "HELP",
    ];

    // ------------------------------------------------------------------ commands

    private string Status()
    {
        var sb = new StringBuilder();

        // On a first run there is no callsign yet. Say so, rather than printing
        // a label with nothing after it.
        if (_runtime.Identity.NodeCall.Length == 0)
            sb.AppendLine("Node      : not configured — run the Setup Wizard");
        else
            sb.AppendLine($"Node      : {_runtime.Identity.NodeCall}" +
                          (_runtime.Identity.NodeAlias.Length > 0 ? $" ({_runtime.Identity.NodeAlias})" : ""));

        if (_runtime.Identity.Locator.Length > 0)
            sb.AppendLine($"Locator   : {_runtime.Identity.Locator}");

        int up = _runtime.Ports.Count(p => p.IsActive);
        sb.AppendLine($"Ports     : {up} of {_runtime.Ports.Count} up");
        sb.AppendLine($"Nodes     : {_runtime.RoutingTable.NodeCount} known, {_runtime.RoutingTable.RouteCount} routes");
        sb.AppendLine($"Links     : {_runtime.Links.Count} connected, {_runtime.Users.Count} users");
        sb.AppendLine($"Heard     : {_runtime.Mheard.Count} stations");
        sb.AppendLine($"Traffic   : {_runtime.Stats.TotalFramesTx} tx, {_runtime.Stats.TotalFramesRx} rx");
        sb.AppendLine($"Uptime    : {FormatUptime(_runtime.Stats.Uptime)}");

        if (_config.HasErrors)
            sb.AppendLine($"Config    : {_config.Diagnostics.Count(d => d.Severity == DiagnosticSeverity.Error)} error(s) — see WARNINGS");

        return sb.ToString();
    }

    private string Ports()
    {
        var ports = _runtime.Ports;
        if (ports.Count == 0) return "No ports are configured.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"#",-3} {"Name",-20} {"Type",-9} {"Proto",-7} {"Band",-9} {"State",-6} {"Q",-4} {"TX",-7} {"RX",-7} {"Bad",-5} Reason");
        sb.AppendLine(new string('-', 100));

        foreach (var p in ports.OrderBy(p => p.PortNum))
        {
            sb.AppendLine(
                $"{p.PortNum,-3} {Truncate(p.Id, 20),-20} {Truncate(p.Type, 9),-9} {Truncate(p.Protocol, 7),-7} " +
                $"{(_config.Ports.FirstOrDefault(c => c.PortNum == p.PortNum)?.Band.ToString() ?? "Unknown"),-9} " +
                $"{(p.IsActive ? "UP" : "DOWN"),-6} {p.Quality,-4} {p.FramesTx,-7} {p.FramesRx,-7} {p.FramesBad,-5} " +
                $"{p.StatusMessage ?? ""}");
        }

        return sb.ToString();
    }

    private string Applications()
    {
        if (_config.Applications.Count == 0) return "No applications are configured.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"#",-3} {"Callsign",-12} {"Alias",-10} {"Quality",-8} Reach");
        sb.AppendLine(new string('-', 56));

        foreach (var app in _config.Applications.OrderBy(a => a.ApplNum))
            sb.AppendLine(
                $"{app.ApplNum,-3} {app.Callsign,-12} {app.Alias,-10} {app.Quality?.ToString() ?? "-",-8} " +
                (app.AnswersOnSsid ? "own callsign" : "node command"));

        return sb.ToString();
    }

    private string Nodes()
    {
        var nodes = _runtime.RoutingTable.Nodes
            .OrderByDescending(n => n.Quality)
            .ThenBy(n => n.Callsign, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (nodes.Count == 0)
            return "No nodes known. NET/ROM routing information arrives as NODES broadcasts are heard.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"Callsign",-12} {"Alias",-10} {"Quality",-8} Routes");
        sb.AppendLine(new string('-', 44));

        foreach (var n in nodes)
            sb.AppendLine($"{n.Callsign,-12} {Truncate(n.Alias, 10),-10} {n.Quality,-8} {n.Routes.Count}");

        return sb.ToString();
    }

    private string Routes()
    {
        var routes = _runtime.RoutingTable.AllRoutes
            .OrderByDescending(r => r.Quality)
            .ThenBy(r => r.DestinationCall, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (routes.Count == 0) return "No routes known.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"Destination",-12} {"Alias",-10} {"Via",-12} {"Port",-6} {"Quality",-8} {"Age",-5} Type");
        sb.AppendLine(new string('-', 76));

        foreach (var r in routes)
        {
            sb.AppendLine(
                $"{r.DestinationCall,-12} {Truncate(r.DestinationAlias, 10),-10} {r.NeighbourCall,-12} " +
                $"{r.Port,-6} {r.Quality,-8} {r.ObsolescenceCount,-5} {(r.IsFixed ? "fixed" : "heard")}");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Reports what NET/ROM is doing: how much has been heard, what is known,
    /// and when we last broadcast.
    /// <para>
    /// A routing table that stays empty has several possible causes — no
    /// neighbours in range, broadcasts not being heard, or a sysop's tuning
    /// excluding everything — and they look identical from the outside. These
    /// counters are what tells them apart.
    /// </para>
    /// </summary>
    private string NetRomInfo()
    {
        if (NetRom is null) return "NET/ROM is not running.";

        var config = CurrentConfig();
        var sb = new StringBuilder();

        sb.AppendLine("NET/ROM routing");
        sb.AppendLine(new string('-', 60));
        sb.AppendLine($"State                : {(NetRom.IsRunning ? "running" : "stopped")}");
        sb.AppendLine($"Broadcasts heard     : {NetRom.BroadcastsHeard}");
        sb.AppendLine($"Broadcasts sent      : {NetRom.BroadcastsSent}");
        sb.AppendLine($"Malformed broadcasts : {NetRom.MalformedBroadcasts}");
        sb.AppendLine($"Destinations known   : {_runtime.RoutingTable.NodeCount}");
        sb.AppendLine($"Routes known         : {_runtime.RoutingTable.RouteCount}");
        sb.AppendLine($"Last broadcast       : " +
                      (NetRom.LastBroadcastAt?.LocalDateTime.ToString("HH:mm:ss") ?? "never"));
        sb.AppendLine();
        sb.AppendLine("Tuning");
        sb.AppendLine(new string('-', 60));
        sb.AppendLine($"NODESINTERVAL        : {config.NodesIntervalMinutes} minute(s)");
        sb.AppendLine($"OBSINIT              : {config.NetRomObsInit}");
        sb.AppendLine($"OBSMIN               : {config.NetRomObsMin}");
        sb.AppendLine($"MINQUAL              : {config.NetRomMinQuality}");
        sb.AppendLine($"MAXNODES             : {config.NetRomMaxNodes}");
        sb.AppendLine($"NETROMONHF           : {(config.NetRomOnHfEnabled ? "enabled" : "disabled (HF silent)")}");

        if (NetRom.BroadcastsHeard == 0)
        {
            sb.AppendLine();
            sb.AppendLine("Nothing has been heard yet. Either no neighbour is in range, or none is");
            sb.AppendLine("broadcasting. NODES broadcasts are sent at each node's own interval.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Injects a synthetic NODES broadcast, so the routing path can be proved
    /// working without waiting for a real neighbour to appear.
    /// <para>
    /// This is a diagnostic, and it is deliberately noisy about that: it puts
    /// no frames on the air, so it cannot be mistaken for evidence of RF
    /// activity. What it does prove is that ingest, quality arithmetic, the
    /// self-guard and the display bridge all work end to end.
    /// </para>
    /// </summary>
    private string NodesTest()
    {
        if (NetRom is null) return "NET/ROM is not running.";

        string report = NetRom.InjectTestBroadcast("GB7TST-0", "TESTND", "GB7TST-0", 200);

        return report + Environment.NewLine +
               "This was a synthetic frame: nothing was transmitted. " +
               "Run ROUTES to see the result.";
    }

    private string ForwardList()
    {
        var peers = _config.ForwardPeers;
        if (peers.Count == 0) return "No forwarding peers are configured.";

        var sb = new StringBuilder();
        sb.AppendLine("Forwarding peers:");
        sb.AppendLine("Callsign       Personal  Port");
        foreach (var p in peers)
            sb.AppendLine($"{p.Callsign,-14} {(p.ForwardPersonalMail ? "yes" : "no"),-9} {p.PortNum}");
        return sb.ToString();
    }

    private string Mheard(string? portFilter)
    {
        var entries = _runtime.Mheard.Entries;

        if (portFilter is not null && int.TryParse(portFilter, out int portNum))
            entries = _runtime.Mheard.ForPort(portNum).ToList();

        if (entries.Count == 0)
            return portFilter is not null ? $"Nothing heard on port {portFilter}." : "Nothing heard yet.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"Callsign",-12} {"Port",-6} {"Heard",-10} {"Frames",-8} Signal");
        sb.AppendLine(new string('-', 52));

        foreach (var m in entries)
        {
            sb.AppendLine(
                $"{m.Call,-12} {m.Port,-6} {m.LastHeard.LocalDateTime:HH:mm:ss}  {m.FrameCount,-8} " +
                // Unmeasured signal shows as a dash, not a fabricated number.
                (m.SignalLevelDbm is { } dbm ? $"{dbm:F0} dBm" : "—"));
        }

        return sb.ToString();
    }

    private string Links()
    {
        var links = _runtime.Links;
        if (links.Count == 0) return "No links are connected.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"Remote",-12} {"Local",-12} {"Port",-6} {"State",-14} {"Q",-5} Outstanding");
        sb.AppendLine(new string('-', 68));

        foreach (var l in links)
            sb.AppendLine($"{l.RemoteCall,-12} {l.LocalCall,-12} {l.Port,-6} {l.State,-14} {l.Quality,-5} {l.FramesOutstanding}");

        return sb.ToString();
    }

    private string Users()
    {
        var users = _runtime.Users;
        if (users.Count == 0) return "No users are connected.";

        var sb = new StringBuilder();
        sb.AppendLine($"{"Callsign",-12} {"Port",-6} {"Mode",-10} {"Role",-8} Connected");
        sb.AppendLine(new string('-', 56));

        foreach (var u in users)
            sb.AppendLine($"{u.Call,-12} {u.Port,-6} {u.Mode,-10} {u.Role,-8} {u.ConnectedAt.LocalDateTime:HH:mm:ss}");

        return sb.ToString();
    }

    private string Info()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{_runtime.Identity.NodeCall}" +
                      (_runtime.Identity.NodeAlias.Length > 0 ? $" ({_runtime.Identity.NodeAlias})" : ""));
        if (_runtime.Identity.MapComment.Length > 0)
            sb.AppendLine(_runtime.Identity.MapComment);
        if (_runtime.Identity.Locator.Length > 0)
            sb.AppendLine($"Locator {_runtime.Identity.Locator}");
        if (_runtime.Identity.ControlOperators.Count > 0)
            sb.AppendLine($"Control operator(s): {string.Join(", ", _runtime.Identity.ControlOperators)}");
        return sb.ToString();
    }

    private string Warnings()
    {
        var diagnostics = _config.AllDiagnostics.ToList();
        if (diagnostics.Count == 0) return "No configuration warnings.";

        var sb = new StringBuilder();
        foreach (var d in diagnostics.OrderBy(d => d.Severity).ThenBy(d => d.LineNumber))
        {
            string where = d.LineNumber > 0 ? $" (line {d.LineNumber})" : "";
            sb.AppendLine($"[{d.Severity}] {d.Message}{where}");
        }

        return sb.ToString();
    }

    private string Unmapped()
    {
        var lines = _config.PreservedLines.Where(l => !l.IsCommentOrBlank).ToList();
        var portLines = _config.Ports.SelectMany(p =>
            p.PreservedLines.Where(l => !l.IsCommentOrBlank)
                .Select(l => (Port: p.PortNum, Line: l))).ToList();

        if (lines.Count == 0 && portLines.Count == 0)
            return "No unmapped configuration directives. Every setting is understood by QSPacket.";

        var sb = new StringBuilder();
        sb.AppendLine("These directives were kept as-is because QSPacket does not model them.");
        sb.AppendLine("They are preserved when the config is saved.");
        sb.AppendLine();

        foreach (var line in lines)
            sb.AppendLine($"  line {line.LineNumber,-6} global    {line.Text}");

        foreach (var (port, line) in portLines)
            sb.AppendLine($"  line {line.LineNumber,-6} port {port,-3} {line.Text}");

        return sb.ToString();
    }

    private string Stats()
    {
        var stats = _runtime.Stats;
        var sb = new StringBuilder();
        sb.AppendLine($"Started      : {stats.StartedAt.LocalDateTime:yyyy-MM-dd HH:mm:ss}");
        sb.AppendLine($"Uptime       : {FormatUptime(stats.Uptime)}");
        sb.AppendLine($"Frames TX    : {stats.TotalFramesTx}");
        sb.AppendLine($"Frames RX    : {stats.TotalFramesRx}");
        sb.AppendLine($"Bytes TX     : {stats.TotalBytesTx}");
        sb.AppendLine($"Bytes RX     : {stats.TotalBytesRx}");
        sb.AppendLine($"Circuits     : {stats.ActiveCircuits} of {stats.MaxCircuits}");
        sb.AppendLine($"Buffers      : {stats.FreeBuffers} free of {stats.TotalBuffers}");
        return sb.ToString();
    }

    private async Task<string> LookupAsync(string[] parts, CancellationToken cancellationToken)
    {
        if (parts.Length < 2)
            return "Usage: LOOKUP <callsign>";

        string call = parts[1];
        if (parts.Length != 2 || !System.Text.RegularExpressions.Regex.IsMatch(call, @"^(?=.*[0-9])[A-Za-z0-9]{2,6}(?:-[0-9]{1,2})?$"))
            return "Please provide a callsign, for example: LOOKUP W4RSW. 'My callsign' is not known from the desktop session.";

        NoteLicenceCheckIfEmpty();

        if (_licenses is null)
        {
            return "No licence database is loaded, so callsigns cannot be verified.\n" +
                   "Open Setup → Callsigns to choose a database mode and import one.";
        }

        var result = await _licenses.LookupAsync(call, cancellationToken);

        if (!result.Found)
            return $"{LicenseDatabase.Bare(call)}: {result.FailureReason}";

        return LicenseDisplay.FormatLookupReply(result.Record!);
    }

    /// <summary>
    /// Reports what the licence database is doing and how current it is.
    /// <para>
    /// Worth its own command because a sysop's first question when a callsign
    /// fails to resolve is whether the database is empty, stale, or simply
    /// does not have that record.
    /// </para>
    /// </summary>
    private string LicenseStatus()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Mode            : {DescribeMode(_config.CallsignDbMode)}");

        if (_licenses is null)
        {
            sb.AppendLine("Status          : not loaded");
            sb.AppendLine();
            sb.AppendLine("Open Setup → Callsigns to choose a mode and import a database.");
            return sb.ToString();
        }

        sb.AppendLine($"Records         : {_licenses.RecordCount:N0}");
        sb.AppendLine($"Cached          : {_licenses.CacheCount:N0}");

        sb.AppendLine(_licenses.DatabaseAsOf is { } asOf
            ? $"Built           : {asOf.LocalDateTime:yyyy-MM-dd HH:mm}"
            : "Built           : never");

        sb.AppendLine(_licenses.SupersededRecordCount > 0
            ? $"Duplicates      : {_licenses.SupersededRecordCount:N0} superseded"
            : "Duplicates      : none");

        sb.AppendLine($"Refresh interval: {_config.CallsignDbRefreshIntervalDays} day(s) (0 = off)");
        sb.AppendLine($"On-demand lookup: {OnOff(_config.CallsignDbOnDemandLookupEnabled)}");

        if (_config.CallsignDbOnDemandLookupEnabled && _config.CallsignDbMode != CallsignDbMode.CacheWithLookup)
        {
            sb.AppendLine();
            sb.AppendLine("Note: on-demand lookup is enabled but the mode does not use it.");
        }

        if (_licenses.RecordCount == 0)
        {
            sb.AppendLine();
            sb.AppendLine("The database is empty, so every callsign is unverified and gets no RF access on any band.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Answers "would this callsign get onto this port?" without waiting for
    /// someone to try.
    /// <para>
    /// Worth having because the answer is not obvious from the licence class
    /// alone: a deny list, an allow list and the restricted-class override all
    /// change it, and a sysop checking their own configuration should be able
    /// to see the decision the node would actually make.
    /// </para>
    /// </summary>
    private async Task<string> LicenseCheckAsync(string[] parts, CancellationToken cancellationToken)
    {
        if (parts.Length < 3)
            return "Usage: LICCHECK <callsign> <port>";

        string call = parts[1];

        if (!int.TryParse(parts[2], out int portNum))
            return $"'{parts[2]}' is not a port number. Use PORTS to see them.";

        var port = _config.FindPort(portNum);
        if (port is null)
            return $"There is no port {portNum} in the configuration.";

        NoteLicenceCheckIfEmpty();

        if (_policy is null)
        {
            return "No licence database is loaded, so the node would admit this station " +
                   "without any licence check.\n" +
                   "Import a database from Setup → Callsigns to enforce the restriction.";
        }

        var decision = await _policy.CheckAsync(call, port, cancellationToken);

        var sb = new StringBuilder();
        sb.AppendLine($"{LicenseDatabase.Bare(call)} on port {port.PortNum} ({port.Id}, band {port.Band})");
        sb.AppendLine($"Decision : {(decision.IsAllowed ? "ALLOW" : "DENY")}");
        sb.AppendLine($"Reason   : {decision.Reason}");

        if (decision.LicenseClass != LicenseClass.Unknown)
            sb.AppendLine($"Class    : {decision.LicenseClass.ToDisplayName()}");

        if (decision.IsPrivileged)
            sb.AppendLine("Note     : allowed by an explicit sysop setting, not the licence class alone.");

        return sb.ToString();
    }

    private static string DescribeMode(CallsignDbMode mode) => mode switch
    {
        CallsignDbMode.FullLocalDatabase => "full local database",
        CallsignDbMode.CacheWithLookup => "cache with on-demand lookup",
        _ => "cache only",
    };

    private static string OnOff(bool value) => value ? "on" : "off";

    private static string Help()
    {
        var sb = new StringBuilder();
        sb.AppendLine("Commands:");
        sb.AppendLine("  STATUS              node identity, port and traffic summary");
        sb.AppendLine("  PORTS               every configured port and its real state");
        sb.AppendLine("  APPS                applications attached to the node");
        sb.AppendLine("  NODES               NET/ROM nodes heard");
        sb.AppendLine("  ROUTES              routes, with quality and age");
        sb.AppendLine("  MHEARD [port]       stations recently heard");
        sb.AppendLine("  LINKS               connected links");
        sb.AppendLine("  USERS               stations using the node");
        sb.AppendLine("  INFO                the node's own description");
        sb.AppendLine("  WARNINGS            configuration problems, with line numbers");
        sb.AppendLine("  UNMAPPED            directives kept but not understood");
        sb.AppendLine("  STATS               counters and uptime");
        sb.AppendLine("  LOOKUP <call>       licence class and location for a callsign");
        sb.AppendLine("  LICSTATUS           licence database mode, size and freshness");
        sb.AppendLine("  LICCHECK <call> <p> whether a callsign would be allowed on a port");
        sb.AppendLine("  FWD/FWDLIST         BBS forwarding status");
        sb.AppendLine("  ASK <query>         plain-English assistant (try: ASK show ports)");
        sb.AppendLine("  HELP                this list");
        return sb.ToString();
    }

    // --------------------------------------------------------------- LLM

    private async Task<string> AskAsync(string input, CancellationToken cancellationToken)
    {
        if (Llm is null || !Llm.IsAvailable)
            return "The LLM assistant is not configured or enabled. Enable it in Setup → Assistant.";

        var request = input.AsSpan(3).Trim().ToString();
        if (request.Length == 0)
            return "What would you like to ask? Example: ASK show me the ports";
        if (request.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
            request.Equals("reset", StringComparison.OrdinalIgnoreCase) ||
            request.Equals("new", StringComparison.OrdinalIgnoreCase))
        {
            Llm.ClearHistory("console");
            _pendingCommand = null;
            return "Assistant conversation and pending confirmation cleared.";
        }

        var result = await Llm.ProcessAsync(request, stationId: "console", cancellationToken).ConfigureAwait(false);

        if (result.RequiresConfirmation)
        {
            _pendingCommand = result.Command;
            return $"{result.Explanation}\n\nCommand to execute: {result.Command}\n"
                   + "Press Enter in the bar above the command box to run it, or Esc to cancel.";
        }

        if (result.IsDirectAnswer)
            return result.Explanation;

        return result.Explanation + Environment.NewLine + Environment.NewLine + (result.CommandResult ?? "");
    }

    /// <summary>
    /// Confirms and executes a pending mutation. Called when the user types
    /// CONFIRM after an ASK that returned a gated command.
    /// </summary>
    public string ConfirmAction()
    {
        if (_pendingCommand is null) return "Nothing to confirm.";
        string cmd = _pendingCommand;
        _pendingCommand = null;
        return Llm?.ExecuteConfirmed(cmd) ?? "Assistant is not available.";
    }

    private string? _pendingCommand;

    /// <summary>
    /// The action the assistant asked to run and is still waiting on, so the
    /// desktop can show it in a confirmation bar. Null when nothing waits.
    /// </summary>
    public string? PendingCommand => _pendingCommand;

    /// <summary>Drops a waiting action, so a later CONFIRM has nothing to run.</summary>
    public void DiscardPendingCommand() => _pendingCommand = null;

    // ------------------------------------------------------------------ helpers

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1) return $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m";
        if (uptime.TotalHours >= 1) return $"{(int)uptime.TotalHours}h {uptime.Minutes}m";
        if (uptime.TotalMinutes >= 1) return $"{(int)uptime.TotalMinutes}m {uptime.Seconds}s";
        return $"{(int)uptime.TotalSeconds}s";
    }

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..(length - 1)] + "…";
}
