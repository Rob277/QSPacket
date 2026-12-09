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
            if (context.Mode == StationMode.Node && !context.InboundForwardingStarted &&
                DetectInboundForward(line))
            {
                context.InboundForwardingStarted = true;
                _ = HandleInboundForwardAsync(context, e.Session);
                return;
            }
            context.LastActivity = DateTimeOffset.UtcNow;
            try { HandleLine(context, line); }
            catch (Exception ex) { Send(context, $"*** Command failed: {ex.Message}"); SendPrompt(context); }
        }
    }

    /// <summary>
    /// Detects whether a line is an FBB SID, indicating an inbound BBS
    /// forwarding session. The SID format is "[VERSION-FEATURES$" or just
    /// opens with a bracket.
    /// </summary>
    private static bool DetectInboundForward(string line)
    {
        // FBB SID: starts with '[' followed by alphanumeric (version),
        // then '-' and capability letters, ending with '$'.
        // BPQ also auto-detects ";FW:" lines per the LinBPQ compat spec.
        ReadOnlySpan<char> s = line.TrimStart().AsSpan();
        return s.Length > 2 && (s[0] == '[' && char.IsLetterOrDigit(s.Length > 1 ? s[1] : ' ')
            || s.StartsWith(";FW:", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Starts an inbound FBB forwarding exchange when a peer BBS connects.
    /// The peer is the answerer in FBB terms (we dialled), but since *they*
    /// dialled *us*, we are the answerer.
    /// </summary>
    private async Task HandleInboundForwardAsync(StationContext context, Ax25Session session)
    {
        if (BbsForwarding is null) return;
        string peer = context.Callsign;
        try
        {
            var exchange = new BbsForwardingExchange(
                BbsForwarding, peer, context.PortNum, session, _sessions);
            var result = await exchange.StartAsync().ConfigureAwait(false);
            _sessions.Disconnect(context.PortNum, peer, "Forwarding complete");
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = peer,
                PortNum = context.PortNum,
                Message = result.Failure is null
                    ? $"Inbound forward: sent {result.Sent}, received {result.Received}"
                    : $"Inbound forward failed: {result.Failure}",
            });
        }
        catch (Exception ex)
        {
            _sessions.Disconnect(context.PortNum, peer, "Forward error");
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = peer,
                PortNum = context.PortNum,
                Message = $"Inbound forward error: {ex.Message}",
            });
        }
    }

    /// <summary>
    /// Proves the CMS account password: TLS, secure login and the forwarder
    /// list, then disconnect. No mail is offered or changed, so this is safe to
    /// run whenever a credential is entered or rotated.
    /// </summary>
    private void HandleCmsTest(StationContext context)
    {
        if (!context.IsSysop)
        {
            Send(context, "CMSTEST requires sysop privilege. Use PASSWORD first.");
            SendPrompt(context);
            return;
        }

        QspacketConfig config = _config();
        string password = config.CmsPassword.Trim();

        if (password.Length == 0)
        {
            Send(context, "No Winlink password is configured. Set CMSPASSWORD (the account's WebMail password).");
            SendPrompt(context);
            return;
        }

        if (Bbs is null)
        {
            Send(context, "CMSTEST needs the mailbox. Enable the BBS and the Winlink RMS gateway first.");
            SendPrompt(context);
            return;
        }

        string callsign = config.Applications
            .FirstOrDefault(a => a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase))
            ?.Callsign.Trim().ToUpperInvariant() is { Length: > 0 } rmsCall
                ? rmsCall
                : _runtime.Identity.NodeCall;

        Send(context, $"Testing the CMS login as {callsign} at {config.CmsHost}:{config.CmsPort}; no mail is sent.");
        SendPrompt(context);

        _ = CmsTestAsync(context, callsign, password, config);
    }

    private async Task CmsTestAsync(
        StationContext context, string callsign, string password, QspacketConfig config)
    {
        try
        {
            var options = new CmsOptions(callsign, password, config.CmsHost.Trim(), config.CmsPort);
            var client = new CmsClient(options, Bbs!.Store);
            CmsResult result = await client.ProbeAsync().ConfigureAwait(false);

            string answer = result.Success
                ? $"CMS login accepted for {callsign}. " +
                  (result.Forwarders.Count > 0
                      ? $"Forwarders: {string.Join(' ', result.Forwarders)}. "
                      : "No forwarder list was sent. ") +
                  "No mail was exchanged."
                : $"CMS login was not accepted: {result.Failure ?? "the CMS refused the session"}";

            _sessions.SendRaw(context.PortNum, context.Callsign, $"\r{answer}\r");
        }
        catch (Exception ex)
        {
            _sessions.SendRaw(context.PortNum, context.Callsign,
                $"\rCMS login test failed: {ex.Message}\r");
        }
    }

    /// <summary>
    /// Places a Winlink B2F call over ARDOP: the HF counterpart of FWD, but for
    /// a Winlink station rather than an AX.25 BBS peer. Sysop-only, because it
    /// keys a transmitter and occupies the band.
    /// </summary>
    private void HandleHfCall(StationContext context, string[] parts)
    {
        if (!context.IsSysop)
        {
            Send(context, "HFCALL requires sysop privilege. Use PASSWORD first.");
            SendPrompt(context);
            return;
        }

        if (Ardop is null)
        {
            Send(context, "ARDOP is not running on this node. Enable Winlink HF in Setup with a modem connected.");
            SendPrompt(context);
            return;
        }

        if (parts.Length < 2)
        {
            Send(context, "Usage: HFCALL <callsign>");
            SendPrompt(context);
            return;
        }

        string peer = parts[1].ToUpperInvariant();

        Send(context, $"Calling {peer} over ARDOP. It may take a minute to establish the link.");
        SendPrompt(context);

        _ = HfCallAsync(context, peer);
    }

    private async Task HfCallAsync(StationContext context, string peer)
    {
        try
        {
            var result = await Ardop!.PollAsync(peer).ConfigureAwait(false);

            _sessions.SendRaw(context.PortNum, context.Callsign, result.Failure is null
                ? $"\rHF exchange with {peer}: {result.Sent} sent, {result.Received} received\r"
                : $"\rHF exchange with {peer} failed: {result.Failure}\r");
        }
        catch (Exception ex)
        {
            _sessions.SendRaw(context.PortNum, context.Callsign,
                $"\rHF call to {peer} failed: {ex.Message}\r");
        }
        finally
        {
            SendPrompt(context);
        }
    }

    /// <summary>
    /// Adds a forwarding peer. Sysop-only.
    /// </summary>
    private void HandleForwardAdd(StationContext context, string[] parts)
    {
        if (!context.IsSysop) { Send(context, "FWDADD requires sysop privilege. Use PASSWORD first."); SendPrompt(context); return; }
        if (parts.Length < 2) { Send(context, "Usage: FWDADD <callsign> [personal:yes/no]"); SendPrompt(context); return; }
        var config = _config();
        string peer = parts[1].ToUpperInvariant();
        bool personal = parts.Length > 2 && parts[2].Equals("yes", StringComparison.OrdinalIgnoreCase);
        if (config.ForwardPeers.Any(p => string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase)))
        { Send(context, $"{peer} is already a forwarding peer. Use FWDDROP first to change settings."); SendPrompt(context); return; }
        config.ForwardPeers.Add(new Core.Config.ForwardPeerConfig { Callsign = peer, ForwardPersonalMail = personal });
        Send(context, $"Forwarding peer {peer} added (personal mail: {(personal ? "yes" : "no")}).");
        SendPrompt(context);
        Logged?.Invoke(this, new ServerLogEventArgs { Callsign = context.Callsign, PortNum = context.PortNum, Message = $"added forwarding peer {peer}" });
        _ = PersistConfigAsync($"forwarding peer {peer}");
    }

    private void HandleForwardDrop(StationContext context, string[] parts)
    {
        if (!context.IsSysop) { Send(context, "FWDDROP requires sysop privilege. Use PASSWORD first."); SendPrompt(context); return; }
        if (parts.Length < 2) { Send(context, "Usage: FWDDROP <callsign>"); SendPrompt(context); return; }
        var config = _config();
        string peer = parts[1].ToUpperInvariant();
        int removed = config.ForwardPeers.RemoveAll(p => string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase));
        Send(context, removed > 0 ? $"{peer} removed from forwarding list." : $"{peer} was not in the forwarding list.");
        SendPrompt(context);

        if (removed > 0) _ = PersistConfigAsync($"removed forwarding peer {peer}");
    }

    /// <summary>
    /// Writes the configuration after a command that changed it.
    /// <para>
    /// Best effort and reported either way: a sysop who added a peer and saw
    /// "added" must be told if it could not be saved, or the list quietly
    /// disappears at the next restart with no clue why.
    /// </para>
    /// </summary>
    private async Task PersistConfigAsync(string what)
    {
        if (SaveConfig is null) return;

        try
        {
            await SaveConfig().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = "node",
                PortNum = 0,
                Message = $"could not save the configuration after {what}: {ex.Message}",
            });
        }
    }

    private void HandleForwardList(StationContext context)
    {
        var peers = _config().ForwardPeers;
        if (peers.Count == 0) { Send(context, "No forwarding peers are configured."); SendPrompt(context); return; }
        Send(context, "Forwarding peers:");
        Send(context, "Callsign       Personal  Port");
        foreach (var p in peers)
            Send(context, $"{p.Callsign,-14} {(p.ForwardPersonalMail ? "yes" : "no"),-9} {p.PortNum}");
        SendPrompt(context);
    }

    private void HandleForwardAll(StationContext context)
    {
        if (!context.IsSysop) { Send(context, "FWDALL requires sysop privilege. Use PASSWORD first."); SendPrompt(context); return; }
        var peers = _config().ForwardPeers;
        if (peers.Count == 0) { Send(context, "No forwarding peers are configured."); SendPrompt(context); return; }
        Send(context, $"Forwarding to {peers.Count} peer(s)...");
        SendPrompt(context);
        foreach (var p in peers)
        {
            if (!string.IsNullOrWhiteSpace(p.Callsign))
                _ = ForwardAndDeliverAsync(context, p.Callsign.ToUpperInvariant(), p.PortNum);
        }
    }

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

    private void SendHelp(StationContext context)
    {
        Send(context, "Commands:");
        Send(context, "  I            node information");
        Send(context, "  N            list NET/ROM nodes");
        Send(context, "  R            list routes");
        Send(context, "  P            list ports");
        Send(context, "  MH [port]    stations recently heard");
        Send(context, "  L            connected links");
        Send(context, "  U            stations using the node");
        Send(context, "  S            node status");
        Send(context, "  C <call>     connect to another station");

        var apps = _config().Applications;
        if (apps.Count > 0)
            Send(context, "Apps: " + string.Join(", ", apps.OrderBy(a => a.ApplNum).Select(a => a.Alias)));

        Send(context, "  B            connect to the BBS, if one is configured");
        Send(context, "  CHAT         join the chat room, if one is configured");
        Send(context, "  FWD <call>   forward pending mail to a BBS peer");
        Send(context, "  FWDADD/DROP/LIST/FWDALL   forwarding peers");
        Send(context, "  HFCALL <call>   Winlink exchange over ARDOP (HF)");
        Send(context, "  CMSTEST         Test the Winlink CMS login without sending mail");
        Send(context, "  LOOKUP <call> licence class and location");
        Send(context, "  LICCHECK <call> <port>   whether a callsign may use a port");
        Send(context, "  PASSWORD     identify as sysop");
        Send(context, "  ASK <text>   plain-English assistant");
        Send(context, "  CONFIRM      confirm the assistant's action");
        Send(context, "  BYE          disconnect");
        SendPrompt(context);
    }

    // ---------------------------------------------------------------- tables

    private void SendInfo(StationContext context)
    {
        var identity = _runtime.Identity;

        Send(context, $"{identity.NodeCall}" +
                      (identity.NodeAlias.Length > 0 ? $" ({identity.NodeAlias})" : ""));

        if (identity.MapComment.Length > 0) Send(context, identity.MapComment);
        if (identity.Locator.Length > 0) Send(context, $"Locator {identity.Locator}");

        Send(context, $"Ports: {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} up");
        Send(context, $"Nodes: {_runtime.RoutingTable.NodeCount}, routes: {_runtime.RoutingTable.RouteCount}");
        SendPrompt(context);
    }

    private void SendNodes(StationContext context)
    {
        var nodes = _runtime.RoutingTable.Nodes
            .OrderByDescending(n => n.Quality)
            .ThenBy(n => n.Callsign, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (nodes.Count == 0)
        {
            Send(context, "No nodes known.");
            SendPrompt(context);
            return;
        }

        Send(context, "Callsign     Alias    Quality  Routes");
        foreach (var n in nodes.Take(30))
        {
            Send(context, $"{n.Callsign,-12} {Truncate(n.Alias, 7),-8} {n.Quality,-8} {n.Routes.Count}");
        }

        if (nodes.Count > 30)
            Send(context, $"... and {nodes.Count - 30} more.");

        SendPrompt(context);
    }

    private void SendRoutes(StationContext context)
    {
        var routes = _runtime.RoutingTable.AllRoutes
            .OrderByDescending(r => r.Quality)
            .ThenBy(r => r.DestinationCall, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (routes.Count == 0)
        {
            Send(context, "No routes known.");
            SendPrompt(context);
            return;
        }

        Send(context, "Destination  Via          Port  Quality  Age");
        foreach (var r in routes.Take(30))
        {
            Send(context, $"{r.DestinationCall,-12} {r.NeighbourCall,-12} {r.Port,-5} {r.Quality,-8} {r.ObsolescenceCount}");
        }

        if (routes.Count > 30)
            Send(context, $"... and {routes.Count - 30} more.");

        SendPrompt(context);
    }

    private void SendPorts(StationContext context)
    {
        var ports = _runtime.Ports;
        if (ports.Count == 0)
        {
            Send(context, "No ports are configured.");
            SendPrompt(context);
            return;
        }

        Send(context, "#  Name                 State  Quality  Frames RX");
        foreach (var p in ports.OrderBy(p => p.PortNum))
        {
            Send(context, $"{p.PortNum,-2} {Truncate(p.Id, 20),-20} {(p.IsActive ? "UP" : "DOWN"),-6} " +
                          $"{p.Quality,-8} {p.FramesRx}");
        }

        SendPrompt(context);
    }

    private void SendMheard(StationContext context, string? portFilter)
    {
        var entries = _runtime.Mheard.Entries;

        if (portFilter is not null && int.TryParse(portFilter, out int portNum))
            entries = _runtime.Mheard.ForPort(portNum).ToList();

        if (entries.Count == 0)
        {
            Send(context, "Nothing heard yet.");
            SendPrompt(context);
            return;
        }

        Send(context, "Callsign     Port  Heard     Frames  Signal");
        foreach (var m in entries.Take(25))
        {
            // An unmeasured signal shows as a dash, never as a fabricated
            // number. The dash is plain ASCII: AX.25 carries bytes, and a
            // multi-byte character would arrive mangled on a station decoding
            // as ASCII, which is what most packet terminals do.
            string signal = m.SignalLevelDbm is { } dbm ? $"{dbm:F0} dBm" : "-";

            Send(context, $"{m.Call,-12} {m.Port,-5} {m.LastHeard.LocalDateTime:HH:mm:ss}  " +
                          $"{m.FrameCount,-7} {signal}");
        }

        SendPrompt(context);
    }

    private void SendLinks(StationContext context)
    {
        var links = _runtime.Links;
        if (links.Count == 0)
        {
            Send(context, "No links are connected.");
            SendPrompt(context);
            return;
        }

        Send(context, "Remote       Port  State         Outstanding");
        foreach (var l in links)
            Send(context, $"{l.RemoteCall,-12} {l.Port,-5} {l.State,-13} {l.FramesOutstanding}");

        SendPrompt(context);
    }

    private void SendUsers(StationContext context)
    {
        var users = _runtime.Users;
        var console = ConsoleStations();

        if (users.Count == 0 && console.Count == 0)
        {
            Send(context, "No users are connected.");
            SendPrompt(context);
            return;
        }

        Send(context, "Callsign     Port    Mode      Role    Connected");
        foreach (var u in users)
        {
            Send(context, $"{u.Call,-12} {u.Port,-7} {u.Mode,-9} {u.Role,-7} {u.ConnectedAt.LocalDateTime:HH:mm:ss}");
        }

        foreach (var station in console)
        {
            Send(context, $"{station.Callsign,-12} {"telnet",-7} {"console",-9} {"user",-7} " +
                          $"{station.ConnectedAt.LocalDateTime:HH:mm:ss}");
        }

        SendPrompt(context);
    }

    private void SendStatus(StationContext context)
    {
        var stats = _runtime.Stats;

        Send(context, $"Uptime    : {FormatUptime(stats.Uptime)}");
        Send(context, $"Ports     : {_runtime.Ports.Count(p => p.IsActive)} of {_runtime.Ports.Count} up");
        Send(context, $"Users     : {_runtime.Users.Count + ConsoleStations().Count}");
        Send(context, $"Links     : {_runtime.Links.Count}");
        Send(context, $"Frames TX : {stats.TotalFramesTx}");
        Send(context, $"Frames RX : {stats.TotalFramesRx}");
        SendPrompt(context);
    }

    // ------------------------------------------------------------- connect on

    private void HandleConnect(StationContext context, string[] parts)
    {
        if (parts.Length < 2)
        {
            Send(context, "Usage: C <callsign>");
            SendPrompt(context);
            return;
        }

        string target = parts[1].ToUpperInvariant();

        if (NetRom is null)
        {
            Send(context, "NET/ROM is not running on this node.");
            SendPrompt(context);
            return;
        }

        if (context.Mode != StationMode.Node)
        {
            Send(context, "You are already connected elsewhere.");
            SendPrompt(context);
            return;
        }

        // Transition to connecting immediately so the station can type BYE
        // to cancel. The actual connect runs in the background.
        context.Mode = StationMode.Connecting;
        context.ConnectCts = new CancellationTokenSource();
        Send(context, $"Connecting to {target}...");
        SendPrompt(context);

        _ = ConnectAndBridgeAsync(context, target);
    }

    private async Task ConnectAndBridgeAsync(StationContext context, string target)
    {
        if (NetRom is null) return;

        try
        {
            var circuit = await NetRom
                .ConnectAsync(target, context.Callsign, context.ConnectCts?.Token ?? CancellationToken.None)
                .ConfigureAwait(false);

            // The station may have cancelled (typed BYE) while we connected.
            if (context.Mode != StationMode.Connecting)
            {
                circuit.Disconnect();
                return;
            }

            BridgeCircuit(context, circuit, target);
        }
        catch (OperationCanceledException)
        {
            // Cancelled by the station via BYE or timeout — nothing to report.
            if (context.Mode == StationMode.Connecting)
            {
                context.Mode = StationMode.Node;
                Send(context, "Connect cancelled.");
                SendPrompt(context);
            }
        }
        catch (Exception ex)
        {
            if (context.Mode != StationMode.Connecting) return;

            context.Mode = StationMode.Node;
            context.ConnectCts?.Dispose();
            context.ConnectCts = null;

            string msg = ex switch
            {
                InvalidOperationException io => io.Message,
                IOException ioe => ioe.Message,
                _ => ex.Message,
            };

            Send(context, $"Connect failed: {msg}");
            SendPrompt(context);
        }
    }

    private void BridgeCircuit(StationContext context, NetRomCircuit circuit, string target)
    {
        context.Mode = StationMode.Connected;
        context.ConnectedCircuit = circuit;
        context.ConnectCts?.Dispose();
        context.ConnectCts = null;

        // Pipe received data from the circuit back to the station.
        Action<ReadOnlyMemory<byte>> onData = null!;
        onData = data =>
        {
            if (context.Mode != StationMode.Connected) return;
            string text = System.Text.Encoding.ASCII.GetString(data.Span);
            _sessions.SendRaw(context.PortNum, context.Callsign, text);
        };
        circuit.DataReceived += onData;

        // Tear down cleanly when the circuit closes.
        Action<NetRomCircuitCloseReason> onClose = null!;
        onClose = reason =>
        {
            circuit.DataReceived -= onData;
            lock (_gate)
            {
                context.Mode = StationMode.Node;
                context.ConnectedCircuit = null;
                _circuitSessions.Remove((context.PortNum, context.Callsign));
            }
            _sessions.SendRaw(context.PortNum, context.Callsign, $"\rCircuit to {target} closed: {reason}.\r");
            Send(context, $"{_runtime.Identity.NodeCall} out.");
            SendPrompt(context);
        };
        circuit.Closed += onClose;

        lock (_gate)
            _circuitSessions[(context.PortNum, context.Callsign)] = (circuit, onClose);

        // Tell the station it is through.
        _sessions.SendRaw(context.PortNum, context.Callsign,
            $"\rConnected to {target}. Type BYE to return to {_runtime.Identity.NodeCall}.\r\r");
    }

    /// <summary>
    /// Initiates FBB B2F forwarding to another BBS. The station must have
    /// sysop privilege, because forwarding sends data over the air and
    /// exchanges MIDs with a peer: letting any random connect do this would
    /// be a security hole and an administrative mess.
    /// </summary>
    private void HandleForward(StationContext context, string[] parts)
    {
        if (!context.IsSysop)
        {
            Send(context, "FWD requires sysop privilege. Use PASSWORD first.");
            SendPrompt(context);
            return;
        }

        if (BbsForwarding is null)
        {
            Send(context, "No BBS is configured, so there is nothing to forward.");
            SendPrompt(context);
            return;
        }

        if (parts.Length < 2)
        {
            Send(context, "Usage: FWD <peer-callsign> [<port-number>]");
            SendPrompt(context);
            return;
        }

        string peer = parts[1].ToUpperInvariant();
        int portNum = parts.Length > 2 && int.TryParse(parts[2], out int pn) ? pn : 0;

        // Find the first port that has an active session listener.
        if (portNum <= 0)
        {
            var active = _runtime.Ports
                .Where(p => p.IsActive && p.Quality > 0)
                .OrderBy(p => p.PortNum)
                .FirstOrDefault();

            if (active is null)
            {
                Send(context, "No active port with NET/ROM quality is available for forwarding.");
                SendPrompt(context);
                return;
            }

            portNum = active.PortNum;
        }

        Send(context, $"Forwarding to {peer} on port {portNum}...");
        SendPrompt(context);

        _ = ForwardAndDeliverAsync(context, peer, portNum);
    }

    private async Task ForwardAndDeliverAsync(StationContext context, string peer, int portNum)
    {
        if (BbsForwarding is null) return;

        try
        {
            // Connect to the peer via AX.25.
            var session = await _sessions
                .ConnectAsync(portNum, peer, CancellationToken.None)
                .ConfigureAwait(false);

            var exchange = new BbsForwardingExchange(
                BbsForwarding, peer, portNum, session, _sessions, msg =>
                {
                    _sessions.SendRaw(context.PortNum, context.Callsign, msg);
                });

            var result = await exchange.StartAsync().ConfigureAwait(false);

            // Clean up the outbound session.
            _sessions.Disconnect(portNum, peer, "Forwarding complete");

            if (result.Failure is not null)
            {
                _sessions.SendRaw(context.PortNum, context.Callsign,
                    $"\rForward to {peer}: FAILED - {result.Failure}\r");
            }
            else
            {
                _sessions.SendRaw(context.PortNum, context.Callsign,
                    $"\rForward to {peer}: sent {result.Sent}, received {result.Received}\r");
            }

            SendPrompt(context);
        }
        catch (Exception ex)
        {
            _sessions.SendRaw(context.PortNum, context.Callsign,
                $"\rForward to {peer} failed: {ex.Message}\r");
            SendPrompt(context);
        }
    }

    /// <summary>
    /// Enters the BBS, if one is running. The station's mode changes so that
    /// subsequent lines are BBS commands rather than node commands, which is
    /// what an operator expects: <c>B</c> takes you into the mailbox.
    /// </summary>
    private void HandleBbs(StationContext context)
    {
        var bbs = _config().Applications.FirstOrDefault(a =>
            a.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase));

        if (bbs is null)
        {
            Send(context, "No BBS is configured on this node.");
            SendPrompt(context);
            return;
        }

        if (Bbs is null)
        {
            Send(context, $"The BBS ({bbs.Callsign}) is configured but is not running.");
            SendPrompt(context);
            return;
        }

        EnterBbs(context, bbs);
    }

    /// <summary>
    /// Puts a station into the mailbox, whether it typed <c>B</c> or dialled the
    /// BBS callsign.
    /// </summary>
    private void EnterBbs(StationContext context, ApplicationConfig bbs)
    {
        context.Mode = StationMode.Bbs;

        var user = new UserSession
        {
            Call = context.Callsign,
            Port = context.PortNum,
            PortId = context.PortId,
            Mode = "BBS",

            // The node password already decided whether this station is a sysop.
            // Without this the mailbox could never offer KH, KL or LL, however
            // many times the sysop signed in at the node prompt.
            Role = context.IsSysop ? UserRole.Sysop : UserRole.User,
        };

        foreach (var line in Bbs!.Enter(user))
            Send(context, line);

        SendPrompt(context);
    }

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
    private void HandleChat(StationContext context)
    {
        var application = _config().Applications.FirstOrDefault(a => IsChat(a));

        if (application is null)
        {
            Send(context, "No chat room is configured on this node.");
            SendPrompt(context);
            return;
        }

        if (Chat is null)
        {
            Send(context,
                $"{application.Alias} ({application.Callsign}) is configured, but nothing is running " +
                "behind it yet.");
            SendPrompt(context);
            return;
        }

        HandleChat(context, application);
    }

    private void HandleChat(StationContext context, ApplicationConfig application)
    {
        if (Chat is null)
        {
            Send(context,
                $"{application.Alias} ({application.Callsign}) is configured, but nothing is running " +
                "behind it yet.");
            SendPrompt(context);
            return;
        }

        EnterChat(context, application);
    }

    private void EnterChat(StationContext context, ApplicationConfig application)
    {
        var join = Chat!.Join(context.Callsign, context.PortNum, context.PortId, context.IsSysop);

        if (!join.Entered)
        {
            Send(context, join.Refusal);
            SendPrompt(context);
            return;
        }

        context.Mode = StationMode.Chat;

        foreach (var line in join.Lines) Send(context, line);
        FlushChat(context);

        // The room is told who arrived, from which port, so a station joined
        // over a backbone link is visible as such rather than as a mystery call.
        foreach (var other in join.Others)
            SendToChatter(other, $"*** {context.Callsign} joined from {context.PortId}");

        Logged?.Invoke(this, new ServerLogEventArgs
        {
            Callsign = context.Callsign,
            PortNum = context.PortNum,
            Message = $"entered the chat room ({application.Callsign})",
        });
    }

    /// <summary>Handles one line typed inside the chat room.</summary>
    private void HandleChatCommand(StationContext context, string line)
    {
        if (Chat is null)
        {
            context.Mode = StationMode.Node;
            Send(context, "The chat room has stopped.");
            SendPrompt(context);
            return;
        }

        string trimmed = line.Trim();
        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;

        string command = parts[0].ToUpperInvariant();
        string rest = trimmed.Length > parts[0].Length
            ? trimmed[parts[0].Length..].Trim()
            : "";

        switch (command)
        {
            case "B" or "BYE" or "Q" or "QUIT" or "EXIT":
                LeaveChat(context);
                return;

            case "N" or "NAMES" or "U" or "USERS" or "WHO":
                Send(context, $"Chat room {Chat.Callsign} ({Chat.Alias})");
                if (Chat.Topic.Length > 0) Send(context, $"Topic: {Chat.Topic}");
                foreach (var member in Chat.Members)
                    Send(context, $"  {member.Callsign,-12} {member.PortId}" +
                                  (member.IsSysop ? "  (sysop)" : ""));

                FlushChat(context);
                return;

            case "T" or "TOPIC":
                if (rest.Length == 0)
                {
                    Send(context, Chat.Topic.Length > 0 ? $"Topic: {Chat.Topic}" : "No topic is set.");
                    FlushChat(context);
                    return;
                }

                if (!context.IsSysop)
                {
                    Send(context, "Only the sysop can set the topic.");
                    FlushChat(context);
                    return;
                }

                Chat.SetTopic(rest);
                BroadcastToChatters($"*** {context.Callsign} set the topic: {rest}");
                return;

            case "M" or "MSG" or "PRIV":
            {
                if (parts.Length < 3)
                {
                    Send(context, "Usage: M <callsign> <text>");
                    FlushChat(context);
                    return;
                }

                string to = parts[1].ToUpperInvariant();
                string body = rest.Length > parts[1].Length
                    ? rest[parts[1].Length..].Trim()
                    : "";

                var said = Chat.Private(context.Callsign, to, body);

                if (!said.Said)
                {
                    Send(context, said.Refusal);
                    FlushChat(context);
                    return;
                }

                foreach (var member in said.Recipients)
                    SendToChatter(member, said.Line!.Format());

                return;
            }

            case "L" or "LAST":
                foreach (var recent in Chat.Recent(10)) Send(context, recent.Format());
                Send(context, "(end of the last lines)");
                FlushChat(context);
                return;

            case "H" or "?" or "HELP":
                foreach (var helpLine in ChatHelp()) Send(context, helpLine);
                FlushChat(context);
                return;

            default:
            {
                var said = Chat.Say(context.Callsign, trimmed);

                if (!said.Said)
                {
                    if (said.Refusal.Length > 0)
                    {
                        Send(context, said.Refusal);
                        FlushChat(context);
                    }

                    return;
                }

                foreach (var member in said.Recipients)
                    SendToChatter(member, said.Line!.Format());

                return;
            }
        }
    }

    private void LeaveChat(StationContext context)
    {
        context.Mode = StationMode.Node;
        AnnounceChatLeft(context.Callsign);

        Send(context, $"{_runtime.Identity.NodeCall} chat out.");
        SendPrompt(context);
    }

    /// <summary>
    /// Takes a station out of the room and tells the others. Called both when a
    /// station types B and when its session closes, because a dropped link
    /// should not leave the room talking to someone who is no longer there.
    /// </summary>
    private void AnnounceChatLeft(string callsign)
    {
        var left = Chat?.Leave(callsign);
        if (left?.Notice is null) return;

        foreach (var other in left.Others)
            SendToChatter(other, left.Notice.Format());
    }

    private void BroadcastToChatters(string line)
    {
        if (Chat is null) return;

        foreach (var member in Chat.Members) SendToChatter(member, line);
    }

    private void SendToChatter(ChatService.Member member, string line)
    {
        // An inbound circuit has no AX.25 session of its own, so the station's
        // context decides how the line leaves.
        var context = FindContext(member.Callsign);

        if (context is not null)
        {
            WriteTo(context, line + "\r");
            return;
        }

        _sessions.SendRaw(member.PortNum, member.Callsign, line + "\r");
    }

    /// <summary>
    /// Callers at the telnet console. They are not AX.25 sessions, so nothing in
    /// NodeRuntime lists them: a station table that ignored them would say
    /// nobody is here while somebody is sitting at the prompt.
    /// </summary>
    private List<StationContext> ConsoleStations()
    {
        lock (_gate) return _stations.Values.Where(station => station.TextSink is not null).ToList();
    }

    private StationContext? FindContext(string callsign)
    {
        lock (_gate)
        {
            return _stations.Values.FirstOrDefault(context =>
                context.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase));
        }
    }

    /// <summary>
    /// Flushes the room's replies at once. Chat has no prompt to mark the end
    /// of a reply, and a station waiting to type should not be made to wait for
    /// a prompt that is never coming.
    /// </summary>
    private void FlushChat(StationContext context)
    {
        string payload;

        lock (_gate)
        {
            payload = _pending.TryGetValue(context.Callsign, out var buffer)
                ? buffer.ToString()
                : "";

            buffer?.Clear();
        }

        if (payload.Length > 0) WriteTo(context, payload);
    }

    private static IEnumerable<string> ChatHelp()
    {
        yield return "Type a line to send it to everyone in the room.";
        yield return "  N              who is here";
        yield return "  L              the last ten lines";
        yield return "  T              the topic (sysop: T <text> sets it)";
        yield return "  M <call> <text>  private message";
        yield return "  B              leave the room";
    }

    /// <summary>Handles one command from a station inside the BBS.</summary>
    private void HandleBbsCommand(StationContext context, string line)
    {
        if (Bbs is null)
        {
            context.Mode = StationMode.Node;
            Send(context, "The BBS has stopped.");
            SendPrompt(context);
            return;
        }

        var user = new UserSession
        {
            Call = context.Callsign,
            Port = context.PortNum,
            PortId = context.PortId,
            Mode = "BBS",

            // The node password already decided whether this station is a sysop.
            // Without this the mailbox could never offer KH, KL or LL, however
            // many times the sysop signed in at the node prompt.
            Role = context.IsSysop ? UserRole.Sysop : UserRole.User,
        };

        var reply = Bbs.Handle(line, user);

        foreach (var l in reply.Lines)
            Send(context, l);

        // A send command starts the composer: the next lines are the body.
        if (reply.Compose is not null)
        {
            context.Mode = StationMode.BbsComposing;
            context.Composer = reply.Compose;
            context.ComposerLines.Clear();

            if (reply.Compose.Subject.Length == 0)
            {
                Send(context, "Enter a subject line, then the message text.");
                Send(context, "End the message with a single dot on its own line.");
            }
            else
            {
                Send(context, $"Subject: {reply.Compose.Subject}");
                Send(context, "Enter the message text. End with a single dot on its own line.");
            }

            SendPrompt(context);
            return;
        }

        if (reply.Leave)
        {
            context.Mode = StationMode.Node;
            SendPrompt(context);
            return;
        }

        SendPrompt(context);
    }

    /// <summary>
    /// Collects a message body line by line. The first line is the subject when
    /// the send command did not carry one; a line containing only a dot ends the
    /// message.
    /// </summary>
    private void HandleComposing(StationContext context, string line)
    {
        if (context.Composer is null)
        {
            // Should not happen, but recovering is better than wedging the
            // station in a mode it cannot leave.
            context.Mode = StationMode.Bbs;
            Send(context, "No message was being composed.");
            SendPrompt(context);
            return;
        }

        // A single dot on its own line ends the message.
        if (line.Trim() == ".")
        {
            FinishComposing(context);
            return;
        }

        context.ComposerLines.Add(line);
        SendPrompt(context);
    }

    /// <summary>
    /// Stores the composed message and returns the station to the BBS prompt.
    /// </summary>
    private void FinishComposing(StationContext context)
    {
        if (Bbs is null || context.Composer is null)
        {
            context.Mode = StationMode.Bbs;
            SendPrompt(context);
            return;
        }

        var composer = context.Composer;
        var lines = context.ComposerLines;
        context.Composer = null;
        context.ComposerLines = [];
        context.Mode = StationMode.Bbs;

        // When the send command carried no subject, the first body line is it.
        string subject = composer.Subject;
        string body;

        if (subject.Length == 0 && lines.Count > 0)
        {
            subject = lines[0];
            body = string.Join("\r", lines.Skip(1));
        }
        else
        {
            body = string.Join("\r", lines);
        }

        try
        {
            var (result, _) = Bbs
                .CompleteMessageAsync(composer, context.Callsign, subject, body)
                .GetAwaiter().GetResult();

            foreach (var l in result)
                Send(context, l);
        }
        catch (Exception ex)
        {
            Send(context, $"The message could not be stored: {ex.Message}");
        }

        SendPrompt(context);
    }

    // ------------------------------------------------------------ privilege

    private void BeginPassword(StationContext context)
    {
        if (_passwords.IsLocked(context.Callsign, DateTimeOffset.UtcNow, out TimeSpan lockedFor))
        {
            Send(context, LockedMessage(lockedFor));
            SendPrompt(context);
            return;
        }

        if (_config().SysopPassword.Length == 0)
        {
            Send(context, "No sysop password is set on this node.");
            SendPrompt(context);
            return;
        }

        context.Mode = StationMode.AwaitingPassword;

        // The prompt is sent here too, because the station needs to know the
        // node has finished speaking and is waiting for input. Without it a
        // client has no signal that it may send the password.
        Send(context, "Password:");
        SendPrompt(context);
    }

    private void HandlePassword(StationContext context, string supplied)
    {
        context.Mode = StationMode.Node;

        // The lock is checked before the secret is compared: while a callsign is
        // locked, even the right password must not open the door.
        if (_passwords.IsLocked(context.Callsign, DateTimeOffset.UtcNow, out TimeSpan lockedFor))
        {
            Send(context, LockedMessage(lockedFor));
            SendPrompt(context);
            return;
        }

        string expected = _config().SysopPassword;

        if (expected.Length > 0 && supplied == expected)
        {
            context.IsSysop = true;
            _passwords.RecordSuccess(context.Callsign);
            _runtime.GrantSysop(context.PortNum, context.Callsign);

            Send(context, "You are now recognised as sysop.");
            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = context.Callsign,
                PortNum = context.PortNum,
                Message = "authenticated as sysop",
            });
        }
        else
        {
            context.IsSysop = false;

            _passwords.RecordFailure(context.Callsign, DateTimeOffset.UtcNow);

            Send(context, "Incorrect password.");

            if (_passwords.IsLocked(context.Callsign, DateTimeOffset.UtcNow, out TimeSpan justLockedFor))
                Send(context, LockedMessage(justLockedFor));

            Logged?.Invoke(this, new ServerLogEventArgs
            {
                Callsign = context.Callsign,
                PortNum = context.PortNum,
                Message = "failed sysop authentication",
            });
        }

        SendPrompt(context);
    }

    /// <summary>
    /// Says how long a locked callsign must wait, in whole minutes so the answer
    /// does not change between one line and the next.
    /// </summary>
    private static string LockedMessage(TimeSpan lockedFor) =>
        "Too many wrong passwords. Sysop sign-in is locked for this callsign. " +
        $"Try again in {Math.Max(1, Math.Ceiling(lockedFor.TotalMinutes)):0} minute(s).";

    private void SendSysopStatus(StationContext context)
    {
        Send(context, context.IsSysop
            ? "You are recognised as sysop."
            : "You are an ordinary user. Send PASSWORD to identify as sysop.");

        SendPrompt(context);
    }

    // --------------------------------------------------------------- LLM

    private void HandleAsk(StationContext context, string line)
    {
        if (Llm is null)
        {
            Send(context, "The LLM assistant is not configured or enabled.");
            SendPrompt(context);
            return;
        }

        string request = line.AsSpan(3).Trim().ToString();
        if (request.Length == 0)
        {
            Send(context, "What would you like to ask? Example: ASK show me the ports");
            SendPrompt(context);
            return;
        }

        if (request.Equals("help", StringComparison.OrdinalIgnoreCase))
        {
            Send(context, "I am the plain-English assistant. Say things like:");
            Send(context, "  ASK show me the ports");
            Send(context, "  ASK who is connected?");
            Send(context, "  ASK look up W4RSW");
            Send(context, "  ASK what can you do");
            Send(context, "Or use the node commands directly (I, N, R, P, MH, L, U, S, C, B, BYE).");
            SendPrompt(context);
            return;
        }

        if (request.Equals("clear", StringComparison.OrdinalIgnoreCase) ||
            request.Equals("reset", StringComparison.OrdinalIgnoreCase) ||
            request.Equals("new", StringComparison.OrdinalIgnoreCase))
        {
            Llm.ClearHistory(context.Callsign);
            Send(context, "Assistant conversation and pending confirmation cleared.");
            SendPrompt(context);
            return;
        }

        // Acknowledge immediately so the station knows we heard.
        Send(context, "Thinking...");
        SendPrompt(context);

        // Run the LLM request in the background and deliver the result
        // asynchronously.
        _ = AskAndDeliverAsync(context, request);
    }

    private async Task AskAndDeliverAsync(StationContext context, string request)
    {
        if (Llm is null) return;

        try
        {
            var result = await Llm
                .ProcessAsync(request, stationId: context.Callsign)
                .ConfigureAwait(false);

            if (context.Mode != StationMode.Node) return;

            if (result.RequiresConfirmation)
            {
                // Pending is stored in LlmCommandService per station.
                Send(context, result.Explanation);
                Send(context, $"Command to execute: {result.Command}");
                Send(context, "Type CONFIRM to proceed.");
                SendPrompt(context);
                return;
            }

            if (result.IsDirectAnswer)
            {
                Send(context, result.Explanation);
                SendProminentHint(context);
                SendPrompt(context);
                return;
            }

            Send(context, result.Explanation);
            if (result.CommandResult is not null)
            {
                foreach (var l in result.CommandResult.TrimEnd().Split('\n'))
                    Send(context, l.TrimEnd('\r'));
            }
            SendProminentHint(context);
            SendPrompt(context);
        }
        catch (Exception ex)
        {
            if (context.Mode != StationMode.Node) return;
            Send(context, $"Assistant error: {ex.Message}");
            SendPrompt(context);
        }
    }

    /// <summary>
    /// Proactively suggests a relevant next step after an assistant reply,
    /// so an RF station operator gets a guided experience without extra
    /// transmissions. Kept to one line per reply to save air time.
    /// </summary>
    private void SendProminentHint(StationContext context)
    {
        int userCount = _runtime.Users.Count;
        if (userCount == 0)
        {
            Send(context, "Tip: ASK show me the ports to see what radio ports are up.");
        }
        else
        {
            Send(context, "Tip: ASK who is connected to see the stations on this node.");
        }
    }

    private void HandleConfirm(StationContext context)
    {
        if (Llm is null)
        {
            Send(context, "Assistant is not available.");
            SendPrompt(context);
            return;
        }

        var pending = Llm.ConsumePending(context.Callsign);
        if (pending is null)
        {
            Send(context, "Nothing to confirm.");
            SendPrompt(context);
            return;
        }

        try
        {
            // Execute in the originating RF session, through the same handlers
            // and privilege checks as a directly entered node command. Never
            // interpret multiple lines or recursively invoke the assistant.
            string command = pending.Command.Trim();
            if (command.Length == 0 || command.Any(char.IsControl) || command.Contains(';'))
            {
                Send(context, "Invalid assistant command; nothing was executed.");
                SendPrompt(context);
                return;
            }

            var parts = command.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string verb = parts[0].ToUpperInvariant();
            if (verb is "ASK" or "CONFIRM")
            {
                Send(context, "Assistant commands cannot invoke ASK or CONFIRM.");
                SendPrompt(context);
                return;
            }
            if (verb is "PASSWORD" or "PASS" && parts.Length != 1)
            {
                // An LLM must never supply credentials or grant privileges.
                Send(context, "Enter PASSWORD directly, then enter the password at the prompt.");
                SendPrompt(context);
                return;
            }

            HandleLine(context, command);
        }
        catch (Exception ex)
        {
            Send(context, $"Command failed: {ex.Message}");
            SendPrompt(context);
        }
    }

    // ---------------------------------------------------------- licence info

    private void SendLicenseStatus(StationContext context)
    {
        var config = _config();
        Send(context, $"Callsign database mode: {config.CallsignDbMode}");
        SendPrompt(context);
    }

    /// <summary>
    /// Looks a callsign up. Available to any user, because knowing whether a
    /// station is licensed is useful to everyone on the band, and it is public
    /// record besides.
    /// </summary>
    private void HandleLookup(StationContext context, string[] parts)
    {
        if (parts.Length < 2)
        {
            Send(context, "Usage: LOOKUP <callsign>");
            SendPrompt(context);
            return;
        }

        if (LicenseLookup is null)
        {
            Send(context, "No licence database is available on this node.");
            SendPrompt(context);
            return;
        }

        string call = LicenseDatabase.Bare(parts[1]);
        var result = LicenseLookup(call);

        if (result is null || !result.Found)
        {
            Send(context, $"{call}: no licence record found.");
            SendPrompt(context);
            return;
        }

        var record = result.Record!;
        string location = LicenseDisplay.FormatLocation(record.City, record.State);

        Send(context, $"{record.Callsign}: {record.Class.ToDisplayName()} ({record.Status.ToDisplayName()})");
        if (location.Length > 0) Send(context, $"Location: {location}");
        if (record.IsClub && record.TrusteeCallsign is { Length: > 0 } trustee)
            Send(context, $"Club station, trustee {trustee}");

        SendPrompt(context);
    }

    /// <summary>
    /// Checks whether a callsign would be allowed on a port. Sysop-only,
    /// because the answer exposes the node's access policy.
    /// </summary>
    private void HandleLicenseCheck(StationContext context, string[] parts)
    {
        if (!context.IsSysop)
        {
            Send(context, "That command requires sysop privilege.");
            SendPrompt(context);
            return;
        }

        if (parts.Length < 3 || !int.TryParse(parts[2], out int portNum))
        {
            Send(context, "Usage: LICCHECK <callsign> <port>");
            SendPrompt(context);
            return;
        }

        var port = _config().FindPort(portNum);
        if (port is null)
        {
            Send(context, $"No port {portNum} is configured.");
            SendPrompt(context);
            return;
        }

        if (AccessCheck is null)
        {
            Send(context, "No licence database is loaded, so no check can be made.");
            SendPrompt(context);
            return;
        }

        var decision = AccessCheck(LicenseDatabase.Bare(parts[1]), port);
        Send(context, $"{(decision.IsAllowed ? "ALLOW" : "DENY")}: {decision.Reason}");
        SendPrompt(context);
    }

    /// <summary>
    /// Supplied by the host so the server can answer licence questions without
    /// holding a database itself.
    /// </summary>
    public Func<string, LicenseLookupResult?>? LicenseLookup { get; set; }

    /// <summary>Supplied by the host for the sysop-only access check.</summary>
    public Func<string, PortConfig, AccessDecision>? AccessCheck { get; set; }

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
                context.Mode = StationMode.Node;
                context.ConnectedCircuit = null;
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

