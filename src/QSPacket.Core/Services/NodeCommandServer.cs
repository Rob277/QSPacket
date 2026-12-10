using System.IO;
using System.Text;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.NetRom.Transport;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using static QSPacket.Core.Services.LlmCommandService;

namespace QSPacket.Core.Services;

/// <summary>
/// Answers a station that has connected to the node.
/// <para>
/// This is the node's RF command surface: the commands a packet operator has
/// expected since the 1980s — <c>NODES</c>, <c>ROUTES</c>, <c>MHEARD</c>,
/// <c>C</c> to connect onward, <c>B</c> to reach the BBS, <c>I</c> for info,
/// <c>BYE</c> to leave. A sysop coming from BPQ or TheNet should find nothing
/// surprising here.
/// </para>
/// <para>
/// Two rules govern everything below. <b>A station may only do what its licence
/// and its privilege allow</b>: the access gate already decided whether it can
/// be here at all, and sysop commands need the password on top of that. And
/// <b>the node never invents state</b>: every table shown is the live one, and
/// an empty table says it is empty rather than looking broken.
/// </para>
/// </summary>
public sealed partial class NodeCommandServer : IAsyncDisposable
{
    private readonly NodeRuntime _runtime;
    private readonly SessionManager _sessions;
    private readonly Func<QspacketConfig> _config;

    /// <summary>
    /// Writes the configuration, when the host can. Set by the application so a
    /// peer added at the node prompt is saved rather than only living until the
    /// next reload. Null in a host with no configuration file of its own.
    /// </summary>
    public Func<Task>? SaveConfig { get; set; }

    /// <summary>NET/ROM routing, when running.</summary>
    public NetRomService? NetRom { get; set; }

    /// <summary>The BBS, when one is configured and running.</summary>
    public BbsService? Bbs { get; set; }

    /// <summary>BBS forwarding service, when the BBS is running.</summary>
    public BbsForwardingService? BbsForwarding { get; set; }

    /// <summary>
    /// Places Winlink calls over ARDOP. Null when the HF station is not running,
    /// and absent on a node with no mailbox to exchange.
    /// </summary>
    public QSPacket.Core.Rms.ArdopClient? Ardop { get; set; }

    /// <summary>
    /// The Winlink RMS gateway, when one is configured and running. It takes
    /// over its own callsign, because a B2F client and a person need completely
    /// different answers to the same connect.
    /// </summary>
    public RmsService? Rms { get; set; }

    /// <summary>
    /// The chat room, when one is configured and running. It is one room for
    /// the whole node, so a station routed in over NET/ROM and a local one on
    /// a 9600 backbone port talk to each other.
    /// </summary>
    public ChatService? Chat { get; set; }

    /// <summary>LLM assistant, when configured and enabled.</summary>
    public LlmCommandService? Llm { get; set; }

    /// <summary>
    /// Per-connection state keyed by (port, callsign).
    /// The outer dict selects a port; the inner dict selects the station.
    /// </summary>
    private readonly Dictionary<(int PortNum, string Callsign), StationContext> _stations
        = new();

    /// <summary>Per-connection read buffers keyed by (port, callsign).</summary>
    private readonly Dictionary<(int PortNum, string Callsign), StringBuilder> _buffers
        = new();

    /// <summary>Per-connection pending actions keyed by (port, callsign).</summary>
    private readonly Dictionary<(int PortNum, string Callsign), PendingCommand> _pendingCommands
        = new();

    /// <summary>Per-connection circuit subscriptions keyed by (port, callsign).</summary>
    private readonly Dictionary<(int PortNum, string Callsign), (NetRomCircuit Circuit, Action<NetRomCircuitCloseReason> OnClose)> _circuitSessions
        = new();

    private readonly object _gate = new();

    /// <summary>
    /// Sessions that already run a forward, so a call that is reported more than
    /// once still gets one exchange and not two fighting over the same link.
    /// </summary>
    private readonly HashSet<Ax25Session> _inboundForwards
        = new(ReferenceEqualityComparer.Instance);

    private readonly object _inboundGate = new();

    /// <summary>
    /// Counts wrong sysop passwords per callsign. Five failures in ten minutes
    /// lock that callsign for fifteen: a telnet console can guess faster than a
    /// person types, and a sysop who mistypes twice loses nothing.
    /// </summary>
    private readonly LoginThrottle _passwords = new();

    public NodeCommandServer(
        NodeRuntime runtime,
        SessionManager sessions,
        Func<QspacketConfig> config)
    {
        _runtime = runtime;
        _sessions = sessions;
        _config = config;

        _sessions.InputReceived += OnInputReceived;
        _sessions.SessionClosed += OnSessionClosed;

        // Start the idle-timeout sweep. It runs for the lifetime of the server
        // and checks every station's LastActivity once a minute.
        _idleSweep = IdleSweepLoopAsync();
    }

    /// <summary>Background loop that disconnects idle stations.</summary>
    private readonly Task _idleSweep;

    /// <summary>
    /// Sweeps connected stations and disconnects those whose idle time exceeds
    /// the configured limit. Runs once a minute so the sysop's configured
    /// timeout is enforced within one minute of expiry.
    /// </summary>
    private async Task IdleSweepLoopAsync()
    {
        while (true)
        {
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            int timeoutMinutes;
            List<(int PortNum, string Callsign)> expired;

            lock (_gate)
            {
                timeoutMinutes = _config().IdleTimeoutMinutes;
                if (timeoutMinutes <= 0) continue;

                var cutoff = DateTimeOffset.UtcNow - TimeSpan.FromMinutes(timeoutMinutes);
                expired = _stations
                    .Where(kv => kv.Value.LastActivity < cutoff)
                    .Select(kv => (kv.Value.PortNum, kv.Value.Callsign))
                    .ToList();
            }

            foreach (var (port, call) in expired)
            {
                var quiet = FindContext(call);

                if (quiet?.Circuit is { } circuit)
                {
                    WriteTo(quiet,
                        $"\rIdle timeout: disconnected after {timeoutMinutes} minute(s) of inactivity.\r");
                    circuit.Disconnect();
                }
                else
                {
                    _sessions.SendRaw(port, call, $"\rIdle timeout: disconnected after {timeoutMinutes} minute(s) of inactivity.\r");
                    _sessions.Disconnect(port, call, $"Idle timeout ({timeoutMinutes} min)");
                }
                Logged?.Invoke(this, new ServerLogEventArgs { Callsign = call, PortNum = port, Message = $"disconnected by idle timeout ({timeoutMinutes} min)" });
            }
        }
    }

    /// <summary>
    /// The live ports, so a connect can ask a VARA channel what it is doing.
    /// Null in a test that does not open ports.
    /// </summary>
    public PortManager? Ports { get; set; }

    /// <summary>Raised when the server wants to log something for the sysop.</summary>
    public event EventHandler<ServerLogEventArgs>? Logged;

    /// <summary>What a station is currently doing.</summary>
    private enum StationMode
    {
        /// <summary>At the node prompt.</summary>
        Node,

        /// <summary>Waiting to type the sysop password.</summary>
        AwaitingPassword,

        /// <summary>An outbound NET/ROM connect is in progress.</summary>
        Connecting,

        /// <summary>Bridged into a NET/ROM L4 circuit.</summary>
        Connected,

        /// <summary>Inside the BBS: reading and sending mail.</summary>
        Bbs,

        /// <summary>Composing a message body for the BBS.</summary>
        BbsComposing,

        /// <summary>In the chat room.</summary>
        Chat,

        /// <summary>Inside one of the node's small text applications.</summary>
        App,

        /// <summary>The RMS gateway owns this link; its bytes are not commands.</summary>
        Rms,
    }

    private sealed class StationContext
    {
        public required string Callsign { get; init; }
        public required int PortNum { get; init; }
        public required string PortId { get; init; }
        public StationMode Mode { get; set; } = StationMode.Node;
        public bool IsSysop { get; set; }
        public DateTimeOffset LastActivity { get; set; } = DateTimeOffset.UtcNow;
        public LicenseClass LicenseClass { get; set; } = LicenseClass.Unknown;

        /// <summary>The L4 circuit when bridged into Connected mode.</summary>
        public NetRomCircuit? ConnectedCircuit { get; set; }

        /// <summary>The plain AX.25 session when bridged into Connected mode, as on a VARA channel.</summary>
        public Ax25Session? ConnectedSession { get; set; }

        /// <summary>The station a plain AX.25 session is bridged to.</summary>
        public string? ConnectedRemote { get; set; }

        /// <summary>Cancel an in-progress connect.</summary>
        public CancellationTokenSource? ConnectCts { get; set; }

        /// <summary>The message being composed inside the BBS, if any.</summary>
        public BbsService.ComposerRequest? Composer { get; set; }

        /// <summary>The body collected so far while composing.</summary>
        public List<string> ComposerLines { get; set; } = [];

        /// <summary>
        /// True while an internet page (weather, propagation) is being fetched
        /// for this station. The fetch sends the prompt when it has the answer,
        /// so the command handler must not send one of its own first.
        /// </summary>
        public bool Busy { get; set; }

        /// <summary>The band or callsign the station asked DX to show, or empty.</summary>
        public string DxFilter { get; set; } = "";

        /// <summary>True once an inbound forward session has been detected.</summary>
        public bool InboundForwardingStarted { get; set; }

        /// <summary>
        /// The NET/ROM circuit this station arrived on, when it routed here
        /// rather than dialling us on AX.25. Replies go out through it, because
        /// there is no local AX.25 session to send on.
        /// </summary>
        public NetRomCircuit? Circuit { get; set; }

        /// <summary>The text application this station is inside, when it is in one.</summary>
        public string App { get; set; } = "";

        /// <summary>The station this one is talking to, inside the TALK application.</summary>
        public string? TalkPartner { get; set; }

        /// <summary>
        /// Where replies go when the station is not on a radio: a telnet
        /// console. Null on an AX.25 session, which leaves through
        /// SessionManager as it always has, so the radio path is unchanged.
        /// </summary>
        public Action<string>? TextSink { get; set; }

        /// <summary>When the station arrived, for the station tables.</summary>
        public DateTimeOffset ConnectedAt { get; init; } = DateTimeOffset.UtcNow;

        /// <summary>
        /// True once a line from this station has been handled. The first line
        /// is still allowed to be a peer's FBB SID, which is how a forwarding
        /// partner that speaks first is recognised.
        /// </summary>
        public bool SeenInput { get; set; }

    }

    // ------------------------------------------------------------------ input

    private void OnInputReceived(object? sender, SessionInputEventArgs e)
    {
        // A session this node opened itself is a conversation with a remote
        // station, not a station using the node. Its text belongs to whoever is
        // typing in that terminal, so it must not be read as commands.
        if (_sessions.IsOutboundSession(e.PortNum, e.Remote)) return;

        var context = GetOrCreateContext(e.PortNum, e.Callsign);

        // The RMS gateway consumes its own session byte for byte. Text here is
        // a B2F block or an attachment, not something a person typed, so none
        // of it may reach the command handler. The activity stamp is kept so
        // the idle sweep does not cut a slow transfer.
        if (context.Mode == StationMode.Rms)
        {
            context.LastActivity = DateTimeOffset.UtcNow;
            return;
        }

        // Check for an FBB forwarding SID on complete lines before buffering.
        // A remote BBS that connects sends a SID as its first line (e.g.
        // "[PDN-0.1-B12FHM$"). Detect it on a proper line boundary so ordinary
        // text that merely contains '[' or ";FW:" is still treated as input.
        foreach (var line in SplitLines(e.Text, context))
        {
            if (line.Length == 0) continue;
            // A peer that speaks first can still be recognised when the call
            // arrived on an application's own callsign: nothing has been typed
            // yet, so the first line is the peer's, not a command.
            bool firstLine = context.Mode is StationMode.Node or StationMode.Bbs &&
                             !context.SeenInput && !context.InboundForwardingStarted;

            if (firstLine && DetectInboundForward(line))
            {
                context.InboundForwardingStarted = true;
                _ = HandleInboundForwardAsync(context, e.Session);
                return;
            }
            context.LastActivity = DateTimeOffset.UtcNow;
            context.SeenInput = true;
            try { HandleLine(context, line); }
            catch (Exception ex) { Send(context, $"*** Command failed: {ex.Message}"); SendPrompt(context); }
        }
    }

    /// <summary>
    /// Detects whether a line is an FBB SID, indicating an inbound BBS
    /// forwarding session. The SID format is "[VERSION-FEATURES$" or just
    /// opens with a bracket.
    /// </summary>

    /// <summary>
    /// Starts an inbound FBB forwarding exchange when a peer BBS connects.
    /// The peer is the answerer in FBB terms (we dialled), but since *they*
    /// dialled *us*, we are the answerer.
    /// </summary>

    /// <summary>
    /// Proves the CMS account password: TLS, secure login and the forwarder
    /// list, then disconnect. No mail is offered or changed, so this is safe to
    /// run whenever a credential is entered or rotated.
    /// </summary>

    /// <summary>
    /// Places a Winlink B2F call over ARDOP: the HF counterpart of FWD, but for
    /// a Winlink station rather than an AX.25 BBS peer. Sysop-only, because it
    /// keys a transmitter and occupies the band.
    /// </summary>

    /// <summary>
    /// Adds a forwarding peer. Sysop-only.
    /// </summary>

    /// <summary>
    /// Writes the configuration after a command that changed it.
    /// <para>
    /// Best effort and reported either way: a sysop who added a peer and saw
    /// "added" must be told if it could not be saved, or the list quietly
    /// disappears at the next restart with no clue why.
    /// </para>
    /// </summary>

    /// <summary>
    /// Accumulates partial input and yields complete lines.
    /// <para>
    /// A packet operator's typing arrives in fragments, and a command may be
    /// split mid-word. Echoing and buffering here is what makes the console
    /// behave like a terminal rather than like a machine reading packets.
    /// </para>
    /// </summary>

    private IEnumerable<string> SplitLines(string input, StationContext context)
    {
        StringBuilder buffer;
        lock (_gate)
        {
            if (!_buffers.TryGetValue((context.PortNum, context.Callsign), out var existing))
            {
                existing = new StringBuilder();
                _buffers[(context.PortNum, context.Callsign)] = existing;
            }
            buffer = existing;
        }

        var complete = new List<string>();
        var echo = new StringBuilder();

        foreach (char c in input)
        {
            // Backspace and delete, which a terminal-style console should honour.
            if (c is '\b' or (char)0x7F)
            {
                if (buffer.Length > 0) buffer.Length--;
                echo.Append("\b \b");
                continue;
            }

            if (c is '\r' or '\n')
            {
                complete.Add(buffer.ToString().Trim());
                buffer.Clear();
                echo.Append("\r");
                continue;
            }

            // A printable character is echoed back so the operator sees what
            // they typed, which is what every packet console does.
            if (!char.IsControl(c))
            {
                buffer.Append(c);
                echo.Append(c);
            }
        }

        // One echo per input event, not one frame per character.
        //
        // A frame per keystroke competes with the station's own transmission
        // for the link's window, and on a real channel it would also waste
        // airtime. Echoing each batch as it arrives gives the operator the same
        // experience at a fraction of the traffic.
        if (echo.Length > 0)
            SendEcho(context, echo.ToString());

        return complete;
    }

    private StationContext GetOrCreateContext(int portNum, string callsign)
    {
        lock (_gate)
        {
            var key = (portNum, callsign);
            if (_stations.TryGetValue(key, out var existing)) return existing;
            var context = new StationContext
            {
                Callsign = callsign,
                PortNum = portNum,
                PortId = _runtime.FindPort(portNum)?.Id ?? $"port {portNum}",
            };
            _stations[key] = context;
            return context;
        }
    }

    // --------------------------------------------------------------- lifecycle

    /// <summary>
    /// Greets a newly admitted station. Called by the host once the access gate
    /// has let the station in.
    /// <para>
    /// <paramref name="localCall"/> is the callsign the station dialled. An
    /// application's own callsign takes the station straight into that
    /// application, which is what a station dialling GB7TST-1 for the BBS
    /// expects; the node's callsign gets the node prompt.
    /// </para>
    /// </summary>
    public void GreetStation(int portNum, string callsign, string? localCall = null)
    {
        var context = GetOrCreateContext(portNum, callsign);
        var application = ApplicationFor(localCall);

        // A forwarding partner is answered with the FBB exchange and nothing
        // else. In FBB the answerer sends its SID first, so a welcome banner in
        // front of it is protocol noise: the peer rejects the session at once.
        if (IsForwardingPartner(callsign) &&
            _sessions.FindSession(portNum, callsign) is { } partnerSession)
        {
            context.InboundForwardingStarted = true;
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = callsign,
                PortNum = portNum,
                Message = $"connected on {context.PortId} as a forwarding partner",
            });

            _ = HandleInboundForwardAsync(context, partnerSession);
            return;
        }

        // A mailbox call answers as the mailbox: the operator dialled the BBS
        // number, so give them mail commands rather than the node lobby.
        if (application is not null && IsChat(application) && Chat is not null)
        {
            EnterChat(context, application);

            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = callsign,
                PortNum = portNum,
                Message = $"connected on {context.PortId} to the chat room ({application.Callsign})",
            });

            return;
        }

        if (application is not null && IsBbs(application) && Bbs is not null)
        {
            EnterBbs(context, application);

            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = callsign,
                PortNum = portNum,
                Message = $"connected on {context.PortId} to the BBS ({application.Callsign})",
            });

            return;
        }

        // The gateway speaks first and decides what the peer is from its first
        // bytes. No banner, because a B2F client would take it for protocol.
        if (application is not null && IsRms(application) && Rms is not null)
        {
            EnterRms(context, application);

            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = callsign,
                PortNum = portNum,
                Message = $"connected on {context.PortId} to the RMS gateway ({application.Callsign})",
            });

            return;
        }

        // The small text applications answer their own callsign the same way:
        // dialling WHO reaches WHO, not the node lobby.
        if (application is not null && IsTextApp(application))
        {
            EnterApp(context, application);

            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = callsign,
                PortNum = portNum,
                Message = $"connected on {context.PortId} to {application.Alias} ({application.Callsign})",
            });

            return;
        }

        // Landing page: brief lobby with essentials — identity, apps, and
        // a prompt to use the assistant. Air time matters on RF.
        Send(context, "");
        Send(context, $"***  {_runtime.Identity.NodeCall}" +
                      (_runtime.Identity.NodeAlias.Length > 0 ? $" ({_runtime.Identity.NodeAlias})" : "") +
                      "  ***");

        // Reached an application's callsign that has nothing behind it, or a
        // mailbox that is not running: say so instead of pretending the station
        // arrived at the node for no reason.
        if (application is not null)
            Send(context, $"{application.Alias} ({application.Callsign}) is not running, so this is the node.");

        Send(context, "");

        // Applications, listed compactly.
        var apps = _config().Applications;
        if (apps.Count > 0)
        {
            var appLine = string.Join(", ", apps.OrderBy(a => a.ApplNum).Select(a =>
                a.AnswersOnSsid ? $"{a.Alias} {a.Callsign}" : $"{a.Alias} (node command)"));
            Send(context, $"Apps: {appLine}");
            Send(context, "");
        }

        // Greeting with a nudge toward the assistant.
        if (_config().ConnectText.Length > 0)
        {
            foreach (var line in _config().ConnectText.Replace("\r\n", "\n").Split('\n'))
                if (line.Trim().Length > 0) Send(context, line);
        }
        else
        {
            Send(context, $"{callsign}, welcome. Need something? Try ASK or ?");
        }

        Send(context, $"Port {context.PortId}.");
        SendPrompt(context);

        Logged?.Invoke(this, new ServerLogEventArgs
        {
            Callsign = callsign,
            PortNum = portNum,
            Message = $"connected on {context.PortId}",
        });
    }

    /// <summary>
    /// Hands a connection that dialled the gateway callsign to the RMS service.
    /// The gateway sends its SID itself, so nothing is written here: a B2F
    /// client must not see a human banner before the protocol starts.
    /// </summary>
    private void EnterRms(StationContext context, ApplicationConfig application)
    {
        context.Mode = StationMode.Rms;
        context.App = "RMS";

        var session = _sessions.FindSession(context.PortNum, context.Callsign);

        if (Rms is null || session is null)
        {
            // The store or the link is missing: answer as the text app rather
            // than leave the station looking at a silent link.
            context.Mode = StationMode.App;
            EnterApp(context, application);
            return;
        }

        var connection = Rms.Begin(
            _sessions, context.PortNum, session.Context.Remote.ToString(), session);

        _ = connection.StartAsync();
    }

    private static bool IsRms(ApplicationConfig application) =>
        application.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase);

    private void OnSessionClosed(object? sender, SessionClosedEventArgs e)
    {
        Llm?.ClearHistory(e.Callsign);

        bool wasChatting;

        lock (_gate)
        {
            // Tear down any active circuit bridge for this station.
            if (_circuitSessions.TryGetValue((e.PortNum, e.Callsign), out var entry))
            {
                entry.Circuit.Disconnect();
                _circuitSessions.Remove((e.PortNum, e.Callsign));
            }

            wasChatting = _stations.TryGetValue((e.PortNum, e.Callsign), out var closing) &&
                          closing.Mode == StationMode.Chat;

            _stations.Remove((e.PortNum, e.Callsign));
            _buffers.Remove((e.PortNum, e.Callsign));
            _pending.Remove(e.Callsign);
        }

        // A station whose link drops leaves the room the same way one that typed
        // B does, so nobody is left talking to a station that has gone.
        if (wasChatting) AnnounceChatLeft(e.Callsign);
    }

    // -------------------------------------------------------------- the commands

    private void HandleLine(StationContext context, string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string command = parts[0].ToUpperInvariant();

        // A station part-way through typing a password gets no other commands.
        if (context.Mode == StationMode.AwaitingPassword)
        {
            HandlePassword(context, line);
            return;
        }

        // A station in Connecting mode can only cancel with BYE or type
        // further text that queues for the connect result.
        if (context.Mode == StationMode.Connecting)
        {
            if (command is "BYE" or "Q" or "QUIT" or "EXIT")
            {
                context.ConnectCts?.Cancel();
                context.ConnectCts?.Dispose();
                context.ConnectCts = null;
                context.Mode = StationMode.Node;
                Send(context, $"{_runtime.Identity.NodeCall} out.");
                SendPrompt(context);
                return;
            }

            // Any other line is ignored while connecting. A brief message
            // would be noise on every keystroke.
            return;
        }

        // A station composing a BBS message gets its lines collected, until a
        // line containing only a dot ends the message.
        if (context.Mode == StationMode.BbsComposing)
        {
            HandleComposing(context, line);
            return;
        }

        // A station inside the BBS gets BBS commands, not node commands.
        if (context.Mode == StationMode.Bbs)
        {
            HandleBbsCommand(context, line);
            return;
        }

        // Likewise a station in the chat room: its lines are chat, not commands.
        if (context.Mode == StationMode.Chat)
        {
            HandleChatCommand(context, line);
            return;
        }

        // And a station inside a text application answers that application.
        if (context.Mode == StationMode.App)
        {
            HandleAppLine(context, line);
            return;
        }

        // A station bridged into a NET/ROM circuit sends every line into it.
        // BYE drops back to the node prompt.
        if (context.Mode == StationMode.Connected)
        {
            if (command is "BYE" or "Q" or "QUIT" or "EXIT")
            {
                HandleBye(context);
                return;
            }

            if (context.ConnectedCircuit is not null)
            {
                NetRom?.SendCircuitData(context.ConnectedCircuit,
                    System.Text.Encoding.ASCII.GetBytes(line + "\r"));
            }
            else if (context.ConnectedSession is { } linked)
            {
                _sessions.SendLayer3(context.PortNum, linked,
                    System.Text.Encoding.ASCII.GetBytes(line + "\r"), Ax25Pid.NoLayer3);
            }
            return;
        }

        // A text application's alias is also a command word, and INFO, HELP and
        // SYSOP are both. A slot the sysop gave one wins: an application that
        // exists in the configuration must never be shadowed by a command of
        // the same name, or the command-only slot the Applications window
        // creates for exactly these three could not be reached at all. The
        // one-letter forms - ?, H, I, S - still reach the node's own pages.
        var textApplication = _config().Applications.FirstOrDefault(a =>
            a.Alias.Length > 0 && a.Alias.Equals(command, StringComparison.OrdinalIgnoreCase));

        if (textApplication is not null && IsTextApp(textApplication))
        {
            EnterApp(context, textApplication, parts);
            return;
        }

        switch (command)
        {
            case "?" or "H" or "HELP":
                SendHelp(context);
                break;

            case "I" or "INFO":
                SendInfo(context);
                break;

            case "N" or "NODES":
                SendNodes(context);
                break;

            case "R" or "ROUTES":
                SendRoutes(context);
                break;

            case "P" or "PORTS":
                SendPorts(context);
                break;

            case "MH" or "MHEARD":
                SendMheard(context, parts.Length > 1 ? parts[1] : null);
                break;

            case "L" or "LINKS":
                SendLinks(context);
                break;

            case "U" or "USERS":
                SendUsers(context);
                break;

            case "S" or "STATUS":
                SendStatus(context);
                break;

            case "C" or "CONNECT":
                HandleConnect(context, parts);
                break;

            case "B" or "BBS":
                HandleBbs(context);
                break;

            case "CHAT":
                HandleChat(context);
                break;

            case "FWD" or "FORWARD":
                HandleForward(context, parts);
                break;

            case "FWDADD":
                HandleForwardAdd(context, parts);
                break;

            case "FWDDROP":
                HandleForwardDrop(context, parts);
                break;

            case "FWDLIST":
                HandleForwardList(context);
                break;

            case "FWDALL":
                HandleForwardAll(context);
                break;

            case "HFCALL":
                HandleHfCall(context, parts);
                break;

            case "CMSTEST":
                HandleCmsTest(context);
                break;

            case "PASSWORD" or "PASS":
                BeginPassword(context);
                break;

            case "SYSOP":
                SendSysopStatus(context);
                break;

            case "LICSTATUS" or "DBSTATUS":
                SendLicenseStatus(context);
                break;

            case "LOOKUP" or "LICENCE" or "LICENSE":
                HandleLookup(context, parts);
                break;

            case "LICCHECK":
                HandleLicenseCheck(context, parts);
                break;

            case "BYE" or "Q" or "QUIT" or "EXIT":
                HandleBye(context);
                break;

            case "ASK":
                HandleAsk(context, line);
                break;

            case "CONFIRM":
                HandleConfirm(context);
                break;

            default:
            {
                // An application's alias is also its command. An application
                // kept off the air (NODEONLY) has to be reachable some way, and
                // typing its alias is what a packet operator tries first. Text
                // applications were already resolved above the switch, so what
                // is left here is the mailbox, the chat room and hand-added
                // slots.
                var application = _config().Applications.FirstOrDefault(a =>
                    a.Alias.Length > 0 && a.Alias.Equals(command, StringComparison.OrdinalIgnoreCase));

                if (application is not null && IsBbs(application))
                {
                    HandleBbs(context);
                    break;
                }

                if (application is not null && IsChat(application) && Chat is not null)
                {
                    HandleChat(context, application);
                    break;
                }

                if (application is not null)
                {
                    Send(context,
                        $"{application.Alias} ({application.Callsign}) is configured, but nothing is running " +
                        "behind it yet.");
                    SendPrompt(context);
                    break;
                }

                Send(context, $"Unknown command: {parts[0]}. Type ? for a list.");
                SendPrompt(context);
                break;
            }
        }
    }

    // ------------------------------------------------------------------ help

    // The command list is a public list, not string literals inside SendHelp,
    // so the generated reference in docs/commands.md is compared against the
    // same text a caller sees. A test fails when the two drift.

    /// <summary>The lines HELP prints before the application aliases.</summary>
    public static IReadOnlyList<string> HelpBeforeApps { get; } =
    [
        "Commands:",
        "  I            node information",
        "  N            list NET/ROM nodes",
        "  R            list routes",
        "  P            list ports",
        "  MH [port]    stations recently heard",
        "  L            connected links",
        "  U            stations using the node",
        "  S            node status",
        "  C <call>     connect; C <port> <call> forces that port",
    ];

    /// <summary>The lines HELP prints after the application aliases.</summary>
    public static IReadOnlyList<string> HelpAfterApps { get; } =
    [
        "  B            connect to the BBS, if one is configured",
        "  CHAT         join the chat room, if one is configured",
        "  FWD <call>   forward pending mail to a BBS peer",
        "  FWDADD/DROP/LIST/FWDALL   forwarding peers",
        "  HFCALL <call>   Winlink exchange over ARDOP (HF)",
        "  CMSTEST         Test the Winlink CMS login without sending mail",
        "  LOOKUP <call> licence class and location",
        "  LICCHECK <call> <port>   whether a callsign may use a port",
        "  PASSWORD     identify as sysop",
        "  ASK <text>   plain-English assistant",
        "  CONFIRM      confirm the assistant's action",
        "  BYE          disconnect",
    ];

    private void SendHelp(StationContext context)
    {
        foreach (var line in HelpBeforeApps)
        {
            Send(context, line);
        }

        var apps = _config().Applications;
        if (apps.Count > 0)
            Send(context, "Apps: " + string.Join(", ", apps.OrderBy(a => a.ApplNum).Select(a => a.Alias)));

        foreach (var line in HelpAfterApps)
        {
            Send(context, line);
        }

        SendPrompt(context);
    }

    // ---------------------------------------------------------------- tables

    // ------------------------------------------------------------- connect on

    /// <summary>
    /// Initiates FBB B2F forwarding to another BBS. The station must have
    /// sysop privilege, because forwarding sends data over the air and
    /// exchanges MIDs with a peer: letting any random connect do this would
    /// be a security hole and an administrative mess.
    /// </summary>

    /// <summary>
    /// Enters the BBS, if one is running. The station's mode changes so that
    /// subsequent lines are BBS commands rather than node commands, which is
    /// what an operator expects: <c>B</c> takes you into the mailbox.
    /// </summary>

    /// <summary>
    /// Puts a station into the mailbox, whether it typed <c>B</c> or dialled the
    /// BBS callsign.
    /// </summary>

    /// <summary>
    /// The configured application whose callsign a station dialled, or null
    /// when it reached the node itself. The node call is never an application's,
    /// even if a slot lists it.
    /// </summary>
    private ApplicationConfig? ApplicationFor(string? localCall)
    {
        if (localCall is null || localCall.Length == 0) return null;

        string nodeCall = _config().NodeCall.Length > 0
            ? _config().NodeCall
            : _runtime.Identity.NodeCall;

        if (nodeCall.Length > 0 && localCall.Equals(nodeCall, StringComparison.OrdinalIgnoreCase))
            return null;

        return _config().Applications.FirstOrDefault(a =>
            a.AnswersOnSsid &&
            a.Callsign.Length > 0 &&
            a.Callsign.Equals(localCall, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsBbs(ApplicationConfig application) =>
        application.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase);

    private static bool IsChat(ApplicationConfig application) =>
        application.Alias.Equals("CHAT", StringComparison.OrdinalIgnoreCase);

    // --------------------------------------------------------------- chat room

    /// <summary>
    /// Enters the chat room, whether the station typed <c>CHAT</c> or dialled
    /// the application's callsign. The room is shared by every port, so this is
    /// also how a station that arrived over NET/ROM or a backbone link gets in.
    /// </summary>

    /// <summary>Handles one line typed inside the chat room.</summary>

    /// <summary>
    /// Takes a station out of the room and tells the others. Called both when a
    /// station types B and when its session closes, because a dropped link
    /// should not leave the room talking to someone who is no longer there.
    /// </summary>

    /// <summary>
    /// Callers at the telnet console. They are not AX.25 sessions, so nothing in
    /// NodeRuntime lists them: a station table that ignored them would say
    /// nobody is here while somebody is sitting at the prompt.
    /// </summary>

    /// <summary>
    /// Flushes the room's replies at once. Chat has no prompt to mark the end
    /// of a reply, and a station waiting to type should not be made to wait for
    /// a prompt that is never coming.
    /// </summary>

    /// <summary>Handles one command from a station inside the BBS.</summary>

    /// <summary>
    /// Collects a message body line by line. The first line is the subject when
    /// the send command did not carry one; a line containing only a dot ends the
    /// message.
    /// </summary>

    /// <summary>
    /// Stores the composed message and returns the station to the BBS prompt.
    /// </summary>

    // ------------------------------------------------------------ privilege

    /// <summary>
    /// Says how long a locked callsign must wait, in whole minutes so the answer
    /// does not change between one line and the next.
    /// </summary>

    // --------------------------------------------------------------- LLM

    /// <summary>
    /// Proactively suggests a relevant next step after an assistant reply,
    /// so an RF station operator gets a guided experience without extra
    /// transmissions. Kept to one line per reply to save air time.
    /// </summary>

    // ---------------------------------------------------------- licence info

    /// <summary>
    /// Looks a callsign up. Available to any user, because knowing whether a
    /// station is licensed is useful to everyone on the band, and it is public
    /// record besides.
    /// </summary>

    /// <summary>
    /// Checks whether a callsign would be allowed on a port. Sysop-only,
    /// because the answer exposes the node's access policy.
    /// </summary>

    // ----------------------------------------------------------------- leaving

    private void HandleBye(StationContext context)
    {
        // In Connecting mode, BYE cancels the attempt.
        if (context.Mode == StationMode.Connecting)
        {
            context.ConnectCts?.Cancel();
            context.ConnectCts?.Dispose();
            context.ConnectCts = null;
            context.Mode = StationMode.Node;
            Send(context, $"{_runtime.Identity.NodeCall} out.");
            SendPrompt(context);
            return;
        }

        // In Connected mode, BYE drops back to the node prompt.
        if (context.Mode == StationMode.Connected)
        {
            lock (_gate)
            {
                if (_circuitSessions.TryGetValue((context.PortNum, context.Callsign), out var entry))
                {
                    entry.Circuit.Disconnect();
                    _circuitSessions.Remove((context.PortNum, context.Callsign));
                }

                if (context.ConnectedSession is { } linked && context.ConnectedRemote is { } remote)
                    _sessions.Disconnect(context.PortNum, remote, "Disconnected by the operator");

                context.Mode = StationMode.Node;
                context.ConnectedCircuit = null;
                context.ConnectedSession = null;
                context.ConnectedRemote = null;
            }

            Send(context, $"{_runtime.Identity.NodeCall} out.");
            SendPrompt(context);
            return;
        }

        // At the node prompt, BYE disconnects from the node entirely.
        Send(context, $"{_runtime.Identity.NodeCall} out.");
        SendPrompt(context);

        _sessions.Disconnect(context.PortNum, context.Callsign, "Disconnected by the station");
    }

    // ---------------------------------------------------------------- sending

    /// <summary>
    /// Sends a reply to a station.
    /// <para>
    /// <b>Batching matters on RF.</b> Every call here becomes a separate AX.25
    /// I-frame that must be acknowledged before the next is sent, so a reply of
    /// ten lines would be ten round-trips: slow, and on a marginal link likely
    /// to fail partway. A real node sends a reply as one transmission, so the
    /// lines are accumulated and flushed together at the prompt.
    /// </para>
    /// </summary>
    private void Send(StationContext context, string line)
    {
        lock (_gate)
        {
            if (!_pending.TryGetValue(context.Callsign, out var buffer))
            {
                buffer = new StringBuilder();
                _pending[context.Callsign] = buffer;
            }

            buffer.Append(line).Append('\r');
        }
    }

    /// <summary>
    /// Sends the prompt, flushing everything queued for this station first.
    /// <para>
    /// The prompt is therefore both the end of the reply and the signal that it
    /// has been sent, which is what a terminal expects and what a scripted
    /// client can wait for.
    /// </para>
    /// </summary>
    // ----------------------------------------------------------- telnet console

    /// <summary>
    /// Attaches a caller who arrived on the telnet listener, so the node prompt,
    /// the BBS, the chat room and the text applications all answer as they do
    /// on the air.
    /// <para>
    /// The caller gets a synthetic port number: node state is keyed by (port,
    /// callsign), and a console user must never be confused with a station that
    /// happens to share the callsign on a radio port.
    /// </para>
    /// </summary>
    public void AttachTextStation(int portNum, string callsign, Action<string> send)
    {
        var context = GetOrCreateContext(portNum, callsign);
        context.TextSink = send;

        Logged?.Invoke(this, new ServerLogEventArgs
        {
            Callsign = callsign,
            PortNum = portNum,
            Message = "logged in to the telnet console",
        });

        GreetStation(portNum, callsign);
    }

    /// <summary>
    /// Forgets a console caller. Nothing is sent: the socket has already gone,
    /// and a node that keeps typing into a closed connection only queues work.
    /// <para>
    /// A console produces no AX.25 session close, so this is its only chance to
    /// tidy up. It does what <see cref="OnSessionClosed"/> does, or a caller who
    /// shuts the window would stay in the chat room for ever: the room would
    /// keep a member who can never answer, and every line said would be written
    /// into a dead socket.
    /// </para>
    /// </summary>
    public void DetachTextStation(int portNum, string callsign)
    {
        Llm?.ClearHistory(callsign);

        bool wasChatting;

        lock (_gate)
        {
            var key = _stations.Keys.FirstOrDefault(k =>
                k.PortNum == portNum &&
                k.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase));

            wasChatting = key.Callsign is not null &&
                          _stations[key].Mode == StationMode.Chat;

            if (key.Callsign is not null) _stations.Remove(key);

            _buffers.Remove((portNum, callsign));
            _pending.Remove(callsign);
        }

        // The same farewell a station gets when it types B or its link drops.
        if (wasChatting) AnnounceChatLeft(callsign);
    }

    // ------------------------------------------------------- NET/ROM circuits

    /// <summary>
    /// Attaches an inbound NET/ROM L4 circuit to the command surface, so a
    /// station that routed here gets the node prompt instead of silence.
    /// <para>
    /// The library hands over the circuit, not a session: input arrives on
    /// <c>DataReceived</c> and replies leave through <c>Send</c>. From here on
    /// the station is treated exactly like one that dialled us, which is what
    /// lets it type CHAT or BBS and be answered.
    /// </para>
    /// </summary>
    public void AttachCircuit(NetRomCircuit circuit, int portNum, string portId, string userCall)
    {
        var context = GetOrCreateContext(portNum, userCall);
        context.Circuit = circuit;

        circuit.DataReceived += data =>
            ReceiveText(portNum, userCall, System.Text.Encoding.ASCII.GetString(data.Span));

        circuit.Closed += _ => OnCircuitClosed(portNum, userCall);

        Logged?.Invoke(this, new ServerLogEventArgs
        {
            Callsign = userCall,
            PortNum = portNum,
            Message = $"arrived over NET/ROM on {portId}",
        });

        GreetStation(portNum, userCall);
    }

    /// <summary>
    /// Feeds text to a connected station as if it had typed it. The AX.25 path
    /// and the NET/ROM circuit path both arrive here, so a station is answered
    /// the same way whichever way it reached the node.
    /// </summary>
    public void ReceiveText(int portNum, string callsign, string text)
    {
        var context = GetOrCreateContext(portNum, callsign);
        context.LastActivity = DateTimeOffset.UtcNow;

        foreach (var line in SplitLines(text, context))
        {
            if (line.Length == 0) continue;

            try { HandleLine(context, line); }
            catch (Exception ex)
            {
                Send(context, $"*** Command failed: {ex.Message}");
                SendPrompt(context);
            }
        }
    }

    private void OnCircuitClosed(int portNum, string callsign)
    {
        lock (_gate)
        {
            _stations.Remove((portNum, callsign));
            _buffers.Remove((portNum, callsign));
            _pending.Remove(callsign);
        }

        AnnounceChatLeft(callsign);
    }

    /// <summary>
    /// Writes to a station wherever it is: down its circuit when it routed in
    /// over NET/ROM, otherwise on its AX.25 session.
    /// </summary>
    private void WriteTo(StationContext context, string text)
    {
        if (context.TextSink is { } sink)
        {
            // A console can close between a station's last line and our reply.
            // That is an ordinary end of session, not a fault, and it must not
            // throw the command handler off its feet.
            try
            {
                sink(text);
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
            {
                Logged?.Invoke(this, new ServerLogEventArgs
                {
                    Callsign = context.Callsign,
                    PortNum = context.PortNum,
                    Message = $"reply dropped: the console has gone ({ex.GetType().Name})",
                });
            }

            return;
        }

        if (context.Circuit is { } circuit)
        {
            // A circuit can close between a station's last line and our reply.
            // That is an ordinary end of session, not a fault, and it must not
            // throw a command handler off its feet.
            try
            {
                circuit.Send(System.Text.Encoding.ASCII.GetBytes(text));
            }
            catch (Exception ex) when (ex is InvalidOperationException or ObjectDisposedException or ArgumentException)
            {
                Logged?.Invoke(this, new ServerLogEventArgs
                {
                    Callsign = context.Callsign,
                    PortNum = context.PortNum,
                    Message = $"reply dropped: the circuit has closed ({ex.GetType().Name})",
                });
            }

            return;
        }

        _sessions.SendRaw(context.PortNum, context.Callsign, text);
    }

    private void SendPrompt(StationContext context)
    {
        string payload;

        lock (_gate)
        {
            payload = _pending.TryGetValue(context.Callsign, out var buffer)
                ? buffer.ToString()
                : "";

            if (buffer is not null) buffer.Clear();
        }

        WriteTo(context, payload + "\r> ");
    }

    /// <summary>
    /// Echoes typed characters back to the station, so the operator sees what
    /// they typed. Sent immediately rather than batched, because echo that
    /// arrives with the reply would be useless.
    /// </summary>
    private void SendEcho(StationContext context, string text) => WriteTo(context, text);

    /// <summary>Replies queued for each station, flushed at the prompt.</summary>
    private readonly Dictionary<string, StringBuilder> _pending = new(StringComparer.OrdinalIgnoreCase);

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..length];

    private static string FormatUptime(TimeSpan uptime)
    {
        if (uptime.TotalDays >= 1) return $"{(int)uptime.TotalDays}d {uptime.Hours}h {uptime.Minutes}m";
        if (uptime.TotalHours >= 1) return $"{(int)uptime.TotalHours}h {uptime.Minutes}m";
        if (uptime.TotalMinutes >= 1) return $"{(int)uptime.TotalMinutes}m {uptime.Seconds}s";
        return $"{(int)uptime.TotalSeconds}s";
    }

    public ValueTask DisposeAsync()
    {
        _sessions.InputReceived -= OnInputReceived;
        _sessions.SessionClosed -= OnSessionClosed;
        return ValueTask.CompletedTask;
    }
}

/// <summary>Something the command server did, for the sysop's log.</summary>
public sealed class ServerLogEventArgs : EventArgs
{
    public required string Callsign { get; init; }
    public required int PortNum { get; init; }
    public required string Message { get; init; }
}
