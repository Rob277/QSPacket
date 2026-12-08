using System.Text;
using Packet.Fbb;

namespace QSPacket.Core.Forwarding;

/// <summary>What the host did with a message the peer sent.</summary>
public enum FbbReceiveOutcome
{
    /// <summary>The message is now held.</summary>
    Stored,

    /// <summary>The host already has this MID, so the transfer was redundant.</summary>
    AlreadyHeld,

    /// <summary>The bytes are not usable; the session cannot continue honestly.</summary>
    Rejected,
}

/// <summary>
/// The parts of an FBB exchange that belong to the application rather than to
/// the protocol: whether to take an offer, where a message goes, and what to
/// mark once the peer has acknowledged it.
/// </summary>
public interface IFbbExchangeHost
{
    /// <summary>Answers one proposal with what this host can do about it.</summary>
    FsAnswer Decide(Proposal proposal);

    /// <summary>Takes delivery of one message, or says why it cannot.</summary>
    Task<FbbReceiveOutcome> ReceiveAsync(
        FbbMessageDelivered delivered, CancellationToken cancellationToken);

    /// <summary>
    /// Records that the peer acknowledged a message. Only called after a
    /// graceful session end, because FS acceptance is permission to send, not
    /// a receipt.
    /// </summary>
    /// <returns>True when the message was found and marked.</returns>
    Task<bool> CommitAsync(string bid, CancellationToken cancellationToken);
}

/// <summary>
/// Facts about a proposal that both hosts must agree on. Kept in one place so
/// the gateway and the mailbox cannot drift apart on what an offer means.
/// </summary>
public static class FbbProposals
{
    /// <summary>The MID and sender an offer claims, when it carries them.</summary>
    public static bool TryIdentity(Proposal proposal, out string? mid, out string? sender)
    {
        switch (proposal)
        {
            case FaProposal p:
                mid = p.Bid; sender = p.From; return true;
            case FcProposal p:
                mid = p.Mid; sender = null; return true;
            default:
                mid = null; sender = null; return false;
        }
    }

    /// <summary>The uncompressed size the offer claims, for a size limit.</summary>
    public static long Size(Proposal proposal) => proposal switch
    {
        FaProposal p => p.Size,
        FcProposal p => p.UncompressedSize,
        _ => long.MaxValue,
    };
}

/// <summary>
/// Drives one <see cref="FbbSession"/> from either the mailbox or the RMS
/// gateway, so the FS answers, the offer bookkeeping and the completion rules
/// exist once.
/// <para>
/// The protocol library is a single-threaded state machine returning actions;
/// this class performs them, asks the host the application questions, and hands
/// back the bytes to send. It deliberately knows nothing about AX.25, TCP or the
/// message store.
/// </para>
/// </summary>
public sealed class FbbSessionPump
{
    /// <summary>Largest body accepted from a peer, in either application.</summary>
    public const int MaximumMessageBytes = 1024 * 1024;

    private readonly FbbSession _protocol;
    private readonly IFbbExchangeHost _host;
    private readonly List<string> _events = [];
    private readonly HashSet<string> _accepted = new(StringComparer.OrdinalIgnoreCase);

    public FbbSessionPump(FbbSession protocol, IFbbExchangeHost host)
    {
        _protocol = protocol ?? throw new ArgumentNullException(nameof(protocol));
        _host = host ?? throw new ArgumentNullException(nameof(host));
    }

    /// <summary>Where the protocol is, for a sysop's log or a test.</summary>
    public FbbSessionPhase Phase => _protocol.Phase;

    /// <summary>
    /// True when nothing more will be sent. A reported failure ends the
    /// exchange even if the state machine has not reached its own end, because
    /// a peer waiting for an acknowledgement would otherwise hang.
    /// </summary>
    public bool IsComplete => Failure is not null ||
        Phase is FbbSessionPhase.Finished or FbbSessionPhase.Failed;

    /// <summary>A human-readable trail, in order.</summary>
    public IReadOnlyList<string> Events => _events;

    /// <summary>Why the exchange failed, when it did.</summary>
    public string? Failure { get; private set; }

    /// <summary>Messages the peer acknowledged at a graceful end.</summary>
    public int Sent { get; private set; }

    /// <summary>Messages stored from the peer.</summary>
    public int Received { get; private set; }

    /// <summary>Messages the peer sent that could not be used.</summary>
    public int Rejected { get; private set; }

    /// <summary>Starts the exchange. Every returned chunk must be sent in order.</summary>
    public Task<IReadOnlyList<byte[]>> StartAsync(CancellationToken cancellationToken = default) =>
        AdvanceAsync(new FbbStart(), cancellationToken);

    /// <summary>
    /// Feeds bytes exactly as received, including binary blocks and CR/LF. Do
    /// not split, trim or ASCII-decode the forwarding stream first.
    /// </summary>
    public Task<IReadOnlyList<byte[]>> ReceiveAsync(
        ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
        AdvanceAsync(new FbbPeerData(bytes), cancellationToken);

    private async Task<IReadOnlyList<byte[]>> AdvanceAsync(
        FbbInput input, CancellationToken cancellationToken)
    {
        // A session that has ended must not throw at a transport that is still
        // draining frames: the far end may have sent a final block before its
        // disconnect arrived.
        if (IsComplete) return [];

        IReadOnlyList<FbbAction> actions;
        try
        {
            actions = _protocol.Advance(input);
        }
        catch (FbbProtocolException ex)
        {
            Fail("Protocol error: " + ex.Message);

            // A protocol failure may name the exact *** line the peer expects.
            return string.IsNullOrEmpty(ex.WireErrorLine)
                ? []
                : [Encoding.ASCII.GetBytes(ex.WireErrorLine + "\r")];
        }

        // Both hosts store B2 objects. Packet.Fbb would otherwise fall back to
        // B1 and silently discard subjects, MIDs and attachments, so refuse the
        // session instead of accepting a lossy transfer.
        if (_protocol.PeerSid is not null && !_protocol.B2Active)
        {
            Fail("Peer did not negotiate B2F; B1 mail is not supported by this host.");
            return [];
        }

        return await PerformAsync(actions, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<byte[]>> PerformAsync(
        IReadOnlyList<FbbAction> actions, CancellationToken cancellationToken)
    {
        var output = new List<byte[]>();

        foreach (var action in actions)
        {
            cancellationToken.ThrowIfCancellationRequested();

            switch (action)
            {
                case FbbSendLine line:
                    // Packet.Fbb writes B2 as "B12"; Winlink clients require
                    // the literal B2 flag, so every SID is normalised here.
                    output.Add(Encoding.ASCII.GetBytes(B2fSid.Line(line.Line) + "\r"));
                    break;

                case FbbSendBytes bytes:
                    // Packet.Fbb pads the SOH offset to six characters; Pat's
                    // parser rejects the spaces, so the field is compacted.
                    output.Add(B2fBlocks.CompactOffset(bytes.Data.ToArray()));
                    break;

                case FbbProposalsReceived proposals:
                    // Only accept, already-have and defer exist on the wire; a
                    // hard reject is parse-only in the spec and Packet.Fbb will
                    // not emit one.
                    var answers = proposals.Proposals.Select(_host.Decide).ToArray();
                    output.AddRange(await PerformAsync(
                        _protocol.Advance(new FbbProposalDecisions(answers)), cancellationToken)
                        .ConfigureAwait(false));
                    break;

                case FbbMessageDelivered delivered:
                    var outcome = await _host.ReceiveAsync(delivered, cancellationToken)
                        .ConfigureAwait(false);

                    if (outcome == FbbReceiveOutcome.Stored) Received++;
                    else if (outcome == FbbReceiveOutcome.Rejected)
                    {
                        Rejected++;
                        Fail("Received message is unsupported or has invalid or inconsistent B2 content.");
                        return output;
                    }
                    break;

                case FbbOutboundResult result:
                    if (result.Answer.Kind is FsAnswerKind.Accept or FsAnswerKind.AlreadyHave)
                    {
                        _accepted.Add(result.Message.Bid);
                    }
                    else
                    {
                        // A deferred message stays pending at the host. No global
                        // "forwarded" flag is used as a per-peer acknowledgement.
                        _events.Add($"Message {result.Message.Bid} remains pending ({result.Answer.Kind}).");
                    }
                    break;

                case FbbProtocolError error:
                    Fail(error.ErrorLine);
                    break;

                case FbbSessionOver over:
                    if (!over.Graceful) Fail("The forwarding session ended abnormally.");
                    else await CommitAsync(cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        return output;
    }

    private async Task CommitAsync(CancellationToken cancellationToken)
    {
        if (Failure is not null) return;

        foreach (string bid in _accepted)
            if (await _host.CommitAsync(bid, cancellationToken).ConfigureAwait(false)) Sent++;
    }

    private void Fail(string message)
    {
        Failure ??= message;
        _events.Add(message);
    }
}
