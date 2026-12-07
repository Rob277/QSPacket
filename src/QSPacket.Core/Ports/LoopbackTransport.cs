using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace QSPacket.Core.Ports;

/// <summary>
/// An in-memory transport that loops frames straight back.
/// <para>
/// Used by the <c>INTERNAL</c> port type and by tests. It lets the whole node
/// be exercised — framing, FCS, routing, tables — with no hardware attached,
/// which is what makes the layers above it testable at all.
/// </para>
/// <para>
/// A loopback can optionally corrupt a configurable fraction of frames, so the
/// error paths (FCS failure counting, bad-frame reporting) can be tested rather
/// than assumed to work.
/// </para>
/// </summary>
public sealed class LoopbackTransport : IPortTransport
{
    private readonly Channel<byte[]> _outbound = Channel.CreateUnbounded<byte[]>();
    private readonly Random _random;
    private readonly double _corruptionRate;

    private bool _open;
    private long _framesLooped;
    private long _framesCorrupted;

    /// <param name="corruptionRate">
    /// Fraction of frames to corrupt, 0.0 to 1.0. Zero loops frames through
    /// untouched; a non-zero value deliberately damages them so the receive
    /// path's error handling can be exercised.
    /// </param>
    /// <param name="seed">Fixed seed for reproducible tests.</param>
    public LoopbackTransport(double corruptionRate = 0.0, int? seed = null)
    {
        if (corruptionRate is < 0.0 or > 1.0)
            throw new ArgumentOutOfRangeException(
                nameof(corruptionRate), corruptionRate, "Corruption rate must be between 0.0 and 1.0.");

        _corruptionRate = corruptionRate;
        _random = seed.HasValue ? new Random(seed.Value) : new Random();
    }

    public string Description => _corruptionRate > 0
        ? $"Loopback (INTERNAL, {_corruptionRate:P0} corruption)"
        : "Loopback (INTERNAL)";

    public bool IsOpen => _open;

    /// <summary>
    /// Configurable, so tests can exercise both modem conventions.
    /// </summary>
    public bool ModemStripsFcs { get; init; }

    public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
        new Ax25TransportAdapter(this);

    /// <summary>Frames successfully looped back.</summary>
    public long FramesLooped => Interlocked.Read(ref _framesLooped);

    /// <summary>Frames deliberately damaged.</summary>
    public long FramesCorrupted => Interlocked.Read(ref _framesCorrupted);

    public event EventHandler<FrameErrorEventArgs>? FrameError;
    public event EventHandler<TransportFaultedEventArgs>? Faulted;

    public Task OpenAsync(CancellationToken cancellationToken = default)
    {
        _open = true;
        return Task.CompletedTask;
    }

    public Task CloseAsync()
    {
        _open = false;
        _outbound.Writer.TryComplete();
        return Task.CompletedTask;
    }

    public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        if (!_open)
            throw new InvalidOperationException("Transport is not open.");

        // The loopback mirrors a real modem: what goes out on the wire comes
        // back with an FCS attached.
        byte[] wire = Ax25Fcs.Append(frame.Span);

        if (_corruptionRate > 0 && _random.NextDouble() < _corruptionRate && wire.Length > 3)
        {
            // Flip a bit in the payload, leaving the FCS alone, so the check fails.
            int index = _random.Next(1, wire.Length - Ax25Fcs.Length);
            wire[index] ^= 0x01;
            Interlocked.Increment(ref _framesCorrupted);
        }

        Interlocked.Increment(ref _framesLooped);
        _outbound.Writer.TryWrite(wire);
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<byte[]> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var wire in _outbound.Reader.ReadAllAsync(cancellationToken))
        {
            var normalised = Ax25Fcs.Normalise(wire, ModemStripsFcs);

            if (!normalised.IsUsable)
            {
                FrameError?.Invoke(this, new FrameErrorEventArgs
                {
                    Reason = normalised.State == FcsState.Invalid
                        ? "Frame failed its FCS check (corrupted in transit)"
                        : "Frame was too short to be AX.25",
                    Length = wire.Length,
                    RawFrame = wire,
                });
                continue;
            }

            yield return normalised.Frame!;
        }
    }

    /// <summary>
    /// Injects a raw frame as though it had arrived from the air. Used by tests
    /// to feed a specific byte sequence into the receive path.
    /// </summary>
    public void InjectRaw(byte[] wireFrame) => _outbound.Writer.TryWrite(wireFrame);

    /// <summary>Simulates the modem failing, e.g. being unplugged.</summary>
    public void SimulateFault(string reason, bool retryable = true)
    {
        _open = false;
        Faulted?.Invoke(this, new TransportFaultedEventArgs
        {
            Reason = reason,
            IsRetryable = retryable,
        });
    }

    public ValueTask DisposeAsync()
    {
        _open = false;
        _outbound.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }
}
