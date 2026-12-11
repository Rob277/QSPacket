using QSPacket.Core.Config;

namespace QSPacket.Core.Node;

/// <summary>
/// One link in a port's chain: what it is, its state, any detail, and the short
/// thing to check when this link is the one that failed.
/// </summary>
public sealed record PortFaultLink(
    string Name, string State, string Detail, string Hint = "")
{
    public bool HasFailed => State == PortFaultChain.Failed;
}

/// <summary>
/// The chain a port's traffic follows, from the program to the radio or the
/// peer, and the link that failed.
/// <para>
/// A new sysop reading "cannot open COM3" cannot tell whether the fault is in
/// the node, the modem program, or the cable. The chain answers that with words
/// and in one line, and only names a failed link when the open attempt recorded
/// which one it was: a link nothing tried yet reads "not checked", never
/// "failed".
/// </para>
/// </summary>
public sealed record PortFaultChain(IReadOnlyList<PortFaultLink> Links)
{
    public const string Up = "up";
    public const string Down = "down";
    public const string Failed = "failed";
    public const string NotChecked = "not checked";

    /// <summary>What to check on the cable, the modem program or the peer.</summary>
    public const string CheckCable = "Check that the cable is seated and the TNC is switched on.";

    public const string CheckDireWolf =
        "Start Dire Wolf beside QSPacket or on PATH, then check the audio device name.";

    public const string CheckAudio = "Check the audio device name on the port, then start Dire Wolf.";

    public const string CheckModem = "Start the modem program and check its port number.";

    public const string CheckPeer = "Check the peer address and that the other end is up.";

    public const string CheckListener = "Check the node's own listener and its port number.";

    public const string CheckLoopback = "Stop and start the port.";

    /// <summary>The first link that failed, or null when none did.</summary>
    public PortFaultLink? FailedLink => Links.FirstOrDefault(link => link.HasFailed);

    /// <summary>
    /// What to check first, in one short line, for the failed link. Empty when
    /// no link failed: a link nothing tried gets no advice.
    /// </summary>
    public string FailedAdvice => FailedLink?.Hint ?? "";

    /// <summary>True when the open attempt named the link it failed on.</summary>
    public bool HasFailedLink => FailedLink is not null;

    /// <summary>The whole chain in one line: "Node up · Port 2 down · …".</summary>
    public string LinkLine => string.Join(" · ", Links.Select(link => $"{link.Name} {link.State}"));

    /// <summary>
    /// Builds the chain from the port's state and its config. The stage is the
    /// one the open attempt recorded, so a down port with no stage shows "not
    /// checked" for the links after the port rather than inventing a fault.
    /// </summary>
    /// <param name="direWolfPath">
    /// The global DIREWOLFPATH, for the advice on a soundcard port. Optional:
    /// a caller that does not know it gets the default sentence.
    /// </param>
    public static PortFaultChain Build(
        PortStatus status, PortConfig? config, string? direWolfPath = null)
    {
        ArgumentNullException.ThrowIfNull(status);

        var links = new List<PortFaultLink>
        {
            // The program is running: the chain is only read in a running window.
            new("Node", Up, ""),

            new(StatusName(status),
                status.IsActive ? Up : Down,
                status.IsActive ? "" : Reason(status)),
        };

        if (config is null)
        {
            links.Add(new PortFaultLink("Link", "not known", "the config has no port here"));
            return new PortFaultChain(links);
        }

        links.Add(Transport(status, config, direWolfPath));

        if (DeviceName(config) is { } device) links.Add(Device(status, config, device));

        return new PortFaultChain(links);
    }

    private static string StatusName(PortStatus status) =>
        status.Id.Trim().Length > 0 ? $"Port {status.Id.Trim()}" : $"Port {status.PortNum}";

    private static string Reason(PortStatus status) =>
        string.IsNullOrWhiteSpace(status.StatusMessage) ? "no reason given" : status.StatusMessage;

    /// <summary>The link to the program or the peer the config names.</summary>
    private static PortFaultLink Transport(
        PortStatus status, PortConfig config, string? direWolfPath)
    {
        string type = config.Type.ToUpperInvariant();
        string host = config.IpAddr.Trim().Length > 0 ? config.IpAddr.Trim() : "127.0.0.1";

        (string name, string detail, string hint) = type switch
        {
            "SOUNDCARD" => ("Dire Wolf", "started by QSPacket on a KISS TCP port", DireWolfHint(direWolfPath)),
            "VARA" => ($"{VaraName(config)} at {host}:{config.TcpPort ?? 0}", "the modem program holds the radio", CheckModem),
            "AXUDP" or "AXIP" => ($"Peer at {host}:{config.UdpPort ?? config.TcpPort ?? 0}", "an AX.25-over-IP link", CheckPeer),
            "TELNET" => ($"Telnet listener on {host}:{config.TcpPort ?? 0}", "the node's own listener", CheckListener),
            "INTERNAL" => ("Loopback", "the node's own internal link", CheckLoopback),
            _ when config.TcpPort is > 0 => ($"Modem at {host}:{config.TcpPort}", "KISS over TCP", CheckModem),
            _ when config.ComPort.Trim().Length > 0 =>
                ("Serial link", $"KISS to the TNC at {config.BaudRate ?? 0} baud", CheckCable),
            _ => ("Link", "no link named in the config", ""),
        };

        return new PortFaultLink(name, State(status, PortFailureStage.Transport), detail, hint);
    }

    /// <summary>The COM port or the soundcard, when this kind of link has one.</summary>
    private static PortFaultLink Device(PortStatus status, PortConfig config, string name)
    {
        bool soundcard = config.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase);

        return new PortFaultLink(
            name,
            State(status, PortFailureStage.Device),
            soundcard ? "the audio device Dire Wolf opens" : "the serial port the TNC is on",
            soundcard ? CheckAudio : CheckCable);
    }

    private static string? DeviceName(PortConfig config)
    {
        if (config.ComPort.Trim().Length > 0) return config.ComPort.Trim();

        if (!config.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase)) return null;

        return config.AudioDevice.Trim().Length > 0 ? config.AudioDevice.Trim() : "Default audio device";
    }

    private static string State(PortStatus status, PortFailureStage stage) =>
        status.IsActive ? Up
        : status.FailedStage == stage ? Failed
        : NotChecked;

    private static string VaraName(PortConfig config) =>
        config.VaraProgram.Trim().Length > 0 ? config.VaraProgram.Trim() : "VARA modem";

    /// <summary>
    /// What to check for Dire Wolf, naming the place the node looks. A sysop
    /// with no Dire Wolf cannot guess which program or which folder the node
    /// means, and a bare name is found beside the program or on PATH.
    /// </summary>
    private static string DireWolfHint(string? direWolfPath)
    {
        string path = (direWolfPath ?? "").Trim();

        return path.Length == 0 || path.Equals("direwolf", StringComparison.OrdinalIgnoreCase)
            ? CheckDireWolf
            : $"Start Dire Wolf at {path}, then check the audio device name.";
    }
}
