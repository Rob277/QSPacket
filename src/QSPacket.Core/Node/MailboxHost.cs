using System.Net;
using System.Net.Sockets;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;

namespace QSPacket.Core.Node;

/// <summary>
/// Runs the mailbox and the Winlink gateway for the node: the message store,
/// the user list, the BBS, forwarding, the RMS service, the CMS relay and the
/// RMS telnet port.
/// <para>
/// This used to sit in the window's view model. Keeping it here means a headless
/// node serves the same mailbox, and the window only reports what this object
/// says. Nothing is invented: a node with no BBS says so, and a store that
/// cannot be read is reported as failed instead of looking empty.
/// </para>
/// </summary>
public sealed class MailboxHost : IAsyncDisposable
{
    private readonly Func<QspacketConfig> _config;
    private readonly MailboxHostOptions _options;

    private CmsRelay? _relay;
    private RmsTelnetListener? _telnet;
    private RmsService? _rms;

    public MailboxHost(Func<QspacketConfig> config, MailboxHostOptions options)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _options = options ?? throw new ArgumentNullException(nameof(options));
    }

    /// <summary>The message store, or null when the mailbox is not running.</summary>
    public BbsStore? Store { get; private set; }

    /// <summary>The user list, read from beside the messages.</summary>
    public BbsUserStore? Users { get; private set; }

    /// <summary>The BBS, or null when no BBS application is configured.</summary>
    public BbsService? Bbs { get; private set; }

    /// <summary>The forwarding service the FWD command and the scheduler use.</summary>
    public BbsForwardingService? Forwarding { get; private set; }

    /// <summary>The packet gateway, or null when it is off or not configured.</summary>
    public RmsService? Rms => _rms;

    /// <summary>How many messages the mailbox holds.</summary>
    public int MessageCount => Store?.Count ?? 0;

    /// <summary>One line saying what the mailbox is doing, for the window.</summary>
    public string State { get; private set; } = "No BBS is configured.";

    /// <summary>A short state word for the application box.</summary>
    public string Status { get; private set; } = "not configured";

    /// <summary>Something the operator should see.</summary>
    public event EventHandler<NodeHostLogEventArgs>? Logged;

    /// <summary>
    /// Builds and starts the mailbox, then hands it to the command server so a
    /// station connecting now finds a working BBS. A reload starts afresh, so
    /// any socket and relay from a previous run is stopped first.
    /// </summary>
    public async Task StartAsync(NodeCommandServer? commands, HfGatewayHost? hfGateway = null)
    {
        await StopServicesAsync().ConfigureAwait(false);

        QspacketConfig config = _config();

        var bbsApplication = config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase));

        var rmsApplication = config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase));

        if (bbsApplication is null && rmsApplication is null)
        {
            SetState("not configured", "No BBS is configured.");
            Clear(commands);
            return;
        }

        string storePath = Path.Combine(_options.DataDirectory, "bbs-messages.json");

        // The store belongs to the mailbox, not to the BBS command: a node that
        // runs only the gateway still needs somewhere to hold what it accepts.
        string storeCall = (bbsApplication ?? rmsApplication)!.Callsign.Trim().ToUpperInvariant();

        try
        {
            var store = new BbsStore(storePath, storeCall);
            await store.LoadAsync().ConfigureAwait(false);

            // The user list sits beside the messages: name, QTH, ZIP and the
            // home BBS a caller's mail is routed through.
            var users = new BbsUserStore(Path.Combine(_options.DataDirectory, "bbs-users.json"));
            await users.LoadAsync().ConfigureAwait(false);

            // A list that could not be read is a fault the sysop must see: the
            // profiles are not missing, they are unreadable, and the next save
            // writes a new file beside the copy that was kept.
            if (users.LoadError is { } userListFault)
                Log(DiagnosticSeverity.Warning, userListFault);

            // The configured partners, read afresh: a peer added while the node
            // runs must be seen by routing and by the listings alike.
            Func<IReadOnlyList<string>> neighbours =
                () => [.. _config().ForwardPeers.Select(peer => peer.Callsign)];

            Store = store;
            Users = users;

            if (bbsApplication is not null)
            {
                Bbs = new BbsService(
                    store, bbsApplication.Callsign, bbsApplication.Alias,
                    users: users, neighbours: neighbours);

                // The command server's FWD command uses this. Per-peer route
                // policy comes from the config.
                Forwarding = new BbsForwardingService(
                    store,
                    bbsApplication.Callsign,
                    (message, peer) =>
                    {
                        var entry = _config().ForwardPeers.FirstOrDefault(p =>
                            string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase));
                        if (entry is null) return message.Type == Packet.Fbb.B2MessageType.Bulletin;
                        if (entry.ForwardPersonalMail) return true;
                        return message.Type == Packet.Fbb.B2MessageType.Bulletin;
                    },
                    users,
                    neighbours);

                SetState("running",
                    $"{bbsApplication.Callsign} ({bbsApplication.Alias}), {store.Count} message(s)");
                Log(DiagnosticSeverity.Info,
                    $"BBS started: {bbsApplication.Callsign} ({bbsApplication.Alias}), " +
                    $"{store.Count} message(s) held");
            }
            else
            {
                Bbs = null;
                Forwarding = null;
                SetState("not configured",
                    "No BBS is configured; the mailbox is held for the RMS gateway.");
            }

            if (commands is not null)
            {
                commands.Bbs = Bbs;
                commands.BbsForwarding = Forwarding;
            }

            await StartRmsGatewayAsync(config, rmsApplication, commands, hfGateway).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException
                                   and not AccessViolationException)
        {
            // A corrupt message store must not stop the node: the radio part
            // still works, and the sysop needs to be told what is wrong.
            // The modem and soundcard are released with the mailbox, so they
            // are not held by a mailbox that never started. This includes a
            // failure inside the HF gateway start, which the gateway has
            // already reported; the mailbox failure is reported once here.
            if (hfGateway is not null)
            {
                try { await hfGateway.StopAsync(commands).ConfigureAwait(false); }
                catch { /* the store fault is the one to report */ }
            }

            Bbs = null;
            Forwarding = null;
            Store = null;
            Clear(commands);
            SetState("failed", "The mailbox failed to start.");
            Log(DiagnosticSeverity.Error, $"The message store could not start: {ex.Message}");
        }
    }

    /// <summary>
    /// Starts the Winlink gateway when the RMS slot exists and the switch is on.
    /// No key is consulted: packet peer-to-peer needs none, and the access key
    /// only ever belongs to the CMS link.
    /// </summary>
    private async Task StartRmsGatewayAsync(
        QspacketConfig config, ApplicationConfig? rmsApplication, NodeCommandServer? commands, HfGatewayHost? hfGateway)
    {
        if (rmsApplication is null)
        {
            ClearRms(commands);
            return;
        }

        if (!config.WinlinkRmsEnabled)
        {
            // The switch is the gateway's on/off, for both the radio and the
            // telnet port. With it off, dialling the callsign gets the page
            // that says exactly that.
            ClearRms(commands);
            Log(DiagnosticSeverity.Info, "RMS gateway is switched off in Setup > Network.");
            return;
        }

        if (Store is null)
        {
            ClearRms(commands);
            return;
        }

        string rmsCall = rmsApplication.Callsign.Trim().ToUpperInvariant();

        _rms = new RmsService(
            Store,
            rmsCall,
            () => RmsSetup.Status(
                rmsCall, enabled: true,
                config.CmsPassword.Length > 0, p2pReady: true,
                cmsReady: config.CmsPollMinutes > 0 && config.CmsPassword.Length > 0),
            message => Log(DiagnosticSeverity.Info, message));

        if (commands is not null) commands.Rms = _rms;

        string cmsState = config.CmsPollMinutes <= 0
            ? "CMS relay off (CMSPOLL=0)"
            : config.CmsPassword.Length > 0
                ? $"CMS relay on, every {config.CmsPollMinutes} minute(s)"
                : "CMS relay configured, but CMSPASSWORD is empty";

        Log(DiagnosticSeverity.Info,
            $"RMS gateway: packet B2F on {rmsCall} (no key needed), attachments allowed; {cmsState}");

        // Safe mode keeps every service that reaches the network off, so a
        // fault that took the last run down is not repeated before the sysop
        // has seen it. The radio gateway above is untouched.
        if (!InternetAllowed)
        {
            Log(DiagnosticSeverity.Warning,
                "Safe mode: the CMS relay and the Winlink telnet port are off for this run.");
        }
        else
        {
            if (config.RmsTelnetPort > 0)
                StartRmsTelnet(config, rmsCall);

            StartCmsRelay(config, rmsCall);
        }

        // The HF gateway serves this RMS service on its own modem link. The
        // node host owns it and builds it; this mailbox only starts it, so the
        // packet gateway is never held up by a modem that is not there.
        if (config.ArdopEnabled && hfGateway is not null)
            await hfGateway.StartAsync(_rms, commands).ConfigureAwait(false);
    }

    /// <summary>
    /// Starts the CMS mail exchange when the sysop configured one.
    /// <para>
    /// This is the only part of the gateway that reaches the internet, so it is
    /// off unless CMSPOLL names an interval and the Winlink credential is
    /// present. A missing credential is reported, not guessed at: the CMS
    /// itself decides whether the account is authorised.
    /// </para>
    /// </summary>
    private void StartCmsRelay(QspacketConfig config, string callsign)
    {
        if (config.CmsPollMinutes <= 0 || Store is null) return;

        string password = config.CmsPassword.Trim();

        if (password.Length == 0)
        {
            Log(DiagnosticSeverity.Info,
                "CMS relay is configured but not started: no Winlink password is set for " +
                "the gateway account.");
            return;
        }

        try
        {
            var options = new CmsOptions(
                callsign, password, config.CmsHost.Trim(), config.CmsPort);

            _relay = new CmsRelay(
                options, Store, TimeSpan.FromMinutes(config.CmsPollMinutes),
                message => Log(DiagnosticSeverity.Info, message));

            _relay.Start();

            Log(DiagnosticSeverity.Info,
                $"CMS relay: exchanging with {config.CmsHost}:{config.CmsPort} every " +
                $"{config.CmsPollMinutes} minute(s).");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _relay = null;
            Log(DiagnosticSeverity.Error, $"CMS relay could not start: {ex.Message}");
        }
    }

    /// <summary>
    /// Opens the Winlink telnet P2P port, when the sysop asked for one. The
    /// listener is the same gateway the radio reaches, so mail is not duplicated
    /// and a session over TCP behaves exactly like one over AX.25.
    /// </summary>
    private void StartRmsTelnet(QspacketConfig config, string callsign)
    {
        IPAddress bind = config.RmsTelnetBind.Trim().ToLowerInvariant() switch
        {
            "" or "loopback" or "localhost" => IPAddress.Loopback,
            "any" or "0.0.0.0" or "*" => IPAddress.Any,
            _ => IPAddress.TryParse(config.RmsTelnetBind.Trim(), out var address)
                ? address
                : IPAddress.Loopback,
        };

        try
        {
            _telnet = new RmsTelnetListener(
                _rms!, bind, config.RmsTelnetPort, config.RmsTelnetPassword,
                message => Log(DiagnosticSeverity.Info, message));

            _telnet.Start();

            Log(DiagnosticSeverity.Info,
                $"RMS telnet P2P: {callsign} on {bind}:{_telnet.Port}" +
                (config.RmsTelnetPassword.Length > 0 ? " (password required)" : ""));

            string? exposure = ListenerExposure.Warning("Winlink telnet P2P", bind, _telnet.Port,
                config.RmsTelnetPassword.Length > 0
                    ? "A peer that knows the password can exchange mail without a radio."
                    : "No password is set, so any peer that can reach it can exchange mail.");

            if (exposure is not null) Log(DiagnosticSeverity.Warning, exposure);
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            // A busy port is a configuration fault, not a reason to lose the
            // radio gateway that is already running.
            _telnet = null;
            Log(DiagnosticSeverity.Error,
                $"RMS telnet listener could not start on {config.RmsTelnetBind}:" +
                $"{config.RmsTelnetPort}: {ex.Message}");
        }
    }

    /// <summary>True unless the host said this run must stay off the network.</summary>
    private bool InternetAllowed => _options.InternetAllowed?.Invoke() ?? true;

    /// <summary>Stops the mailbox and lets go of the command server's hooks.</summary>
    public async Task StopAsync(NodeCommandServer? commands = null)
    {
        await StopServicesAsync().ConfigureAwait(false);
        Clear(commands);
    }

    private async Task StopServicesAsync()
    {
        if (_telnet is not null)
        {
            RmsTelnetListener listener = _telnet;
            _telnet = null;
            await listener.DisposeAsync().ConfigureAwait(false);
        }

        if (_relay is not null)
        {
            CmsRelay relay = _relay;
            _relay = null;
            await relay.DisposeAsync().ConfigureAwait(false);
        }

        _rms = null;
        Bbs = null;
        Forwarding = null;
        Store = null;
        Users = null;
    }

    private void Clear(NodeCommandServer? commands)
    {
        if (commands is null) return;

        commands.Bbs = null;
        commands.BbsForwarding = null;
        commands.Rms = null;
    }

    private void ClearRms(NodeCommandServer? commands)
    {
        _rms = null;
        if (commands is not null) commands.Rms = null;
    }

    private void SetState(string status, string state)
    {
        Status = status;
        State = state;
    }

    private void Log(DiagnosticSeverity severity, string message) =>
        Logged?.Invoke(this, new NodeHostLogEventArgs(severity, message));

    public ValueTask DisposeAsync() => new(StopAsync());
}

/// <summary>What the mailbox needs from the application: where its data lives.
/// </summary>
public sealed record MailboxHostOptions
{
    /// <summary>The directory holding the message store and the user list.</summary>
    public required string DataDirectory { get; init; }

    /// <summary>
    /// Asked before any service that reaches the network is started. Null means
    /// allowed, so a host that does not care cannot accidentally switch them off.
    /// </summary>
    public Func<bool>? InternetAllowed { get; init; }
}
