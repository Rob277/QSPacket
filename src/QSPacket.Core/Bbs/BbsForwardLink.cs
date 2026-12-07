using System.Text;
using Packet.Fbb;

namespace QSPacket.Core.Bbs;

/// <summary>
/// Result of a completed forwarding exchange.
/// </summary>
public sealed record BbsForwardTotalResult(
    string Peer,
    bool Success,
    int Sent,
    int Received,
    string[]? SummaryLines);

/// <summary>
/// Hosts a single FBB B2F forwarding exchange: connects the sans-I/O FbbSession
/// to a caller-supplied send/receive pair. The caller is responsible for the
/// transport (AX.25, TCP, etc); this class only drives the FBB protocol.
/// </summary>
public sealed class BbsForwardExchange
{
    private readonly BbsForwardingService.BbsForwardSession _session;
    private readonly Func<byte[], Task> _sendAsync;
    private readonly Func<Action<string>>? _log;

    public BbsForwardingService.BbsForwardSession Session => _session;
    public bool IsComplete => _session.IsComplete;

    /// <param name="sendAsync">Async callback to send bytes to the peer.</param>
    /// <param name="log">Optional log callback; returns a log receiver.</param>
    public BbsForwardExchange(
        BbsForwardingService.BbsForwardSession session,
        Func<byte[], Task> sendAsync,
        Func<Action<string>>? log = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _sendAsync = sendAsync ?? throw new ArgumentNullException(nameof(sendAsync));
        _log = log;
    }

    /// <summary>Start the exchange. The caller must then feed every inbound byte
    /// via <see cref="FeedAsync"/>.</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        foreach (var bytes in await _session.StartAsync(cancellationToken).ConfigureAwait(false))
            await _sendAsync(bytes);
    }

    /// <summary>Feed inbound bytes from the peer. Returns output to send back.</summary>
    public async Task<IReadOnlyList<byte[]>> FeedAsync(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        return await _session.ReceiveAsync(data, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>After completion, returns a human-readable summary.</summary>
    public BbsForwardTotalResult Result() => new(
        _session.Peer,
        _session.Phase == Packet.Fbb.FbbSessionPhase.Finished,
        _session.Result.Sent,
        _session.Result.Received,
        _session.Events.ToArray());
}