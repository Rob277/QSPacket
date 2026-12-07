using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Packet.Kiss;

namespace QSPacket.Core.Ports;

/// <summary>
/// A KISS modem reached over TCP.
/// <para>
/// This is how QSPacket talks to Dire Wolf, QtSoundModem, and any TNC exposing
/// a KISS-over-TCP port. It is also the path that keeps the modem out of our
/// process, which matters for licensing: the sysop runs Dire Wolf themselves.
/// </para>
/// </summary>
public sealed class KissTcpTransport : IPortTransport
{
    private readonly string _host;
    private readonly int _port;
    private readonly ModemParameters _parameters;
    private readonly TimeSpan _connectTimeout;

    private KissTcpClient? _client;
    private bool _disposed;

    public KissTcpTransport(
        string host,
        int port,
        ModemParameters? parameters = null,
        TimeSpan? connectTimeout = null)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("Host must be provided.", nameof(host));
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port), port, "Port must be 1-65535.");

        _host = host;
        _port = port;
        _parameters = parameters ?? new ModemParameters();
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    public string Description => $"KISS TCP {_host}:{_port}";

    public bool IsOpen => _client is not null;

    /// <summary>KISS carries the FCS; it is not stripped by the modem.</summary>
    public bool ModemStripsFcs => false;

    public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() =>
        new Ax25TransportAdapter(this);

    public event EventHandler<FrameErrorEventArgs>? FrameError;
    public event EventHandler<TransportFaultedEventArgs>? Faulted;

    public async Task OpenAsync(CancellationToken cancellationToken = default)
    {
        if (_client is not null) return;

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_connectTimeout);

        try
        {
            _client = await KissTcpClient.ConnectAsync(_host, _port, timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new IOException(
                $"Timed out connecting to the KISS modem at {_host}:{_port} after " +
                $"{_connectTimeout.TotalSeconds:F0}s. Check the modem is running and listening.");
        }
        catch (SocketException ex)
        {
            throw new IOException(
                $"Could not connect to the KISS modem at {_host}:{_port}: {ex.Message}. " +
                "Check the address, that the modem is running, and that it is listening for connections.",
                ex);
        }

        // Apply the sysop's timing parameters so a real link can be tuned.
        await ApplyParametersAsync(cancellationToken);
    }

    /// <summary>Pushes the configured modem timing to the TNC.</summary>
    public async Task ApplyParametersAsync(CancellationToken cancellationToken = default)
    {
        if (_client is null) return;

        try
        {
            await _client.SetTxDelayAsync(_parameters.TxDelayKissUnits, cancellationToken);
            await _client.SetPersistenceAsync(_parameters.PersistKissUnits, cancellationToken);
            await _client.SetSlotTimeAsync(_parameters.SlotTimeKissUnits, cancellationToken);
            await _client.SetTxTailAsync(_parameters.TxTailKissUnits, cancellationToken);
        }
        catch (Exception ex)
        {
            // A modem that rejects a parameter is still usable, so this is a
            // fault report rather than a failure to open.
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
        if (_client is null) return;

        try { await _client.DisposeAsync(); }
        catch { /* closing a broken socket is not an error worth raising */ }
        finally { _client = null; }
    }

    public async Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
    {
        var client = _client ?? throw new InvalidOperationException("Transport is not open.");

        // KISS carries the FCS on the wire; add it if the caller passed host form.
        byte[] wireFrame = Ax25Fcs.Append(frame.Span);

        try
        {
            await client.SendFrameAsync(wireFrame, cancellationToken);
        }
        catch (Exception ex) when (ex is IOException or SocketException or ObjectDisposedException)
        {
            RaiseFault($"Send failed: {ex.Message}", ex);
            throw;
        }
    }

    public async IAsyncEnumerable<byte[]> ReceiveAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var client = _client ?? throw new InvalidOperationException("Transport is not open.");

        while (!cancellationToken.IsCancellationRequested)
        {
            byte[]? frame = null;
            string? faultReason = null;
            Exception? faultException = null;

            try
            {
                await foreach (var kissFrame in client.ReadFramesAsync(cancellationToken))
                {
                    if (kissFrame.Command != KissCommand.Data)
                        continue; // a parameter echo, not traffic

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
                    faultReason = "The modem closed the connection.";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                yield break;
            }
            catch (Exception ex)
            {
                faultReason = $"Receive failed: {ex.Message}";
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
            IsRetryable = true,
        });

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await CloseAsync();
    }
}
