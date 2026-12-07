namespace QSPacket.Core.Ports;

/// <summary>
/// A frame transport: something that carries AX.25 frames to and from a modem.
/// <para>
/// This is the seam the rest of the node is built against. Whether the frames
/// travel over a serial KISS TNC, a TCP socket to Dire Wolf, or a loopback used
/// by tests, nothing above this interface needs to know.
/// </para>
/// <para>
/// Implementations deliver frames in <b>host form</b> — the FCS already removed
/// — so consumers can hand them straight to the AX.25 parser.
/// </para>
/// </summary>
public interface IPortTransport : IAsyncDisposable
{
    /// <summary>Human-readable description, for logs and the PORTS table.</summary>
    string Description { get; }

    /// <summary>True once the transport is open and able to carry traffic.</summary>
    bool IsOpen { get; }

    /// <summary>
    /// True when this transport's modem removes the FCS before delivering
    /// frames. False (the default) for KISS, which carries it.
    /// <para>
    /// This must be stated rather than detected: AX.25 has no length field, so
    /// a corrupt FCS and an absent FCS are indistinguishable by inspection.
    /// Guessing would mean accepting damaged frames as good.
    /// </para>
    /// </summary>
    bool ModemStripsFcs => false;

    /// <summary>
    /// Opens the transport. Throws on failure with a message a sysop can act
    /// on ("COM3 not found", "connection refused"), rather than a bare
    /// exception type.
    /// </summary>
    Task OpenAsync(CancellationToken cancellationToken = default);

    /// <summary>Closes the transport. Safe to call when already closed.</summary>
    Task CloseAsync();

    /// <summary>
    /// Sends one AX.25 frame. The frame is in host form; the transport adds
    /// whatever framing the modem expects.
    /// </summary>
    Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default);

    /// <summary>
    /// Frames as they arrive. Ends when the transport closes or the token is
    /// cancelled. A frame that fails its FCS check is reported through
    /// <see cref="IPortTransport.FrameError"/> and not yielded here.
    /// </summary>
    IAsyncEnumerable<byte[]> ReceiveAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Raised for a frame that arrived but could not be used, with the reason.
    /// This is how a corrupt frame is counted rather than silently dropped.
    /// </summary>
    event EventHandler<FrameErrorEventArgs>? FrameError;

    /// <summary>
    /// Raised when the transport fails asynchronously, e.g. the modem is
    /// unplugged or the socket drops. Carries the reason.
    /// </summary>
    event EventHandler<TransportFaultedEventArgs>? Faulted;

    /// <summary>
    /// This transport as the AX.25 stack's own transport interface, so the
    /// session layer can drive it.
    /// <para>
    /// The two interfaces are deliberately separate. <see cref="IPortTransport"/> carries
    /// what a <i>sysop</i> needs — a description, FCS policy, fault reporting —
    /// while the library's interface is the minimal send/receive contract the
    /// protocol engine requires. Bridging them here keeps the protocol layer
    /// unaware of the port-management concerns.
    /// </para>
    /// </summary>
    Packet.Ax25.Transport.IAx25Transport AsAx25Transport();
}

/// <summary>
/// Presents an <see cref="IPortTransport"/> as the AX.25 stack's transport.
/// <para>
/// Frames are already in host form on both sides — the FCS is added on the way
/// out and removed on the way in by the port transport — so this adapter only
/// has to reshape the calls.
/// </para>
/// </summary>
public sealed class Ax25TransportAdapter : Packet.Ax25.Transport.IAx25Transport
{
    private readonly IPortTransport _inner;

    public Ax25TransportAdapter(IPortTransport inner) =>
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public Task SendAsync(ReadOnlyMemory<byte> ax25, CancellationToken cancellationToken) =>
        _inner.SendAsync(ax25, cancellationToken);

    public async IAsyncEnumerable<Packet.Ax25.Transport.Ax25InboundFrame> ReceiveAsync(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var frame in _inner.ReceiveAsync(cancellationToken))
        {
            yield return new Packet.Ax25.Transport.Ax25InboundFrame(
                frame, 0, DateTimeOffset.UtcNow, null);
        }
    }

    /// <summary>
    /// Disposes the underlying transport.
    /// <para>
    /// The AX.25 listener disposes its transport when it stops, and it only
    /// knows about this adapter, so the adapter has to pass that on. The
    /// PortManager also holds the same transport and disposes it too; both
    /// implementations tolerate a second dispose.
    /// </para>
    /// </summary>
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

/// <summary>A frame that could not be used, and why.</summary>
public sealed class FrameErrorEventArgs : EventArgs
{
    public required string Reason { get; init; }

    /// <summary>How many bytes arrived, for diagnostics.</summary>
    public int Length { get; init; }

    /// <summary>The offending bytes, when useful for debugging.</summary>
    public byte[]? RawFrame { get; init; }
}

/// <summary>The transport failed and needs reopening.</summary>
public sealed class TransportFaultedEventArgs : EventArgs
{
    public required string Reason { get; init; }
    public Exception? Exception { get; init; }

    /// <summary>
    /// True when retrying is worthwhile. A missing COM port is worth retrying
    /// (the user may plug the TNC in); a bad configuration is not.
    /// </summary>
    public bool IsRetryable { get; init; } = true;
}

/// <summary>
/// Modem timing parameters, as the KISS protocol expresses them.
/// <para>
/// These are the knobs a sysop adjusts to get a real link working, so they are
/// first-class rather than buried in a config string.
/// </para>
/// </summary>
public sealed class ModemParameters
{
    /// <summary>
    /// Transmitter key-up delay in milliseconds. BPQ configs express this in
    /// milliseconds; KISS carries it in 10 ms units.
    /// </summary>
    public int TxDelayMs { get; set; } = 300;

    /// <summary>
    /// CSMA persistence, 0-255. Higher values transmit more eagerly.
    /// </summary>
    public int Persist { get; set; } = 63;

    /// <summary>CSMA slot time in milliseconds. KISS carries it in 10 ms units.</summary>
    public int SlotTimeMs { get; set; } = 100;

    /// <summary>
    /// Transmitter tail in milliseconds, keeping the carrier up after the last
    /// byte so the far end's decoder finishes cleanly.
    /// </summary>
    public int TxTailMs { get; set; } = 50;

    /// <summary>True for full duplex, which suppresses CSMA.</summary>
    public bool FullDuplex { get; set; }

    /// <summary>
    /// Converts to KISS units, clamping to the byte range the protocol allows.
    /// KISS carries tenths of a millisecond... in fact tenths of 10 ms.
    /// </summary>
    public byte TxDelayKissUnits => Clamp(TxDelayMs / 10);
    public byte SlotTimeKissUnits => Clamp(SlotTimeMs / 10);
    public byte TxTailKissUnits => Clamp(TxTailMs / 10);
    public byte PersistKissUnits => (byte)Math.Clamp(Persist, 0, 255);

    private static byte Clamp(int value) => (byte)Math.Clamp(value, 0, 255);

    public override string ToString() =>
        $"TXDELAY={TxDelayMs}ms PERSIST={Persist} SLOTTIME={SlotTimeMs}ms TXTAIL={TxTailMs}ms" +
        (FullDuplex ? " FULLDUP" : "");
}
