namespace QSPacket.Core.Config;

/// <summary>
/// Severity of a config diagnostic. QSPacket surfaces real problems rather than
/// swallowing them, so nothing here is silently discarded.
/// </summary>
public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error,
}

/// <summary>
/// A single config diagnostic: a parser warning, an unmapped directive, or a
/// validation failure. Always carries the source line number when known, so the
/// UI can point the sysop at the exact line.
/// </summary>
public sealed record ConfigDiagnostic(
    DiagnosticSeverity Severity,
    string Message,
    int LineNumber = 0,
    string? RawText = null)
{
    public override string ToString() =>
        LineNumber > 0 ? $"line {LineNumber}: {Message}" : Message;
}

/// <summary>
/// A raw line preserved verbatim from the source file.
/// <para>
/// This is what makes saving safe. A sysop's <c>qspacket.cfg</c> may contain
/// BPQ directives QSPacket does not model, comments explaining why a port is
/// configured the way it is, and deliberate blank-line grouping. If we
/// re-serialised only the fields we understand, opening and saving a config
/// would silently delete all of that. Instead we keep every unrecognised line
/// and write it back in place.
/// </para>
/// </summary>
public sealed class RawLine
{
    public required string Text { get; init; }
    public required int LineNumber { get; init; }

    /// <summary>True for blank lines and comment-only lines.</summary>
    public bool IsCommentOrBlank { get; init; }

    /// <summary>
    /// The directive name, when this line is a KEY=VALUE or bare directive.
    /// Used to match preserved lines against modelled settings.
    /// </summary>
    public string? Directive { get; init; }

    public override string ToString() => Text;
}

/// <summary>
/// A port definition. Ports carry the RF-facing settings: what the hardware is,
/// how it is framed, and what band it operates on.
/// </summary>
public sealed class PortConfig
{
    /// <summary>1-based port number, as used by node commands (`P`, `ATTACH`).</summary>
    public int PortNum { get; set; }

    /// <summary>Human-readable port name shown in PORTS and the UI.</summary>
    public string Id { get; set; } = "";

    /// <summary>Hardware/link type: ASYNC, KISS, AXIP, AXUDP, INTERNAL, TELNET.</summary>
    public string Type { get; set; } = "ASYNC";

    /// <summary>Layer-2 protocol on this port: KISS, AX25, IL2P.</summary>
    public string Protocol { get; set; } = "KISS";

    public string ComPort { get; set; } = "";
    public string IpAddr { get; set; } = "";
    public int? TcpPort { get; set; }
    public int? UdpPort { get; set; }

    /// <summary>Serial line speed. BPQ spells this SPEED; QSPacket accepts both.</summary>
    public int? BaudRate { get; set; }

    /// <summary>NET/ROM path quality, 0-255.</summary>
    public int? Quality { get; set; }
    public int? MaxFrame { get; set; }
    public int? TxDelay { get; set; }
    public int? SlotTime { get; set; }
    public int? Persist { get; set; }
    public int? TxTail { get; set; }

    /// <summary>Half/full duplex. BPQ spells this FULLDUP.</summary>
    public bool? FullDuplex { get; set; }

    /// <summary>
    /// Radio band this port operates on. Drives the HF access policy: HF ports
    /// require a General-class or higher licence unless the sysop overrides it
    /// per port.
    /// </summary>
    public PortBand Band { get; set; } = PortBand.Unknown;

    /// <summary>
    /// When true, this port is exempt from the HF licence-class restriction.
    /// Intended for 10 m, where a Technician may operate FM above 28.5 MHz and
    /// CW/data in the 28.0-28.5 MHz segment. The sysop asserts this per port
    /// because only they know the actual frequency and mode.
    /// </summary>
    public bool AllowRestrictedClasses { get; set; }

    /// <summary>
    /// Soundcard audio device identifier for Dire Wolf (e.g. "0.0.0.0" for
    /// the default input + output, or a specific device name).
    /// </summary>
    public string AudioDevice { get; set; } = "";

    /// <summary>
    /// Dire Wolf modem: 1200 (AFSK, VHF/UHF), 9600 (FSK/G3RUH) or 300 (HF
    /// packet). 300 is the weak-signal packet modem: narrow shift, long bit
    /// recovery, which is what an HF link can carry at poor signal-to-noise.
    /// </summary>
    public int ModemSpeed { get; set; } = 1200;

    /// <summary>
    /// FX.25 transmission on a soundcard port: 0 is off, 1 lets Dire Wolf pick
    /// the parity count from the frame size, and 16, 32 or 64 set it explicitly.
    /// <para>
    /// This is Dire Wolf's FX.25, not ours: QSPacket still has no FX.25 framing
    /// of its own, so the setting only applies to TYPE=SOUNDCARD ports, which
    /// QSPacket runs through Dire Wolf. Reception of FX.25 is automatic there.
    /// </para>
    /// </summary>
    public int Fx25Tx { get; set; }

    /// <summary>
    /// IL2P (Improved Layer 2 Protocol) transmission on a soundcard port:
    /// 0 is off, 1 is Dire Wolf's recommended FEC, 2 is the weaker legacy FEC.
    /// <para>
    /// IL2P exists for weak signals: it adds Reed-Solomon FEC with less overhead
    /// than FX.25. It is <em>not</em> compatible with plain AX.25, so a station
    /// that does not speak IL2P hears nothing from a port that transmits it.
    /// Like <see cref="Fx25Tx"/> this is Dire Wolf's implementation and applies
    /// only to TYPE=SOUNDCARD ports. Reception is automatic there.
    /// </para>
    /// </summary>
    public int Il2pTx { get; set; }

    /// <summary>
    /// Which VARA-compatible HF modem a <c>TYPE=VARA</c> port runs: MERCURY,
    /// DATA2G, or empty for a port whose modem is not one of those. The modem
    /// itself is a separate program; this names it so the editor and the
    /// status lines say which one a channel belongs to.
    /// </summary>
    public string VaraProgram { get; set; } = "";

    /// <summary>
    /// The VARA modem's data socket, one above the control socket in
    /// <see cref="TcpPort"/>. Mercury uses 8300 and 8301; Data2G defaults to
    /// 8310 and 8311 on a station that runs both.
    /// </summary>
    public int? VaraDataPort { get; set; }

    /// <summary>
    /// ACTIVE or STANDBY. Only one VARA channel may be ACTIVE: that is the
    /// modem preferred for outbound calls and forwarding, while the other keeps
    /// listening. Both still accept an inbound station.
    /// </summary>
    public string VaraRole { get; set; } = "STANDBY";

    /// <summary>PTT method for Dire Wolf: empty/"none", "CM108", "GPIO", "RTS", "DTR".</summary>
    public string PttMethod { get; set; } = "";

    /// <summary>GPIO pin number when PTT method is GPIO.</summary>
    public int PttGpioPin { get; set; }

    /// <summary>Serial port device for RTS/DTR PTT.</summary>
    public string PttPort { get; set; } = "";

    /// <summary>
    /// Explicit per-port callsign allow list. When non-empty, only these
    /// callsigns may connect to this port, regardless of licence class.
    /// </summary>
    public List<string> AllowCallsigns { get; set; } = [];

    /// <summary>
    /// Explicit per-port callsign deny list. Takes precedence over the allow
    /// list and over licence-class checks.
    /// </summary>
    public List<string> DenyCallsigns { get; set; } = [];

    // --------------------------------------------------------------- beacons

    /// <summary>
    /// Whether this port transmits a periodic beacon. Off by default: a node
    /// stays silent on the air until its operator enables it.
    /// </summary>
    public bool BeaconEnabled { get; set; }

    /// <summary>
    /// Text transmitted in the beacon. Empty means no beacon even when enabled.
    /// </summary>
    public string BeaconText { get; set; } = "";

    /// <summary>
    /// Minutes between beacons on this port. Zero disables the beacon.
    /// </summary>
    public int BeaconIntervalMinutes { get; set; }

    /// <summary>
    /// Ports sharing a radio (one transmitter) must not key up together.
    /// Ports with the same non-empty group are treated as sharing one radio;
    /// their beacon timers are staggered so they never transmit at the same
    /// moment. An empty group means this port has its own radio.
    /// </summary>
    public string BeaconRadioGroup { get; set; } = "";

    /// <summary>
    /// Directives inside this PORT block that QSPacket does not model, kept in
    /// source order so they survive a save.
    /// </summary>
    public List<RawLine> PreservedLines { get; set; } = [];

    public List<ConfigDiagnostic> Diagnostics { get; set; } = [];

    public override string ToString() => $"Port {PortNum} ({Id})";
}

/// <summary>
/// A configured BBS forwarding neighbour.
/// </summary>
public sealed class ForwardPeerConfig
{
    /// <summary>The peer's BBS callsign.</summary>
    public string Callsign { get; set; } = "";

    /// <summary>When true, personal mail destined for this peer is forwarded.</summary>
    public bool ForwardPersonalMail { get; set; }

    /// <summary>Override the port to use; 0 means auto-select.</summary>
    public int PortNum { get; set; }

    /// <summary>
    /// This peer's own interval in minutes; 0 means follow FORWARDINTERVAL.
    /// <para>
    /// A peer that answers once a night is not served by a node-wide fifteen
    /// minute cycle, and a busy neighbour is not served by an hourly one.
    /// </para>
    /// </summary>
    public int ForwardIntervalMinutes { get; set; }

    /// <summary>First hour a try is allowed, 0..23. Equal to the end hour means any hour.</summary>
    public int WindowStartHour { get; set; }

    /// <summary>Hour a try stops being allowed, 0..23. Lower than the start wraps past midnight.</summary>
    public int WindowEndHour { get; set; }

    /// <summary>Tries before the peer is held with a reason; 0 means the default.</summary>
    public int RetryLimit { get; set; }

    /// <summary>The policy this peer uses, with the node-wide interval as the fallback.</summary>
    public Bbs.ForwardPolicy Policy(int nodeIntervalMinutes) => new(
        ForwardIntervalMinutes > 0 ? ForwardIntervalMinutes : nodeIntervalMinutes,
        WindowStartHour,
        WindowEndHour,
        RetryLimit > 0 ? RetryLimit : Bbs.ForwardPolicies.DefaultRetryLimit);

    public override string ToString() => $"FORWARD {Callsign}" + (ForwardPersonalMail ? " (personal)" : " (bulletins only)");
}

/// <summary>One bulletin area's own expiry number, in days.</summary>
public sealed class AreaExpiryConfig
{
    public string Area { get; set; } = "";

    public int Days { get; set; }

    public override string ToString() => $"AREAEXPIRY {Area} {Days}";
}

/// <summary>Radio band classification for access policy.</summary>
public enum PortBand
{
    /// <summary>Not stated. Treated as HF for safety, so access is restricted.</summary>
    Unknown = 0,

    /// <summary>160 m, 80 m, 60 m, 40 m, 30 m, 20 m, 17 m, 15 m, 12 m, 10 m.</summary>
    Hf,

    /// <summary>6 m and up.</summary>
    VhfUhf,

    /// <summary>No RF at all: INTERNAL, TELNET, loopback. Never licence-gated.</summary>
    NonRadio,
}

/// <summary>
/// An application attached to the node, in BPQ's
/// <c>APPLICATION n,CMD,New Command,Call,Alias,Quality</c> form or in
/// QSPacket's shorter <c>APPLICATION n,CALL,ALIAS</c> form.
/// <para>
/// A real <c>bpq32.cfg</c> uses the long form: the second field is the word a
/// station types (BBS), the fourth is the callsign it answers on, and the fifth
/// is the alias advertised in the NODES list. Rewriting such a line in the short
/// form would move the command into the callsign field and lose the address, so
/// the form is remembered and written back as it was read.
/// </para>
/// </summary>
public sealed class ApplicationConfig
{
    public int ApplNum { get; set; }

    /// <summary>
    /// The service name, and the word a station types at the node prompt. In
    /// BPQ's long form this is the CMD field; in the short form it is the alias.
    /// </summary>
    public string Callsign { get; set; } = "";

    /// <summary>
    /// True when the line uses BPQ's long form, so it is written back that way.
    /// False for QSPacket's own <c>n,CALL,ALIAS</c> form.
    /// </summary>
    public bool UsesBpqForm { get; set; }

    /// <summary>
    /// BPQ's "New Command" field: the node command the CMD expands to, such as
    /// <c>C 2 CMS</c>. Empty for an application that is reached on its callsign.
    /// Kept because it may contain spaces and is not ours to rewrite.
    /// </summary>
    public string Expansion { get; set; } = "";

    /// <summary>
    /// The alias BPQ advertises in the NODES list for this application, when
    /// the line carries one. Separate from <see cref="Alias"/>, which is the
    /// service name a station types.
    /// </summary>
    public string AdvertisedAlias { get; set; } = "";

    /// <summary>
    /// A note the sysop put after a semicolon on the same line, with its
    /// semicolon. Kept so a save does not delete the sysop's own words.
    /// </summary>
    public string Comment { get; set; } = "";

    /// <summary>
    /// Any field after the ones above, written back unchanged. BPQ's own manual
    /// names an L2 alias here; older and newer files may hold something else.
    /// </summary>
    public string Extra { get; set; } = "";
    public string Alias { get; set; } = "";

    /// <summary>Optional quality override, BPQ's QUALITY on an APPLICATION line.</summary>
    public int? Quality { get; set; }

    /// <summary>
    /// True when a station may reach the application by connecting to
    /// <see cref="Callsign"/> itself, which is what BPQ does and what a station
    /// dialling GB7TST-1 for the BBS expects. False keeps the application off
    /// the air: it is reached only by typing its alias at the node prompt.
    /// </summary>
    public bool AnswersOnSsid { get; set; } = true;

    /// <summary>
    /// True when this application gets a button on the main screen's app bar.
    /// False keeps it out of the way of a sysop who offers it on the air but does
    /// not want it in their own shortcut row.
    /// </summary>
    public bool ShowsOnMainScreen { get; set; } = true;

    public List<RawLine> PreservedLines { get; set; } = [];
    public List<ConfigDiagnostic> Diagnostics { get; set; } = [];

    public override string ToString() =>
        UsesBpqForm
            ? $"APPLICATION {ApplNum},{Alias},{Expansion},{Callsign},{AdvertisedAlias}" +
              (Quality is { } q ? $",{q}" : "") +
              (Extra.Length > 0 ? $",{Extra}" : "")
            : $"APPLICATION {ApplNum},{Callsign},{Alias}" +
              (Quality is { } quality ? $",{quality}" : "") +
              (AnswersOnSsid ? "" : ",NODEONLY") +
              (ShowsOnMainScreen ? "" : ",NOBUTTON");
}

/// <summary>
/// The complete QSPacket node configuration, as read from <c>qspacket.cfg</c>.
/// </summary>
public sealed class QspacketConfig
{
    // ---------------------------------------------------------------- identity

    public string NodeCall { get; set; } = "";
    public string NodeAlias { get; set; } = "";
    public string Locator { get; set; } = "";
    public string MapComment { get; set; } = "";

    // ------------------------------------------------- Pure RF: off by default
    //
    // Every one of these bridges the node to the internet or to a non-RF
    // network. All default to false and stay false unless the sysop explicitly
    // turns them on. This is the "pure RF by default" rule: a freshly installed
    // node is silent on the network until its operator decides otherwise.

    /// <summary>
    /// APRS-IS gateway: gates APRS traffic between <see cref="AprsRfPort"/> and
    /// the APRS-IS server. Off by default like every other bridge.
    /// </summary>
    public bool AprsIsGateEnabled { get; set; }

    /// <summary>Winlink RMS gateway. Requires Winlink registration.</summary>
    public bool WinlinkRmsEnabled { get; set; }

    /// <summary>DX cluster connection.</summary>
    public bool DxClusterEnabled { get; set; }

    /// <summary>
    /// Winlink API access key, kept for compatibility with configurations that
    /// already carry one. Nothing reads it: signing in to the CMS uses the
    /// gateway account's password (<see cref="CmsPassword"/>), not an API key.
    /// </summary>
    public string RmsAccessKey { get; set; } = "";

    /// <summary>
    /// The gateway account's Winlink password, used for the CMS secure login.
    /// This is the account password, not the API access key: the CMS computes
    /// the challenge response from the password on the account.
    /// </summary>
    public string CmsPassword { get; set; } = "";

    /// <summary>CMS host for the gateway's own mail exchange.</summary>
    public string CmsHost { get; set; } = "cms.winlink.org";

    /// <summary>The CMS B2F port. 8772 is the documented one.</summary>
    public int CmsPort { get; set; } = 8772;

    /// <summary>
    /// How often to exchange mail with the CMS, in minutes. Zero leaves the
    /// relay off: a node does not make internet connections until its sysop
    /// asks for them.
    /// </summary>
    public int CmsPollMinutes { get; set; }

    /// <summary>
    /// TCP port for Winlink peer-to-peer sessions (Pat and Winlink Express use
    /// this to reach a station without a radio). Zero keeps the listener off.
    /// </summary>
    public int RmsTelnetPort { get; set; }

    /// <summary>
    /// Address the telnet listener binds to. Loopback by default: an open port
    /// serving other people's mail is a decision, not a default.
    /// </summary>
    public string RmsTelnetBind { get; set; } = "127.0.0.1";

    /// <summary>
    /// Password for Pat's telnet handshake. Empty accepts any caller, which is
    /// only sensible while the listener is bound to loopback.
    /// </summary>
    public string RmsTelnetPassword { get; set; } = "";

    /// <summary>
    /// ARDOP HF gateway. Off by default: it needs an external modem and a radio.
    /// <para>
    /// ARDOP carries the HF side of Winlink; AX.25 and FX.25 remain the VHF/UHF
    /// path. The modem (ardopcf and its soundcard) is a separate program; this
    /// node is its host, over the modem's TCP command and data sockets.
    /// </para>
    /// </summary>
    public bool ArdopEnabled { get; set; }

    /// <summary>
    /// The callsign the HF gateway answers on, usually the RMS application's
    /// callsign with -10. Empty until the sysop sets it, and the gateway will
    /// not start without it.
    /// </summary>
    public string ArdopCallsign { get; set; } = "";

    /// <summary>
    /// How the modem is provided: EXTERNAL (ardopcf, the default) or INTERNAL
    /// (the modem built into this program, using this PC's soundcard).
    /// </summary>
    public string ArdopModem { get; set; } = "EXTERNAL";

    /// <summary>
    /// Capture device for the internal modem: an index or part of its name.
    /// Ignored when the modem is external.
    /// </summary>
    public string ArdopCapture { get; set; } = "0";

    /// <summary>Playback device for the internal modem: an index or part of its name.</summary>
    public string ArdopPlayback { get; set; } = "0";

    /// <summary>
    /// How the internal modem keys the transmitter: VOX (no keying line), or
    /// RTS/DTR on a serial port. Ignored when the modem is external.
    /// </summary>
    public string ArdopPtt { get; set; } = "VOX";

    /// <summary>The serial port carrying RTS or DTR keying, such as COM3.</summary>
    public string ArdopPttPort { get; set; } = "";

    /// <summary>Maidenhead locator sent in ARDOP ID frames. Optional.</summary>
    public string ArdopGrid { get; set; } = "";

    /// <summary>Where the ARDOP modem listens. Loopback for a modem on this PC.</summary>
    public string ArdopHost { get; set; } = "127.0.0.1";

    /// <summary>ardopcf's command socket. 8515 is its documented default.</summary>
    public int ArdopCommandPort { get; set; } = 8515;

    /// <summary>ardopcf's data socket. 8516 is its documented default.</summary>
    public int ArdopDataPort { get; set; } = 8516;

    /// <summary>
    /// ARQ bandwidth in Hz: 200, 500, 1000 or 2000. The modem and the station
    /// calling us must agree; 2000 is the usual HF gateway setting.
    /// </summary>
    public int ArdopBandwidth { get; set; } = 2000;

    /// <summary>
    /// Hold off answering when the modem reports the channel busy. On by
    /// default: an HF gateway that transmits over another session is a nuisance
    /// on a shared band.
    /// </summary>
    public bool ArdopBusyBlock { get; set; } = true;

    /// <summary>The DX cluster host the node connects to, when the feed is on.</summary>
    public string DxClusterHost { get; set; } = "dxc.nc7j.com";

    /// <summary>The cluster's telnet port. 7373 is the usual DXSpider/AR-Cluster one.</summary>
    public int DxClusterPort { get; set; } = 7373;

    /// <summary>
    /// Node map registration (nodemap.g8bpq.net and similar). Reserved: parsed
    /// and written back, but no service reads it yet.
    /// </summary>
    public bool NodeMapEnabled { get; set; }

    /// <summary>SNMP counters. Reserved: parsed and written back, not served.</summary>
    public bool SnmpEnabled { get; set; }

    /// <summary>AXIP/AXUDP tunnels.</summary>
    public bool AxipUdpEnabled { get; set; }

    /// <summary>
    /// Telnet console: the node prompt over TCP, for a sysop or a station with
    /// no radio. Off by default like every other bridge.
    /// </summary>
    public bool TelnetEnabled { get; set; }

    /// <summary>TCP port for the telnet console. Zero keeps the listener off.</summary>
    public int TelnetPort { get; set; }

    /// <summary>
    /// Address the console binds to. Loopback by default: an exposed node
    /// prompt is an open door, and opening it is a decision.
    /// </summary>
    public string TelnetBind { get; set; } = "127.0.0.1";

    /// <summary>APRS-IS server the gateway connects to.</summary>
    public string AprsIsHost { get; set; } = "rotate.aprs2.net";

    /// <summary>APRS-IS port. 14580 is the filtered feed every server offers.</summary>
    public int AprsIsPort { get; set; } = 14580;

    /// <summary>Optional APRS-IS server-side filter, e.g. r/51.5/-0.1/200.</summary>
    public string AprsIsFilter { get; set; } = "";

    /// <summary>
    /// The radio port APRS is gated on. Zero leaves the gateway with nowhere to
    /// put a packet, which the startup log says rather than silently dropping.
    /// </summary>
    public int AprsRfPort { get; set; }

    /// <summary>Node map server host. BPQ reports to update.g8bpq.net.</summary>
    public string NodeMapServer { get; set; } = "update.g8bpq.net";

    /// <summary>Node map UDP port. BPQ's map listens on 81.</summary>
    public int NodeMapPort { get; set; } = 81;

    /// <summary>
    /// Minutes between node map reports. BPQ reports every 15 minutes; a node
    /// that reports faster is making itself a nuisance for no benefit.
    /// </summary>
    public int NodeMapIntervalMinutes { get; set; } = 15;

    /// <summary>SNMP agent UDP port. 161 is the standard one.</summary>
    public int SnmpPort { get; set; } = 161;

    /// <summary>Address the SNMP agent binds to. Loopback by default.</summary>
    public string SnmpBind { get; set; } = "127.0.0.1";

    /// <summary>
    /// SNMP read community. Empty is refused at startup: an agent that answers
    /// anyone is a counters leak, not a monitoring service.
    /// </summary>
    public string SnmpCommunity { get; set; } = "public";

    // --------------------------------------------------- web status page

    /// <summary>
    /// Port for the read-only status page. Zero, the default, means no
    /// listener at all: a node that was never asked for a web page has nothing
    /// open, which is the only safe default for something a stranger can read.
    /// </summary>
    public int WebStatusPort { get; set; }

    /// <summary>Address the status page binds to. Loopback by default.</summary>
    public string WebStatusBind { get; set; } = "127.0.0.1";

    /// <summary>
    /// Token a caller must send. Required before a bind outside loopback will
    /// start, because a page that lists the stations is a map of who is about.
    /// </summary>
    public string WebStatusToken { get; set; } = "";

    // ------------------------------------------------------ NET/ROM behaviour

    /// <summary>
    /// Whether NET/ROM routing runs on HF ports. Off by default: NET/ROM's
    /// NODES broadcasts are chatty and unsuitable for HF. The sysop may
    /// override, and the UI warns when they do.
    /// </summary>
    public bool NetRomOnHfEnabled { get; set; }

    /// <summary>
    /// INP3: time-based NET/ROM routing. Off by default, because it is an
    /// extension rather than part of the original protocol and a node that
    /// probes its neighbours every minute is doing traffic the sysop did not
    /// ask for. When on, neighbours are measured with L3RTT probes and a route
    /// with a measured time is preferred over one with only a quality figure.
    /// </summary>
    public bool Inp3Enabled { get; set; }

    /// <summary>Interval between NODES broadcasts, in minutes.</summary>
    public int NodesIntervalMinutes { get; set; } = 30;

    /// <summary>
    /// OBSINIT: the obsolescence count a route is set to when a NODES
    /// broadcast refreshes it. The table is swept once per broadcast interval,
    /// decrementing every route, and a route reaching zero is purged — so this
    /// is also how many intervals a route survives without being re-heard.
    /// <para>
    /// Canonical NET/ROM value is 6, which the library also defaults to.
    /// </para>
    /// </summary>
    public int NetRomObsInit { get; set; } = 6;

    /// <summary>
    /// OBSMIN: a route whose obsolescence has decayed below this is still kept
    /// and still usable, but is no longer advertised in our own NODES
    /// broadcasts. This stops a fading route being propagated network-wide
    /// while we are still willing to use it ourselves.
    /// <para>
    /// Canonical value is 4. It must not exceed <see cref="NetRomObsInit"/>,
    /// or a freshly-learned route would never be advertised at all.
    /// </para>
    /// </summary>
    public int NetRomObsMin { get; set; } = 4;

    /// <summary>
    /// MINQUAL: the worst quality a learned route may have and still be kept.
    /// A route derived below this floor is dropped rather than stored.
    /// <para>
    /// The canonical floor is 0 (keep everything), but real networks set it
    /// higher — 128 or 150 is common — to keep low-quality multi-hop routes
    /// out of the table. Raising it means learning fewer routes, never
    /// transmitting less, so it is safe to tune.
    /// </para>
    /// </summary>
    public int NetRomMinQuality { get; set; }

    /// <summary>
    /// MAXNODES: the most distinct destinations the routing table will hold.
    /// A memory-safety cap against an unbounded destination list on a busy
    /// network; once reached, further destinations are not learned.
    /// <para>
    /// Canonical value is 1024, matching the library's own default.
    /// </para>
    /// </summary>
    public int NetRomMaxNodes { get; set; } = 1024;

    /// <summary>
    /// NODESPACLEN: the most octets of NODES-broadcast information field to
    /// put in one UI frame. Null keeps the canonical 11-entries-per-frame
    /// packing. A lower value fragments a large routing table across more,
    /// smaller frames, which suits a slow or congested port.
    /// </summary>
    public int? NetRomNodesPacLen { get; set; }

    // --------------------------------------------------- BBS forwarding peers

    /// <summary>
    /// BBS forwarding neighbours. Each entry declares a peer callsign and
    /// whether personal mail is forwarded to them. The default for an absent
    /// peer is no forwarding: bulletins are sent but private mail is not,
    /// which is the RF-safe default.
    /// </summary>
    public List<ForwardPeerConfig> ForwardPeers { get; set; } = [];

    /// <summary>
    /// Interval between automatic FBB forwarding sessions, in minutes. Zero
    /// disables automatic forwarding, which leaves the FWD command as the only
    /// way mail moves. Set in the mailbox tab of Applications, or as
    /// FORWARDINTERVAL in the file.
    /// </summary>
    public int ForwardIntervalMinutes { get; set; }

    /// <summary>
    /// How many days a message is kept before expiry removes it. Zero, the
    /// default, means expiry is off: nothing is deleted until a sysop sets a
    /// number and confirms a run from the mailbox window. Set as MAILEXPIRY.
    /// </summary>
    public int MailExpiryDays { get; set; }

    /// <summary>
    /// Per-area expiry overrides for bulletins, as AREAEXPIRY=GENERAL,30|LOCAL,90.
    /// A pipe separates the parts because a semicolon starts a comment in the file.
    /// An area named here uses its own number; every other message uses
    /// <see cref="MailExpiryDays"/>.
    /// </summary>
    public List<AreaExpiryConfig> AreaExpiries { get; set; } = [];

    /// <summary>
    /// How many daily statistics records are kept, today included. Set as
    /// STATSRETENTION. Zero keeps today only; the default is 90 days, which is
    /// enough to see a season change without growing a file nobody reads.
    /// </summary>
    public int StatisticsRetentionDays { get; set; } = 90;

    /// <summary>
    /// Path to the Dire Wolf executable for soundcard modem support. When
    /// empty, soundcard ports will not work.
    /// </summary>
    public string DireWolfPath { get; set; } = "direwolf";

    // ------------------------------------------------------- callsign database

    public CallsignDbMode CallsignDbMode { get; set; } = CallsignDbMode.CacheOnly;

    /// <summary>
    /// How often, in days, to refresh the callsign database from the FCC.
    /// Zero disables automatic refresh entirely (the default). A value of 7
    /// is the traditional weekly refresh.
    /// </summary>
    public int CallsignDbRefreshIntervalDays { get; set; }

    /// <summary>
    /// Whether to look up unknown callsigns on demand via an online service.
    /// Off by default; when off, an unknown callsign is simply unknown and the
    /// node does not reach out to the network.
    /// </summary>
    public bool CallsignDbOnDemandLookupEnabled { get; set; }

    // ---------------------------------------------------------- LLM assistant

    /// <summary>
    /// The LLM assistant. Disabled until the sysop configures and enables it.
    /// </summary>
    public bool LlmEnabled { get; set; }

    public string LlmModelPath { get; set; } = "";

    /// <summary>
    /// The password a station sends with PASSWORD to gain sysop privilege.
    /// Empty means no password is set, so nobody can elevate.
    /// <para>
    /// Stored in the clear because it travels in the clear over RF anyway, and
    /// a hash would suggest a security property the medium cannot provide. A
    /// sysop should treat it as a shared secret among their operators, not as
    /// a credential worth reusing.
    /// </para>
    /// </summary>
    public string SysopPassword { get; set; } = "";

    /// <summary>
    /// Text shown to a station when it connects. Blank lines are preserved.
    /// </summary>
    public string ConnectText { get; set; } = "";

    /// <summary>
    /// How long a connected station may sit idle before the node disconnects
    /// it. Idle sessions hold a circuit and a slot that someone else could use.
    /// </summary>
    public int IdleTimeoutMinutes { get; set; } = 15;

    // ---------------------------------------------------------------- contents

    public List<PortConfig> Ports { get; set; } = [];
    public List<ApplicationConfig> Applications { get; set; } = [];

    /// <summary>
    /// Global directives QSPacket does not model, keyed by directive name.
    /// Retained so unknown BPQ settings survive a save.
    /// </summary>
    public Dictionary<string, string> GlobalSettings { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Every line that was not consumed by a modelled setting, in source order,
    /// with its position. This is the round-trip safety net.
    /// </summary>
    public List<RawLine> PreservedLines { get; set; } = [];

    /// <summary>
    /// The ordered structural record of the source file, used by the writer to
    /// reproduce the file faithfully on save. Empty for a config created from
    /// scratch (which is then written in canonical form).
    /// </summary>
    public ConfigLayout Layout { get; set; } = new();

    /// <summary>Parser warnings and validation problems, for the WARNINGS table.</summary>
    public List<ConfigDiagnostic> Diagnostics { get; set; } = [];

    // ---------------------------------------------------------------- queries

    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public PortConfig? FindPort(int portNum) => Ports.FirstOrDefault(p => p.PortNum == portNum);

    public IEnumerable<ConfigDiagnostic> AllDiagnostics =>
        Diagnostics
            .Concat(Ports.SelectMany(p => p.Diagnostics))
            .Concat(Applications.SelectMany(a => a.Diagnostics));
}

/// <summary>
/// How the node resolves callsigns to licence records.
/// </summary>
public enum CallsignDbMode
{
    /// <summary>
    /// Ship a full local copy of the FCC amateur database. Largest install,
    /// no network access ever needed.
    /// </summary>
    FullLocalDatabase,

    /// <summary>
    /// Keep a small local cache and look up unknown callsigns on demand.
    /// Requires <see cref="QspacketConfig.CallsignDbOnDemandLookupEnabled"/>.
    /// </summary>
    CacheWithLookup,

    /// <summary>
    /// Cache only. An unknown callsign stays unknown and is treated
    /// conservatively. No network access. This is the default.
    /// </summary>
    CacheOnly,
}
