using QSPacket.Core.Config;

namespace QSPacket.Core.Node;

/// <summary>One labelled fact on the port details panel.</summary>
public sealed record PortDiagnosticLine(string Label, string Value);

/// <summary>
/// Everything the UI can say about one port, in words, worked out once.
/// <para>
/// A sysop looking at a dead port asks four questions in order: is it down, why,
/// when did it last work, and what is it connected to. The answers are scattered
/// across the port status, the port's config, the traffic counters and the
/// runtime log, so they are gathered here where a test can check them and the
/// window only has to draw them.
/// </para>
/// <para>
/// A value that is genuinely unknown reads as "not known" or "never". Nothing
/// here guesses at a device, a rate or a fault: a panel that says a soundcard is
/// fine without opening it is worse than one that says nothing.
/// </para>
/// </summary>
public sealed record PortDiagnostics(
    int PortNum,
    string Id,
    bool IsActive,
    string State,
    string DownReason,
    string LastTx,
    string LastRx,
    string TxRate,
    string RxRate,
    string Transport,
    string AudioDevice,
    string Ptt,
    string BadFrames,
    string LastError,
    PortFaultChain? Chain = null,
    int? AudioLevel = null)
{
    /// <summary>How many error events the log keeps for matching, newest first.</summary>
    public const int ErrorScanLimit = 200;

    public static PortDiagnostics Build(
        PortStatus status,
        PortConfig? config,
        IEnumerable<RuntimeEvent> events,
        double txPerMinute,
        double rxPerMinute,
        string? direWolfPath = null,
        int? audioLevel = null)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(events);

        return new PortDiagnostics(
            status.PortNum,
            status.Id.Length > 0 ? status.Id : $"port {status.PortNum}",
            status.IsActive,
            status.IsActive ? "Up" : "Down",
            status.IsActive ? "" : Reason(status),
            Clock(status.LastTx),
            Clock(status.LastRx),
            Rate(txPerMinute),
            Rate(rxPerMinute),
            TransportWord(config),
            AudioWord(config),
            PttWord(config),
            status.FramesBad == 0
                ? "none"
                : status.FramesBad == 1 ? "1 bad frame" : $"{status.FramesBad} bad frames",
            LastErrorFor(status, config, events),
            PortFaultChain.Build(status, config, direWolfPath),
            audioLevel);
    }

    /// <summary>The rows the details panel shows, in the order a fault is read.</summary>
    public IReadOnlyList<PortDiagnosticLine> Lines
    {
        get
        {
            var lines = new List<PortDiagnosticLine> { new("State", State) };

            if (DownReason.Length > 0) lines.Add(new("Why", DownReason));

            lines.Add(new("Last TX", LastTx));
            lines.Add(new("Last RX", LastRx));
            lines.Add(new("Rate", $"in {RxRate}, out {TxRate}"));
            lines.Add(new("Link", Transport));
            lines.Add(new("Audio", AudioDevice));
            if (AudioLevelText.Length > 0) lines.Add(new("Level", AudioLevelText));
            lines.Add(new("PTT", Ptt));
            lines.Add(new("Bad frames", BadFrames));
            lines.Add(new("Last error", LastError));

            return lines;
        }
    }

    /// <summary>
    /// The last audio level Dire Wolf reported. Relative, not a signal report,
    /// so the line says where the number comes from.
    /// </summary>
    public string AudioLevelText => AudioLevel is { } level
        ? $"{level} (relative, from Dire Wolf)"
        : "";

    /// <summary>One line for a tooltip or a compact list.</summary>
    public string Summary => IsActive
        ? $"{Id} up, {Transport}"
        : $"{Id} down: {(DownReason.Length == 0 ? "no reason given" : DownReason)}";

    private static string Reason(PortStatus status) =>
        string.IsNullOrWhiteSpace(status.StatusMessage) ? "down, no reason given" : status.StatusMessage;

    private static string Clock(DateTimeOffset? at) =>
        at is { } moment ? moment.LocalDateTime.ToString("HH:mm:ss") : "never";

    /// <summary>
    /// A rate too small to see is "idle", not "0.0/min": a silent port and a
    /// broken counter should not read the same way.
    /// </summary>
    private static string Rate(double perMinute) =>
        perMinute < 0.05 ? "idle" : $"{perMinute:0.0}/min";

    /// <summary>The physical path to the radio, named the way the config names it.</summary>
    private static string TransportWord(PortConfig? config)
    {
        if (config is null) return "not configured";

        string type = config.Type.ToUpperInvariant();

        if (type == "SOUNDCARD") return "Dire Wolf on KISS TCP";
        if (type == "AXUDP") return $"AXUDP to {Peer(config)}";
        if (type == "AXIP") return $"AXIP to {Peer(config)}";
        if (type == "TELNET") return $"telnet to {Peer(config)}";

        if (config.ComPort.Length > 0)
        {
            return config.BaudRate is > 0
                ? $"KISS serial {config.ComPort} at {config.BaudRate}"
                : $"KISS serial {config.ComPort}";
        }

        if (config.TcpPort is > 0)
        {
            string host = config.IpAddr.Length > 0 ? config.IpAddr : "127.0.0.1";
            return $"KISS TCP to {host}:{config.TcpPort}";
        }

        if (config.UdpPort is > 0) return $"UDP on port {config.UdpPort}";

        return "no link named in the config";
    }

    private static string Peer(PortConfig config)
    {
        string host = config.IpAddr.Length > 0 ? config.IpAddr : "127.0.0.1";
        return config.TcpPort is > 0 ? $"{host}:{config.TcpPort}"
            : config.UdpPort is > 0 ? $"{host}:{config.UdpPort}"
            : host;
    }

    private static string AudioWord(PortConfig? config)
    {
        if (config is null) return "not known";

        if (!config.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase)) return "not used";

        return config.AudioDevice.Length > 0
            ? config.AudioDevice
            : "Dire Wolf default device";
    }

    private static string PttWord(PortConfig? config)
    {
        if (config is null) return "not known";

        string method = config.PttMethod.Trim().ToUpperInvariant();

        if (method.Length == 0 || method == "NONE") return "not set, so the modem decides";

        return method switch
        {
            "CM108" => "CM108 on the soundcard",
            "GPIO" => $"GPIO pin {config.PttGpioPin}",
            "RTS" => config.PttPort.Length > 0 ? $"RTS on {config.PttPort}" : "RTS",
            "DTR" => config.PttPort.Length > 0 ? $"DTR on {config.PttPort}" : "DTR",
            _ => method,
        };
    }

    /// <summary>
    /// The newest error from the log that names this port.
    /// <para>
    /// Matched on "port N" or on the port's own name, which is how the node's own
    /// messages refer to a port. A match is better than none: a port that keeps
    /// failing usually says why at least once.
    /// </para>
    /// </summary>
    private static string LastErrorFor(
        PortStatus status, PortConfig? config, IEnumerable<RuntimeEvent> events)
    {
        string byNumber = $"port {status.PortNum}";
        string id = config?.Id ?? "";

        DateTimeOffset? newest = null;
        string message = "";

        foreach (var entry in events)
        {
            if (entry.Severity != DiagnosticSeverity.Error) continue;

            bool namesPort =
                entry.Message.Contains(byNumber, StringComparison.OrdinalIgnoreCase)
                || (id.Length >= 2 && entry.Message.Contains(id, StringComparison.OrdinalIgnoreCase));

            if (!namesPort) continue;

            if (newest is null || entry.At > newest)
            {
                newest = entry.At;
                message = entry.Message;
            }
        }

        return newest is null ? "none" : $"{newest.Value.LocalDateTime:HH:mm:ss} {message}";
    }
}
