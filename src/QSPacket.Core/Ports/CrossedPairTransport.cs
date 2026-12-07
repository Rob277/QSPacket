using System.Threading.Channels;

namespace QSPacket.Core.Ports;

/// <summary>
/// Two transports wired back to back, so frames sent by one arrive at the other.
/// <para>
/// This is what makes the session layer testable. A single loopback echoes a
/// station's own frames back to itself, which cannot exercise a connect: a
/// station cannot connect to itself. A crossed pair gives two genuinely
/// separate stations on one virtual channel, so a real AX.25 handshake, a real
/// access decision and a real data exchange all happen for real.
/// </para>
/// <para>
/// Corruption and loss can be injected, because the interesting failure in an
/// access check is not the happy path.
/// </para>
/// </summary>
public sealed class CrossedPairTransport : IAsyncDisposable
{
    private readonly Channel<byte[]> _toB = Channel.CreateUnbounded<byte[]>();
    private readonly Channel<byte[]> _toA = Channel.CreateUnbounded<byte[]>();

    private readonly Random _random;

    /// <summary>Fraction of frames to drop, 0.0 to 1.0.</summary>
    public double LossRate { get; init; }

    /// <summary>Fraction of frames to corrupt, 0.0 to 1.0.</summary>
    public double CorruptionRate { get; init; }

    public CrossedPairTransport(double lossRate = 0.0, double corruptionRate = 0.0, int? seed = null)
    {
        LossRate = lossRate;
        CorruptionRate = corruptionRate;
        _random = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    /// <summary>The transport for station A. Frames sent here reach B.</summary>
    public IPortTransport StationA => _stationA ??= new Side(this, _toB.Writer, _toA.Reader);
    private Side? _stationA;

    /// <summary>The transport for station B. Frames sent here reach A.</summary>
    public IPortTransport StationB => _stationB ??= new Side(this, _toA.Writer, _toB.Reader);
    private Side? _stationB;

    public ValueTask DisposeAsync()
    {
        _toA.Writer.TryComplete();
        _toB.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private sealed class Side : IPortTransport
    {
        private readonly CrossedPairTransport _owner;
        private readonly ChannelWriter<byte[]> _outbound;
        private readonly ChannelReader<byte[]> _inbound;
        private bool _open;

        public Side(CrossedPairTransport owner, ChannelWriter<byte[]> outbound, ChannelReader<byte[]> inbound)
        {
            _owner = owner;
            _outbound = outbound;
            _inbound = inbound;
        }

        public string Description => "Crossed pair (test)";

        public bool IsOpen => _open;

        /// <summary>
        /// Not applicable at this layer.
        /// <para>
        /// The session machine works in host form, so no FCS is present to
        /// strip. FCS handling belongs at the modem boundary — the KISS
        /// transports — not here.
        /// </para>
        /// </summary>
        public bool ModemStripsFcs => false;

        public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
            new Ax25TransportAdapter(this);

        /// <summary>
        /// Never raised: this transport sits above the framing layer, so it
        /// does not examine frames and cannot find one faulty.
        /// </summary>
#pragma warning disable CS0067
        public event EventHandler<FrameErrorEventArgs>? FrameError;
#pragma warning restore CS0067

        /// <summary>
        /// Never raised: a crossed pair is an ideal channel and does not fail.
        /// The event exists because the interface requires it, and a transport
        /// that cannot fault is worth being explicit about rather than
        /// pretending to support something it does not.
        /// </summary>
#pragma warning disable CS0067
        public event EventHandler<TransportFaultedEventArgs>? Faulted;
#pragma warning restore CS0067

        public Task OpenAsync(CancellationToken cancellationToken = default)
        {
            _open = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync()
        {
            _open = false;
            return Task.CompletedTask;
        }

        public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
        {
            if (!_open) throw new InvalidOperationException("Transport is not open.");

            // Drop before anything else, so a dropped frame never arrives.
            if (_owner.LossRate > 0 && _owner._random.NextDouble() < _owner.LossRate)
                return Task.CompletedTask;

            // No FCS is added here.
            //
            // This transport feeds the AX.25 session machine directly, and that
            // machine works in host form: frames without the FCS. A KISS TNC
            // puts the FCS on the wire and strips it before handing the frame
            // up, so by the time a frame reaches this layer the FCS is already
            // gone. Adding one here corrupts what the session machine parses,
            // and the failure surfaces far away as an unrelated exception.
            byte[] wire = frame.ToArray();

            if (_owner.CorruptionRate > 0 &&
                _owner._random.NextDouble() < _owner.CorruptionRate &&
                wire.Length > 3)
            {
                // Damage the content only, so the frame still parses
                // structurally but carries wrong data.
                int index = _owner._random.Next(1, wire.Length - 1);
                wire[index] ^= 0x01;
            }

            _outbound.TryWrite(wire);
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<byte[]> ReceiveAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (var frame in _inbound.ReadAllAsync(cancellationToken))
            {
                // The session machine does its own framing checks, so frames
                // pass through unchanged.
                yield return frame;
            }
        }

        public ValueTask DisposeAsync()
        {
            _open = false;
            return ValueTask.CompletedTask;
        }
    }
}
