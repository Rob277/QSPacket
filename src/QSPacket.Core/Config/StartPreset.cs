namespace QSPacket.Core.Config;

/// <summary>
/// A starting point for a new node: a small set of ports and applications that
/// makes a node that answers, in place of an empty file.
/// <para>
/// A preset sets ports, applications and the switches those need, and nothing
/// else. The callsign, the locator, the sysop password and the option to reach
/// the internet stay the sysop's decisions: a preset that invented an identity
/// would put a node on the air under a call nobody chose.
/// </para>
/// <para>
/// Application callsigns are the node's own call with a suffix, which is the
/// BPQ convention: the BBS is NODECALL-1, chat is -4, the RMS gateway is -10.
/// When the node has no callsign yet the applications are made with an empty
/// call, and the caller is expected to ask for a callsign first.
/// </para>
/// </summary>
public sealed class StartPreset
{
    /// <summary>What the sysop sees in the list.</summary>
    public required string Name { get; init; }

    /// <summary>One sentence on what this makes, and what it does not.</summary>
    public required string Summary { get; init; }

    /// <summary>The ports the preset creates, renumbered from 1.</summary>
    public required IReadOnlyList<PortConfig> Ports { get; init; }

    /// <summary>Applications, as an alias and the SSID it answers on.</summary>
    public IReadOnlyList<(string Alias, int Ssid)> Applications { get; init; } = [];

    /// <summary>
    /// The switches the preset turns on, such as the Winlink gateway or the
    /// telnet console. A preset never turns another bridge on.
    /// </summary>
    public Action<QspacketConfig>? Tune { get; init; }

    /// <summary>True when this preset cannot be applied until a callsign is set.</summary>
    public bool NeedsCallsign => Applications.Count > 0;

    /// <summary>Every preset, in the order a new sysop should read them.</summary>
    public static IReadOnlyList<StartPreset> All { get; } =
    [
        new StartPreset
        {
            Name = "Single VHF port and a BBS",
            Summary = "One 1200 baud VHF port on a KISS TNC reached over TCP, and a BBS on your call with -1.",
            Ports = [VhfPort()],
            Applications = [("BBS", 1)],
        },

        new StartPreset
        {
            Name = "Single VHF port, BBS and chat",
            Summary = "The same port, with the chat room on your call with -4 beside the BBS.",
            Ports = [VhfPort()],
            Applications = [("BBS", 1), ("CHAT", 4)],
        },

        new StartPreset
        {
            Name = "Packet Winlink RMS on one port",
            Summary = "One VHF port, the RMS gateway on your call with -10, and the local telnet port 8774 for Pat and Winlink Express.",
            Ports = [VhfPort()],
            Applications = [("RMS", 10)],
            Tune = config =>
            {
                config.WinlinkRmsEnabled = true;
                config.RmsTelnetPort = 8774;
                config.RmsTelnetBind = "127.0.0.1";
                // The CMS exchange stays off: it is the one thing here that
                // reaches the internet, and that is the sysop's choice.
                config.CmsPollMinutes = 0;
            },
        },

        new StartPreset
        {
            Name = "Telnet console, no radio",
            Summary = "No ports at all: the node prompt on 127.0.0.1:2323, to look round the commands before any radio is attached.",
            Ports = [],
            Tune = config =>
            {
                config.TelnetEnabled = true;
                config.TelnetPort = 2323;
                config.TelnetBind = "127.0.0.1";
            },
        },
    ];

    /// <summary>
    /// Puts this preset into <paramref name="target"/>. The ports and the
    /// applications are replaced, because a preset describes the whole starting
    /// point; everything else in the file is left as it is.
    /// </summary>
    public void Apply(QspacketConfig target)
    {
        target.Ports.Clear();

        int number = 1;
        foreach (var port in Ports)
        {
            // A fresh copy each time: two nodes in one process must not share a
            // port object, and editing one must not edit the other.
            target.Ports.Add(Copy(port, number++));
        }

        target.Applications.Clear();

        int applNum = 1;
        foreach (var (alias, ssid) in Applications)
        {
            target.Applications.Add(new ApplicationConfig
            {
                ApplNum = applNum++,
                Alias = alias,
                Callsign = WithSsid(target.NodeCall, ssid),
            });
        }

        Tune?.Invoke(target);
    }

    /// <summary>
    /// The node's call with the given SSID, or an empty string when the node has
    /// no call yet. An existing suffix on the node call is replaced, not stacked.
    /// </summary>
    public static string WithSsid(string nodeCall, int ssid)
    {
        string call = nodeCall.Trim().ToUpperInvariant();
        if (call.Length == 0) return "";

        int dash = call.IndexOf('-');
        if (dash >= 0) call = call[..dash];

        return ssid == 0 ? call : $"{call}-{ssid}";
    }

    private static PortConfig VhfPort() => new()
    {
        PortNum = 1,
        Id = "VHF",
        // BPQ and QSPacket both spell a KISS TNC reached over TCP as an ASYNC
        // port with an address and a port number. 8001 is Dire Wolf's default.
        Type = "ASYNC",
        Protocol = "KISS",
        IpAddr = "127.0.0.1",
        TcpPort = 8001,
        BaudRate = 1200,
        Quality = 200,
        TxDelay = 300,
        SlotTime = 100,
        Persist = 63,
        Band = PortBand.VhfUhf,
    };

    private static PortConfig Copy(PortConfig port, int number) => new()
    {
        PortNum = number,
        Id = port.Id.Length > 0 ? port.Id : $"Port {number}",
        Type = port.Type,
        Protocol = port.Protocol,
        ComPort = port.ComPort,
        IpAddr = port.IpAddr,
        TcpPort = port.TcpPort,
        UdpPort = port.UdpPort,
        BaudRate = port.BaudRate,
        Quality = port.Quality,
        MaxFrame = port.MaxFrame,
        TxDelay = port.TxDelay,
        SlotTime = port.SlotTime,
        Persist = port.Persist,
        TxTail = port.TxTail,
        FullDuplex = port.FullDuplex,
        Band = port.Band,
        AllowRestrictedClasses = port.AllowRestrictedClasses,
        AudioDevice = port.AudioDevice,
        ModemSpeed = port.ModemSpeed,
        Fx25Tx = port.Fx25Tx,
        Il2pTx = port.Il2pTx,
        VaraProgram = port.VaraProgram,
        VaraDataPort = port.VaraDataPort,
        VaraRole = port.VaraRole,
        PttMethod = port.PttMethod,
        PttGpioPin = port.PttGpioPin,
        PttPort = port.PttPort,
    };
}
