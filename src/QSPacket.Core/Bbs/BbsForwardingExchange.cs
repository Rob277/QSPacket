using System.Threading.Channels;
using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Fbb;
using QSPacket.Core.Sessions;

namespace QSPacket.Core.Bbs;

/// <summary>
/// Drives a single FBB B2F forwarding exchange over a live AX.25 session.
/// <para>
/// Connects the Packet.Fbb sans-I/O state machine to a real AX.25 link via
/// the SessionManager. Thread-safe for single send + single receive.
/// </para>
/// </summary>
public sealed class BbsForwardingExchange
{
    private readonly BbsForwardingService _owner;
    private readonly BbsForwardingService.BbsForwardSession _forward;
    private readonly Ax25Session _ax25;
    private readonly SessionManager _sessions;
    private readonly int _portNum;
    private readonly Action<string>? _log;
    private readonly TaskCompletionSource<BbsForwardResult> _done = new();

    public BbsForwardingService.BbsForwardSession ForwardSession => _forward;
    public Task<BbsForwardResult> Completion => _done.Task;

    /// <summary>Creates and starts an exchange as the caller.</summary>
    public BbsForwardingExchange(
        BbsForwardingService owner,
        string peer,
        int portNum,
        Ax25Session ax25,
        SessionManager sessions,
        Action<string>? log = null)
    {
        _owner = owner ?? throw new ArgumentNullException(nameof(owner));
        _forward = owner.Begin(peer, FbbRole.Caller);
        _ax25 = ax25 ?? throw new ArgumentNullException(nameof(ax25));
        _sessions = sessions ?? throw new ArgumentNullException(nameof(sessions));
        _portNum = portNum;
        _log = log;
    }

    /// <summary>Starts the exchange. Returns the completion task.</summary>
    public async Task<BbsForwardResult> StartAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            // Start the FBB protocol.
            var outgoing = await _forward.StartAsync(cancellationToken).ConfigureAwait(false);
            await SendAllAsync(outgoing, cancellationToken).ConfigureAwait(false);

            // Attach a consumer to the AX.25 session so every inbound byte
            // feeds into the FSM.
            _ax25.AttachConsumerWithReplay((_, signal) =>
            {
                if (signal is DataLinkDataIndication data)
                {
                    _ = FeedInnerAsync(data.Info, CancellationToken.None);
                }
                else if (signal is DataLinkDisconnectIndication or DataLinkErrorIndication)
                {
                    _done.TrySetResult(_forward.Result);
                }
            });

            // Start a background loop that checks completion.
            _ = MonitorAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            _done.TrySetException(ex);
        }

        return await _done.Task.ConfigureAwait(false);
    }

    private async Task FeedInnerAsync(ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        try
        {
            var reply = await _forward.ReceiveAsync(data, cancellationToken).ConfigureAwait(false);
            await SendAllAsync(reply, cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            // B2F rejection is terminal.
            _done.TrySetResult(_forward.Result);
        }
        catch (Exception ex)
        {
            _done.TrySetException(ex);
        }
    }

    private async Task MonitorAsync(CancellationToken cancellationToken)
    {
        // Poll completion because the forward session's terminal FbbSessionOver
        // action fires inside AdvanceAsync, which was called from FeedInnerAsync.
        while (!_forward.IsComplete && !cancellationToken.IsCancellationRequested)
            await Task.Delay(200, cancellationToken).ConfigureAwait(false);

        _done.TrySetResult(_forward.Result);
    }

    private async Task SendAllAsync(IReadOnlyList<byte[]> chunks, CancellationToken cancellationToken)
    {
        foreach (var chunk in chunks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var ok = _sessions.SendLayer3(_portNum, _ax25, chunk.AsMemory(), 0xCF);
            if (!ok)
            {
                _log?.Invoke($"Failed to send FBB data to {_forward.Peer}.");
                return;
            }
        }
    }
}