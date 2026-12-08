using QSPacket.Core.Ports;

namespace QSPacket.Core.Aprs;

/// <summary>
/// Gates APRS traffic between one radio port and APRS-IS.
/// <para>
/// The conversion is not done twice: <see cref="AprsPacket"/> owns the TNC2
/// and AX.25 forms, and this class only decides what is worth gating and keeps
/// the loop from closing. Those decisions are the whole risk of an APRS-IS
/// gateway: a packet that goes up and comes straight back down is transmitted
/// again, and on a shared channel that is a jammer, not a feature.
/// </para>
/// <para>
/// The bridge never sends on the internet by itself: the host wires the client
/// and the port in, so a node with the gateway switched off has no code path
/// that can reach APRS-IS.
/// </para>
/// </summary>
public sealed class AprsBridge
{
    /// <summary>How long a gated packet is remembered for loop suppression.</summary>
    public static readonly TimeSpan DefaultLoopWindow = TimeSpan.FromSeconds(30);

    /// <summary>How many recent gated packets are remembered.</summary>
    public const int DefaultLoopHistory = 64;

    private readonly Func<int> _rfPort;
    private readonly Func<int, bool> _portRunning;
    private readonly Func<int, byte[], CancellationToken, Task> _sendRadio;
    private readonly Func<string, CancellationToken, Task<bool>> _sendInternet;
    private readonly string _ownCall;
    private readonly TimeSpan _loopWindow;
    private readonly int _loopHistory;
    private readonly Action<string>? _log;

    private readonly object _gate = new();
    private readonly Queue<(string Line, DateTimeOffset At)> _recent = new();

    private int _gatedUp;
    private int _gatedDown;
    private int _droppedLoops;

    /// <param name="rfPort">The port APRS is gated on, read live.</param>
    /// <param name="portRunning">Whether that port is running.</param>
    /// <param name="sendRadio">Transmits a frame on a port.</param>
    /// <param name="sendInternet">Sends a TNC2 line to APRS-IS; false when the link is down.</param>
    /// <param name="ownCall">This node's callsign, so its own packets are not gated back.</param>
    /// <param name="log">Where refusals and gating are reported.</param>
    /// <param name="loopWindow">How long a gated packet is remembered.</param>
    /// <param name="loopHistory">How many recent packets are remembered.</param>
    public AprsBridge(
        Func<int> rfPort,
        Func<int, bool> portRunning,
        Func<int, byte[], CancellationToken, Task> sendRadio,
        Func<string, CancellationToken, Task<bool>> sendInternet,
        string ownCall,
        Action<string>? log = null,
        TimeSpan? loopWindow = null,
        int loopHistory = DefaultLoopHistory)
    {
        _rfPort = rfPort ?? throw new ArgumentNullException(nameof(rfPort));
        _portRunning = portRunning ?? throw new ArgumentNullException(nameof(portRunning));
        _sendRadio = sendRadio ?? throw new ArgumentNullException(nameof(sendRadio));
        _sendInternet = sendInternet ?? throw new ArgumentNullException(nameof(sendInternet));
        _ownCall = AprsPasscode.BaseCall(ownCall);
        _log = log;
        _loopWindow = loopWindow ?? DefaultLoopWindow;

        _loopHistory = loopHistory >= 8
            ? loopHistory
            : throw new ArgumentOutOfRangeException(nameof(loopHistory));
    }

    /// <summary>Packets passed from the radio to APRS-IS.</summary>
    public int GatedUp => _gatedUp;

    /// <summary>Packets passed from APRS-IS to the radio.</summary>
    public int GatedDown => _gatedDown;

    /// <summary>Packets refused because they had just been gated the other way.</summary>
    public int DroppedLoops => _droppedLoops;

    /// <summary>
    /// A frame heard on the radio. Anything that is not a UI frame with an APRS
    /// destination is somebody else's traffic and is left alone.
    /// </summary>
    public async Task OnRadioFrameAsync(
        int portNum, Packet.Ax25.Ax25Frame frame, CancellationToken cancellationToken = default)
    {
        if (portNum != _rfPort()) return;
        if (!frame.IsUi || frame.Pid != Packet.Ax25.Ax25Pid.NoLayer3) return;

        AprsPacket packet;

        try
        {
            packet = AprsPacket.FromAx25(frame);
        }
        catch (ArgumentException ex)
        {
            _log?.Invoke($"APRS: unreadable frame on port {portNum}: {ex.Message}");
            return;
        }

        // APRS destinations are APxxxx, APRS, or BEACON. Everything else on a
        // packet port - NET/ROM, BBS forwarding, person-to-person - stays here.
        if (!IsAprsDestination(packet.Destination)) return;

        // Our own transmissions must not be gated up as if we had heard them.
        if (AprsPasscode.BaseCall(packet.Source).Equals(_ownCall, StringComparison.OrdinalIgnoreCase))
            return;

        string line = packet.ToTnc2();

        if (IsKnown(line))
        {
            _droppedLoops++;
            return;
        }

        Remember(line);

        if (await _sendInternet(line, cancellationToken).ConfigureAwait(false))
        {
            _gatedUp++;
            Remember(line);
        }
        else
        {
            _log?.Invoke($"APRS: {packet.Source} not gated: the APRS-IS link is down.");
        }
    }

    /// <summary>
    /// A line from APRS-IS. It goes to the radio only when the gateway has a
    /// running port, and never when the packet is one this node gated up.
    /// </summary>
    public async Task OnInternetLineAsync(
        string tnc2, CancellationToken cancellationToken = default)
    {
        if (!AprsPacket.TryParse(tnc2, out var packet))
        {
            _log?.Invoke("APRS: a feed line was not a packet; it was dropped.");
            return;
        }

        // Our own station's traffic arrives back from the server; re-sending it
        // on the local channel would double every beacon we gate up.
        if (AprsPasscode.BaseCall(packet.Source).Equals(_ownCall, StringComparison.OrdinalIgnoreCase))
            return;

        if (IsKnown(tnc2))
        {
            _droppedLoops++;
            return;
        }

        int port = _rfPort();

        if (port <= 0 || !_portRunning(port))
        {
            _log?.Invoke($"APRS: {packet.Source} not gated down: no APRS radio port is running.");
            return;
        }

        byte[] bytes = packet.ToAx25().ToBytes();

        try
        {
            await _sendRadio(port, bytes, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException)
        {
            _log?.Invoke($"APRS: {packet.Source} not gated down: {ex.Message}");
            return;
        }

        _gatedDown++;
        Remember(tnc2);
    }

    /// <summary>The destinations stations use for APRS over AX.25.</summary>
    private static bool IsAprsDestination(string destination)
    {
        string call = AprsPasscode.BaseCall(destination);

        return call.Length >= 4 &&
               (call.StartsWith("AP", StringComparison.OrdinalIgnoreCase) ||
                call.Equals("BEACON", StringComparison.OrdinalIgnoreCase));
    }

    private bool IsKnown(string line)
    {
        var cutoff = DateTimeOffset.UtcNow - _loopWindow;

        lock (_gate)
        {
            while (_recent.Count > 0 && _recent.Peek().At < cutoff) _recent.Dequeue();

            return _recent.Any(entry => entry.Line.Equals(line, StringComparison.Ordinal));
        }
    }

    private void Remember(string line)
    {
        lock (_gate)
        {
            _recent.Enqueue((line, DateTimeOffset.UtcNow));

            while (_recent.Count > _loopHistory) _recent.Dequeue();
        }
    }
}
