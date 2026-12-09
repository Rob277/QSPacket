using System.Net.Sockets;
using QSPacket.Core.Config;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;

namespace QSPacket.Core.Node;

/// <summary>
/// Runs the HF half of the Winlink gateway: the ARDOP station that answers
/// inbound HF connections with the same B2F exchange the VHF packet port
/// serves, and that the HFCALL command places outbound calls through.
/// <para>
/// This used to sit in the window's view model. Keeping it here means a
/// headless node serves the HF gateway too, and the window only reports what
/// this object says. The modem is either a separate program (ardopcf) or,
/// with ARDOPMODEM=INTERNAL, this program's own modem on the soundcard. The
/// soundcard itself is supplied by the application, because the audio devices
/// belong to it; the gateway only needs the two loopback ports the modem
/// listens on. Failing to start it is a configuration or cabling fault, not a
/// reason to stop the packet gateway: it is logged and the node carries on.
/// </para>
/// </summary>
public sealed class HfGatewayHost : IAsyncDisposable
{
    private readonly Func<QspacketConfig> _config;
    private readonly HfGatewayOptions _options;

    private ArdopGateway? _ardop;
    private ISoundcardModem? _soundcard;

    public HfGatewayHost(Func<QspacketConfig> config, HfGatewayOptions? options = null)
    {
        _config = config ?? throw new ArgumentNullException(nameof(config));
        _options = options ?? new HfGatewayOptions();
    }

    /// <summary>The ARDOP gateway, or null when it is off or did not start.</summary>
    public ArdopGateway? Gateway => _ardop;

    /// <summary>True when the HF gateway is running.</summary>
    public bool IsRunning => _ardop is not null;

    private string _state = "Off";

    /// <summary>
    /// One line saying what the HF gateway is doing, for the window. It starts
    /// "Off", because a node with ARDOP switched off has not failed: it is
    /// simply not on the air on HF. When the supervisor has given up on the
    /// modem, the line carries the reason instead of the last good state.
    /// </summary>
    public string State
    {
        get => _ardop is { HasGivenUp: true } given
            ? $"Offline: {given.GiveUpReason}"
            : _state;

        private set => _state = value;
    }

    /// <summary>How many times the modem has been brought back since the start.</summary>
    public int RestartCount => _ardop?.RestartCount ?? 0;

    /// <summary>True when the supervisor has stopped trying to reach the modem.</summary>
    public bool HasGivenUp => _ardop?.HasGivenUp == true;

    /// <summary>Something the operator should see.</summary>
    public event EventHandler<NodeHostLogEventArgs>? Logged;

    /// <summary>
    /// Starts the HF gateway for the mailbox's RMS service. A reload rebuilds
    /// the mailbox, so an old modem link is released first.
    /// </summary>
    public async Task StartAsync(RmsService gateway, NodeCommandServer? commands)
    {
        ArgumentNullException.ThrowIfNull(gateway);

        await StopAsync(commands).ConfigureAwait(false);
        await StartCoreAsync(gateway, commands).ConfigureAwait(false);
    }

    private async Task StartCoreAsync(RmsService gateway, NodeCommandServer? commands)
    {
        QspacketConfig config = _config();
        string callsign = config.ArdopCallsign.Trim().ToUpperInvariant();

        if (callsign.Length == 0)
        {
            State = "Failed: ARDOPCALL is empty.";
            Log(DiagnosticSeverity.Error,
                "ARDOP is enabled but ARDOPCALL is empty, so the HF gateway will not start.");
            return;
        }

        ISoundcardModem? station = null;

        try
        {
            string host = config.ArdopHost;
            int commandPort = config.ArdopCommandPort;
            int dataPort = config.ArdopDataPort;

            if (config.ArdopModem == "INTERNAL")
            {
                if (_options.StartSoundcard is null)
                {
                    State = "Failed: the internal modem needs this program's soundcard.";
                    Log(DiagnosticSeverity.Error,
                        "The internal ARDOP modem needs this program's soundcard access, " +
                        "which the host that owns this node does not provide. " +
                        "Use ARDOPMODEM=EXTERNAL, or start the node from the desktop program.");
                    return;
                }

                station = _options.StartSoundcard(config);

                if (station is null)
                {
                    // The owner has already said why, in its own words.
                    State = "Failed: the soundcard could not be opened.";
                    return;
                }

                host = "127.0.0.1";
                commandPort = station.CommandPort;
                dataPort = station.DataPort;

                Log(DiagnosticSeverity.Info,
                    $"ARDOP internal modem listening on soundcard devices " +
                    $"{config.ArdopCapture}/{config.ArdopPlayback}, PTT {config.ArdopPtt}.");
            }

            var ardop = new ArdopGateway(
                gateway, callsign, host, commandPort, dataPort,
                config.ArdopBandwidth, config.ArdopBusyBlock,
                message => Log(DiagnosticSeverity.Info, message));

            await ardop.StartAsync().ConfigureAwait(false);
            _ardop = ardop;
            _soundcard = station;

            State = $"Running: {callsign} on {host}:{commandPort}";

            // HFCALL needs a mailbox to exchange: the forwarding service is
            // that mailbox, so a node without a BBS has nothing to call with.
            if (commands?.BbsForwarding is { } forwarding)
            {
                commands.Ardop = new ArdopClient(
                    ardop, forwarding, message => Log(DiagnosticSeverity.Info, message));
            }
            else
            {
                // Inbound Winlink works without a mailbox; calling out needs
                // one to exchange, so say which half is running.
                Log(DiagnosticSeverity.Info,
                    "ARDOP is answering inbound stations; HFCALL needs a BBS mailbox.");
            }
        }
        catch (Exception ex)
        {
            // A cabling or soundcard fault must not take the packet gateway
            // down with it. The modem link is released so the soundcard is
            // not held by a dead gateway, and the operator is told.
            if (station is not null) await station.DisposeAsync().ConfigureAwait(false);

            _ardop = null;
            _soundcard = null;

            State = $"Failed: {ex.Message}";

            Log(DiagnosticSeverity.Error,
                $"ARDOP HF gateway could not start: {ex.Message}");
        }
    }

    /// <summary>
    /// Stops the HF gateway and releases the soundcard and keying line. The
    /// soundcard is this program's own hardware, so it stops with the gateway
    /// rather than at process exit.
    /// </summary>
    public async Task StopAsync(NodeCommandServer? commands = null)
    {
        if (_ardop is null && _soundcard is null)
        {
            if (commands is not null) commands.Ardop = null;
            return;
        }

        ArdopGateway? gateway = _ardop;
        ISoundcardModem? station = _soundcard;

        _ardop = null;
        _soundcard = null;

        if (commands is not null) commands.Ardop = null;

        State = "Off";

        Exception? failure = await ReleaseAsync(gateway, station).ConfigureAwait(false);

        if (failure is not null)
        {
            Log(DiagnosticSeverity.Error,
                $"The ARDOP HF gateway did not stop cleanly: {failure.Message}");
        }
    }

    /// <summary>
    /// Releases the gateway and then the soundcard, and reports the first
    /// fault instead of throwing. The soundcard is this program's own hardware,
    /// so it is always given back: a stop that fails on the modem link must not
    /// leave the devices held, or the next start finds them busy. The fault is
    /// not hidden; the caller logs it.
    /// </summary>
    internal static async Task<Exception?> ReleaseAsync(
        IAsyncDisposable? gateway, ISoundcardModem? station)
    {
        Exception? failure = null;

        if (gateway is not null)
        {
            try { await gateway.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { failure = ex; }
        }

        if (station is not null)
        {
            try { await station.DisposeAsync().ConfigureAwait(false); }
            catch (Exception ex) { failure ??= ex; }
        }

        return failure;
    }

    public ValueTask DisposeAsync() => new(StopAsync());

    private void Log(DiagnosticSeverity severity, string message) =>
        Logged?.Invoke(this, new NodeHostLogEventArgs(severity, message));
}

/// <summary>
/// What the HF gateway needs from the application that owns the computer:
/// how to start the internal modem on its soundcard. The gateway only needs
/// the two loopback ports the modem listens on, so the owner hands back a
/// station that reports them and releases the devices when it is disposed.
/// </summary>
public sealed record HfGatewayOptions
{
    /// <summary>
    /// Starts the internal modem for the given configuration, or null when
    /// this owner cannot use the soundcard. Null when the whole option is
    /// null means the internal modem is not available here; an external
    /// ardopcf needs no soundcard and always can start.
    /// </summary>
    public Func<QspacketConfig, ISoundcardModem?>? StartSoundcard { get; init; }
}

/// <summary>
/// A running internal modem on loopback: the command and data ports the
/// gateway talks to. The owner releases the soundcard and keying line when
/// the station is disposed.
/// </summary>
public interface ISoundcardModem : IAsyncDisposable
{
    int CommandPort { get; }
    int DataPort { get; }
}
