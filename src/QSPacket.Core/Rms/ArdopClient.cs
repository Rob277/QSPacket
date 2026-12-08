using Packet.Fbb;
using QSPacket.Core.Bbs;

namespace QSPacket.Core.Rms;

/// <summary>
/// Places a Winlink B2F call over ARDOP and exchanges the mailbox's mail with
/// the station that answers.
/// <para>
/// This is the HF counterpart of dialling a BBS: <see cref="ArdopGateway"/>
/// answers calls, this makes them. The B2F work is the mailbox's existing
/// caller-role session, so proposals, LZHUF and completion rules are the same
/// code that runs over AX.25; only the byte stream differs.
/// </para>
/// <para>
/// One call at a time. HF is half-duplex and the modem serves one ARQ link, so
/// a second request is refused rather than queued behind a three-minute call.
/// </para>
/// </summary>
public sealed class ArdopClient
{
    private readonly ArdopGateway _gateway;
    private readonly BbsForwardingService _forwarding;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _gate = new(1, 1);

    public ArdopClient(
        ArdopGateway gateway,
        BbsForwardingService forwarding,
        Action<string>? log = null)
    {
        _gateway = gateway ?? throw new ArgumentNullException(nameof(gateway));
        _forwarding = forwarding ?? throw new ArgumentNullException(nameof(forwarding));
        _log = log;
    }

    /// <summary>
    /// Calls <paramref name="peer"/> over ARDOP, runs the B2F exchange as the
    /// caller, and disconnects. Returns what was sent and received; a failed
    /// dial throws, a failed exchange is reported in <see cref="BbsForwardResult"/>.
    /// </summary>
    public async Task<BbsForwardResult> PollAsync(
        string peer, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(peer))
            throw new ArgumentException("A callsign is required to call over ARDOP.", nameof(peer));

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            ArdopLink link = await _gateway.CallAsync(peer, cancellationToken)
                .ConfigureAwait(false);

            await using (link)
            {
                // The station called is a mailbox in its own right, not a BBS
                // neighbour: personal mail addressed to it is the point of a
                // Winlink call, even when the BBS shares its base callsign.
                var session = _forwarding.Begin(link.Remote, FbbRole.Caller, directStation: true);
                _log?.Invoke($"ARDOP: calling {link.Remote} with " +
                             $"{_forwarding.QueueLength(link.Remote, directStation: true)} " +
                             "message(s) queued");

                try
                {
                    var started = await session.StartAsync(cancellationToken).ConfigureAwait(false);
                    await link.WriteAsync(ArdopLink.Concat(started), cancellationToken)
                        .ConfigureAwait(false);

                    var buffer = new byte[4096];

                    while (!session.IsComplete && !link.IsClosed &&
                           !cancellationToken.IsCancellationRequested)
                    {
                        int read = await link.ReadAsync(buffer, cancellationToken)
                            .ConfigureAwait(false);
                        if (read <= 0) break;

                        var reply = await session.ReceiveAsync(
                                buffer.AsMemory(0, read), cancellationToken)
                            .ConfigureAwait(false);

                        await link.WriteAsync(ArdopLink.Concat(reply), cancellationToken)
                            .ConfigureAwait(false);
                    }
                }
                catch (InvalidDataException)
                {
                    // A rejected proposal or malformed frame ends the exchange;
                    // the session's Result carries the reason.
                }

                // B2F is finished, one way or the other. End the ARQ call now so
                // the modem is free for the next station - unless the modem has
                // already ended it, in which case a DISCONNECT is noise.
                if (!link.IsClosed)
                    await link.CloseAsync(cancellationToken).ConfigureAwait(false);

                BbsForwardResult result = session.Result;

                _log?.Invoke(result.Failure is null
                    ? $"ARDOP {link.Remote}: {result.Sent} sent, {result.Received} received"
                    : $"ARDOP {link.Remote} ended: {result.Failure} " +
                      $"({result.Sent} sent, {result.Received} received)");

                return result;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>True while a call this station placed is running.</summary>
    public bool IsBusy => _gate.CurrentCount == 0;
}
