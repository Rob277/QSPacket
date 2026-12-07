using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Packet.Kiss.Serial;

namespace QSPacket.Core.Ports;

/// <summary>
/// A KISS modem on a serial port.
/// <para>
/// Handles both naming conventions without the caller needing to care: Windows
/// uses <c>COM3</c>, Linux and macOS use <c>/dev/ttyUSB0</c> and friends. The
/// port name comes straight from configuration, so no OS-specific code appears
/// above this class.
/// </para>
/// </summary>
public sealed class KissSerialTransport : IPortTransport
{
    private readonly string _portName;
    private readonly int _baudRate;
    private readonly ModemParameters _parameters;

    private KissSerialModem? _modem;
    private bool _disposed;

    public KissSerialTransport(string portName, int baudRate, ModemParameters? parameters = null)
    {
        if (string.IsNullOrWhiteSpace(portName))
            throw new ArgumentException("Serial port name must be provided.", nameof(portName));
        if (baudRate <= 0)
            throw new ArgumentOutOfRangeException(nameof(baudRate), baudRate, "Baud rate must be positive.");

        _portName = portName;
        _baudRate = baudRate;
        _parameters = parameters ?? new ModemParameters();
    }

    public string Description => $"KISS serial {_portName} at {_baudRate} baud";

    public bool IsOpen => _modem is not null;

    /// <summary>KISS carries the FCS; it is not stripped by the modem.</summary>
    public bool ModemStripsFcs => false;

    public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
        new Ax25TransportAdapter(this);

    public event EventHandler<FrameErrorEventArgs>? FrameError;
    public event EventHandler<TransportFaultedEventArgs>? Faulted;

    /// <summary>
    /// Lists serial ports this machine can see, for the setup wizard's picker.
    /// Returns an empty list rather than throwing when the platform has no
    /// serial support.
    /// </summary>
    public static IReadOnlyList<string> AvailablePorts()
    {
        try
        {
            return System.IO.Ports.SerialPort.GetPortNames()
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return [];
        }
    }

    /// <summary>
    /// True when the platform can do serial I/O at all. On Windows this is
    /// always true; the check matters for trimmed or unusual builds.
    /// </summary>
    public static bool IsSupported =>
        RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ||
        RuntimeInformation.IsOSPlatform(OSPlatform.Linux) ||
        RuntimeInformation.IsOSPlatform(OSPlatform.OSX);

    public Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_modem is not null) return Task.CompletedTask;

        try
        {
            _modem = KissSerialModem.Open(_portName, _baudRate, TimeProvider.System);
        }
        catch (Exception ex)
        {
            // Give the sysop something actionable: which port, and what the OS said.
            string hint = RuntimeInformation.IsOSPlatform(OSPlatform.Windows)
                ? "Check the port name in Device Manager, and that no other program (such as a terminal) has it open."
                : "Check the device path, that the user is in the dialout group, and that no other program has it open.";

            throw new IOException(
                $"Could not open serial port '{_portName}' at {_baudRate} baud: {ex.Message} {hint}", ex);
        }

        return Task.CompletedTask;
    }

    /// <summary>Pushes the configured modem timing to the TNC.</summary>
    public async Task ApplyParametersAsync(CancellationToken cancellationToken = default)
    {
        if (_modem is null) return;

        try
        {
            await _modem.SetTxDelayAsync(_parameters.TxDelayKissUnits, cancellationToken);
            await _modem.SetPersistenceAsync(_parameters.PersistKissUnits, cancellationToken);
            await _modem.SetSlotTimeAsync(_parameters.SlotTimeKissUnits, cancellationToken);
            await _modem.SetTxTailAsync(_parameters.TxTailKissUnits, cancellationToken);

            if (_parameters.FullDuplex)
                await _modem.SetFullDuplexAsync(true, cancellationToken);
        }
        catch (Exception ex)
        {
            Faulted?.Invoke(this, new TransportFaultedEventArgs
            {
                Reason = $"Could not apply modem parameters: {ex.Message}",
                Exception = ex,
                IsRetryable = false,
            });
        }
    }

    public async Task CloseAsync()
    {
        if (_modem is null) return;

        try { await _modem.DisposeAsync(); }
        catch { /* closing an already-broken port is not worth raising */ }
        finally { _modem = null; }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        var modem = _modem ?? throw new InvalidOperationException("Transport is not open.");

        byte[] wireFrame = Ax25Fcs.Append(frame.Span);

        try
        {
            await modem.SendFrameAsync(wireFrame, cancellationToken);
        }
        catch (Exception ex)
        {
            RaiseFault($"Send failed on {_portName}: {ex.Message}", ex);
            throw;
        }
    }

    public async IAsyncEnumerable<byte[]> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var modem = _modem ?? throw new InvalidOperationException("Transport is not open.");

        while (!cancellationToken.IsCancellationRequested)
        {
            byte[]? frame = null;
            string? faultReason = null;
            Exception? faultException = null;

            try
            {
                await foreach (var kissFrame in modem.ReadFramesAsync(cancellationToken))
                {
                    if (kissFrame.Command != Packet.Kiss.KissCommand.Data)
                        continue;

                    var normalised = Ax25Fcs.Normalise(kissFrame.Payload, ModemStripsFcs);

                    if (!normalised.IsUsable)
                    {
                        FrameError?.Invoke(this, new FrameErrorEventArgs
                        {
                            Reason = normalised.State == FcsState.Invalid
                                ? "Frame failed its FCS check (corrupted in transit)"
                                : "Frame was too short to be AX.25",
                            Length = kissFrame.Payload.Length,
                            RawFrame = kissFrame.Payload,
                        });
                        continue;
                    }

                    frame = normalised.Frame;
                    break;
                }

                if (frame is null && !cancellationToken.IsCancellationRequested)
                    faultReason = $"Serial port '{_portName}' closed.";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }
            catch (Exception ex)
            {
                faultReason = $"Receive failed on {_portName}: {ex.Message}";
                faultException = ex;
            }

            if (faultReason is not null)
            {
                RaiseFault(faultReason, faultException);
                yield break;
            }

            if (frame is not null)
                yield return frame;
        }
    }

    private void RaiseFault(string reason, Exception? ex) =>
        Faulted?.Invoke(this, new TransportFaultedEventArgs
        {
            Reason = reason,
            Exception = ex,
            // A serial port may come back: the sysop plugs the TNC in.
            IsRetryable = true,
        });

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await CloseAsync();
    }
}
