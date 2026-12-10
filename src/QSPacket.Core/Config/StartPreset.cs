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
            Name = "VHF set: two Dire Wolf ports",
            Summary = "Two 1200 baud VHF ports on Dire Wolf: AX.25 with FX.25, and IL2P. " +
                      "Both sit at +1700 Hz on 14.1023 MHz USB. Dire Wolf is started for each port.",
            Ports = [VhfPort(1, fx25: true), VhfPort(2, fx25: false)],
        },

        new StartPreset
        {
            Name = "HF set: packet, Mercury and Data2G",
            Summary = "Four HF channels: 300 baud packet with AX.25 and FX.25 at +1000 Hz, " +
                      "300 baud IL2P at +2000 Hz, then Mercury and Data2G at +1500 Hz on " +
                      "14.1023 MHz USB. The two modem programs must be running and set to " +
                      "their own audio and PTT.",
            Ports =
            [
                HfPacketPort(3, fx25: true),
                HfPacketPort(4, fx25: false),
                VaraPort(5, "Mercury", "MERCURY", 8300, 8301, "ACTIVE"),
                VaraPort(6, "Data2G", "DATA2G", 8310, 8311, "STANDBY"),
            ],
        },

        new StartPreset
        {
            Name = "Both sets: VHF and HF",
            Summary = "All six channels: two VHF at +1700 Hz, two HF packet at +1000 and " +
                      "+2000 Hz, and Mercury and Data2G at +1500 Hz on 14.1023 MHz USB.",
            Ports =
            [
                VhfPort(1, fx25: true),
                VhfPort(2, fx25: false),
                HfPacketPort(3, fx25: true),
                HfPacketPort(4, fx25: false),
                VaraPort(5, "Mercury", "MERCURY", 8300, 8301, "ACTIVE"),
                VaraPort(6, "Data2G", "DATA2G", 8310, 8311, "STANDBY"),
            ],
        },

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

        // A set that names distinct port numbers keeps them, so the six-channel
        // layout is the same whether the VHF, the HF or both sets are applied.
        // Anything else is renumbered from 1, which is what a single-port
        // preset needs.
        var numbers = Ports.Select(port => port.PortNum).ToList();
        bool keepNumbers = numbers.Count > 0 && numbers.All(n => n > 0) &&
                           numbers.Distinct().Count() == numbers.Count;

        int number = 1;
        foreach (var port in Ports)
        {
            // A fresh copy each time: two nodes in one process must not share a
            // port object, and editing one must not edit the other.
            target.Ports.Add(Copy(port, keepNumbers ? port.PortNum : number++));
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
    /// Adds this preset's ports and applications to <paramref name="target"/>.
    /// The ports and applications already there stay, and the new ones take the
    /// next free numbers, so an add cannot renumber a port the sysop has just
    /// been talking to.
    /// </summary>
    public void Add(QspacketConfig target)
    {
        int portNumber = target.Ports.Count == 0 ? 1 : target.Ports.Max(port => port.PortNum) + 1;

        foreach (var port in Ports)
            target.Ports.Add(Copy(port, portNumber++));

        int applNum = target.Applications.Count == 0
            ? 1
            : target.Applications.Max(application => application.ApplNum) + 1;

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

    /// <summary>
    /// A VHF soundcard port on Dire Wolf. Port 1 carries FX.25, which plain
    /// AX.25 stations still read; port 2 carries IL2P instead, which only IL2P
    /// stations read. Each port needs its own KISS TCP port or the second Dire
    /// Wolf cannot start.
    /// </summary>
    private static PortConfig VhfPort(int number, bool fx25) => new()
    {
        PortNum = number,
        Id = fx25 ? $"VHF 1200 AX/FX.25 +1700" : $"VHF 1200 IL2P +1700",
        Type = "SOUNDCARD",
        Protocol = "KISS",
        TcpPort = 8000 + number,
        AudioDevice = "0.0.0.0",
        ModemSpeed = 1200,
        Fx25Tx = fx25 ? 1 : 0,
        Il2pTx = fx25 ? 0 : 1,
        Quality = 200,
        TxDelay = 300,
        SlotTime = 100,
        Persist = 63,
        Band = PortBand.VhfUhf,
    };

    /// <summary>
    /// A 300 baud HF packet port on Dire Wolf. The offset is in the name only:
    /// the radio's dial frequency and audio centre are the operator's setting.
    /// </summary>
    private static PortConfig HfPacketPort(int number, bool fx25) => new()
    {
        PortNum = number,
        Id = fx25 ? "HF 300 AX/FX.25 +1000" : "HF 300 IL2P +2000",
        Type = "SOUNDCARD",
        Protocol = "KISS",
        TcpPort = 8000 + number,
        AudioDevice = "0.0.0.0",
        ModemSpeed = 300,
        Fx25Tx = fx25 ? 1 : 0,
        Il2pTx = fx25 ? 0 : 1,
        Quality = 200,
        TxDelay = 300,
        SlotTime = 100,
        Persist = 63,
        Band = PortBand.Hf,
    };

    /// <summary>
    /// A point-to-point HF channel on Mercury or Data2G. The modem owns the
    /// radio, so the port carries no audio device and no PTT setting; it only
    /// names where the modem listens.
    /// </summary>
    private static PortConfig VaraPort(
        int number, string id, string program, int controlPort, int dataPort, string role) => new()
    {
        PortNum = number,
        Id = $"{id} HF +1500",
        Type = "VARA",
        IpAddr = "127.0.0.1",
        TcpPort = controlPort,
        VaraProgram = program,
        VaraDataPort = dataPort,
        VaraRole = role,
        Quality = 200,
        Band = PortBand.Hf,
    };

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
