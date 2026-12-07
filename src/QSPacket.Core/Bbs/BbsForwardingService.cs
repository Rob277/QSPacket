using System.Text;
using Packet.Fbb;

namespace QSPacket.Core.Bbs;

/// <summary>The result of trying to accept a message received by forwarding.</summary>
public enum ForwardedMessageOutcome
{
    Stored,
    AlreadyHeld,
    Rejected,
    Failed,
}

/// <summary>Non-sensitive session counters for a sysop's log or UI.</summary>
public sealed record BbsForwardResult(
    string Peer,
    bool Graceful,
    int Sent,
    int Received,
    int Rejected,
    string? Failure);

/// <summary>
/// Hosts one <see cref="FbbSession"/> and connects its protocol actions to the
/// message store. Packet.Fbb owns SID negotiation, proposal framing, LZHUF and
/// checksums; this class does not reimplement any of them.
/// <para>
/// There is deliberately no sockets, RF or timer here. The owner supplies the
/// selected peer and sends returned bytes on the already-established link.
/// This keeps the mailbox independent of Avalonia, serial ports and KISS, and
/// makes forwarding testable without a radio.
/// </para>
/// </summary>
public sealed class BbsForwardingService
{
    /// <summary>Refuse an implausible body rather than allocate unbounded memory.</summary>
    public const int MaximumMessageBytes = 1024 * 1024;

    private readonly BbsStore _store;
    private readonly string _boardCall;
    private readonly Func<BbsMessage, string, bool>? _route;

    /// <param name="route">
    /// Optional per-peer routing decision. When supplied, every outbound
    /// message must pass it. When omitted the caller explicitly accepts the
    /// conservative default: bulletins only, never personal mail.
    /// </param>
    public BbsForwardingService(
        BbsStore store,
        string boardCall,
        Func<BbsMessage, string, bool>? route = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(boardCall))
            throw new ArgumentException("The BBS callsign is required.", nameof(boardCall));
        _boardCall = boardCall;
        _route = route;
    }

    /// <summary>
    /// Builds a session for one peer. The returned stream begins with the SID
    /// (answering side), or waits for the peer's SID (calling side).
    /// </summary>
    public BbsForwardSession Begin(string peer, FbbRole role)
    {
        if (string.IsNullOrWhiteSpace(peer))
            throw new ArgumentException("A forwarding neighbour is required.", nameof(peer));
        peer = peer.Trim().ToUpperInvariant();

        // Build the queue for this peer only. Store-level completion is per
        // peer, not a single Forwarded bit: sending to A must never prevent
        // delivery to B. Do not return a message to the peer that supplied it.
        var outbound = _store.PendingForwardFor(peer)
            .Where(message => OwnMessageForPeer(message, peer))
            .Select(ToOutbound).ToArray();

        return new BbsForwardSession(this, peer, new FbbSessionConfig
        {
            Role = role,
            OwnCallsign = _boardCall,
            SidVersion = "0.1",
            OfferB2 = true,
            // An interrupted receive starts from zero. It is deliberately not
            // advertised as resumed until a crash-tested resume store exists.
            InboundResume = null,
        }, outbound);
    }

    private bool OwnMessageForPeer(BbsMessage message, string peer)
    {
        if (message.Killed || message.HasBeenForwardedTo(peer) ||
            string.Equals(message.IngressPeer, peer, StringComparison.OrdinalIgnoreCase))
            return false;

        if (_route is not null) return _route(message, peer);

        // The safe default. A node with several configured neighbours must not
        // disclose personal mail to the wrong BBS just because both can
        // forward bulletins. Explicit routes opt a message in.
        return message.Type == B2MessageType.Bulletin;
    }

    private FbbOutboundMessage ToOutbound(BbsMessage message)
    {
        // FBB compressed forwarding transfers a B2F object, not the human
        // readable body alone. This preserves subject, addresses and MID.
        var b2 = message.ToB2().Encode();
        return new FbbOutboundMessage
        {
            MessageType = message.Type == B2MessageType.Bulletin ? 'B' : 'P',
            From = message.From,
            AtBbs = _boardCall,
            To = message.ToSummary,
            Bid = message.Mid,
            Title = message.Subject,
            Body = Encoding.ASCII.GetBytes(message.Body),
            B2Object = b2,
        };
    }

    private FsAnswer Decide(Proposal proposal)
    {
        if (!TryIdentity(proposal, out string? mid, out _))
            return new FsAnswer(FsAnswerKind.ProposalError, 0);

        if (string.IsNullOrWhiteSpace(mid) || mid.Length > 80 ||
            mid.Any(char.IsControl))
            return new FsAnswer(FsAnswerKind.Reject, 0);

        if (ProposalSize(proposal) > MaximumMessageBytes)
            return new FsAnswer(FsAnswerKind.Reject, 0);

        return _store.ContainsMid(mid)
            ? FsAnswer.AlreadyHave
            : FsAnswer.Accept;
    }

    private async Task<ForwardedMessageOutcome> ReceiveAsync(
        string peer, FbbMessageDelivered delivered, CancellationToken cancellationToken)
    {
        if (!TryIdentity(delivered.Proposal, out string? mid, out string? sender))
            return ForwardedMessageOutcome.Rejected;

        if (mid is null || delivered.Body.Length > MaximumMessageBytes)
            return ForwardedMessageOutcome.Rejected;

        try
        {
            // B2Message is the authoritative MID, sender, addresses and date.
            // Never accept a valid body whose MID disagrees with the proposal:
            // that would acknowledge one BID while storing another, permitting
            // duplicates or unintended bulletin injection on the next hop.
            var b2 = B2Message.Decode(delivered.Body.Span);
            if (b2.Files.Count > 0 || !string.Equals(b2.Mid, mid, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(sender) &&
                !string.Equals(b2.From, sender, StringComparison.OrdinalIgnoreCase))
                return ForwardedMessageOutcome.Rejected;

            if (_store.ContainsMid(mid)) return ForwardedMessageOutcome.AlreadyHeld;

            var message = BbsMessage.FromB2(b2, 0);
            var stored = await _store.StoreForwardedAsync(message, peer, cancellationToken)
                .ConfigureAwait(false);
            return stored is null ? ForwardedMessageOutcome.AlreadyHeld : ForwardedMessageOutcome.Stored;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidDataException or OverflowException)
        {
            return ForwardedMessageOutcome.Rejected;
        }
    }

    private static long ProposalSize(Proposal proposal) => proposal switch
    {
        FaProposal p => p.Size,
        FcProposal p => p.UncompressedSize,
        _ => MaximumMessageBytes + 1L,
    };

    private static bool TryIdentity(Proposal proposal, out string? mid, out string? sender)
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

    /// <summary>A single-threaded host pump: start, feed data, send actions.</summary>
    public sealed class BbsForwardSession
    {
        private readonly BbsForwardingService _owner;
        private readonly FbbSession _protocol;
        private readonly List<string> _events = [];
        private int _sent, _received, _rejected;
        private readonly HashSet<string> _acceptedMids = new(StringComparer.OrdinalIgnoreCase);
        private string? _failure;

        internal BbsForwardSession(
            BbsForwardingService owner, string peer, FbbSessionConfig config,
            IEnumerable<FbbOutboundMessage> outbound)
        {
            _owner = owner;
            Peer = peer;
            _protocol = new FbbSession(config, outbound);
        }

        public string Peer { get; }
        public FbbSessionPhase Phase => _protocol.Phase;
        public bool IsComplete => Phase is FbbSessionPhase.Finished or FbbSessionPhase.Failed;
        public IReadOnlyList<string> Events => _events;

        /// <summary>Starts the exchange. All returned bytes must be sent in order.</summary>
        public Task<IReadOnlyList<byte[]>> StartAsync(CancellationToken cancellationToken = default) =>
            AdvanceAsync(new FbbStart(), cancellationToken);

        /// <summary>
        /// Feeds bytes exactly as received, including binary blocks and CR/LF.
        /// Do not split, trim or ASCII-decode the forwarding stream first.
        /// </summary>
        public Task<IReadOnlyList<byte[]>> ReceiveAsync(
            ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
            AdvanceAsync(new FbbPeerData(bytes), cancellationToken);

        private async Task<IReadOnlyList<byte[]>> AdvanceAsync(
            FbbInput input, CancellationToken cancellationToken)
        {
            if (IsComplete)
                throw new InvalidOperationException("The FBB forwarding session has already ended.");

            IReadOnlyList<FbbAction> actions;
            try
            {
                actions = _protocol.Advance(input);
            }
            catch (FbbProtocolException ex)
            {
                _failure = ex.Message;
                _events.Add("Protocol error: " + ex.Message);
                // A protocol failure may itself specify the required *** line.
                return string.IsNullOrEmpty(ex.WireErrorLine)
                    ? []
                    : [Encoding.ASCII.GetBytes(ex.WireErrorLine + "\r")];
            }

            // The host store currently supports B2 objects only. Do not let
            // Packet.Fbb fall back to B1 and silently discard B2 metadata.
            if (_protocol.PeerSid is not null && !_protocol.B2Active)
            {
                _failure = "Peer did not negotiate B2F; B1 forwarding is not supported by this host.";
                _events.Add(_failure);
                throw new InvalidDataException(_failure);
            }
            return await ProcessAsync(actions, cancellationToken).ConfigureAwait(false);
        }

        private async Task<IReadOnlyList<byte[]>> ProcessAsync(
            IReadOnlyList<FbbAction> actions, CancellationToken cancellationToken)
        {
            var output = new List<byte[]>();
            foreach (var action in actions)
            {
                cancellationToken.ThrowIfCancellationRequested();
                switch (action)
                {
                    case FbbSendLine line:
                        output.Add(Encoding.ASCII.GetBytes(line.Line + "\r"));
                        break;
                    case FbbSendBytes bytes:
                        output.Add(bytes.Data.ToArray());
                        break;
                    case FbbProposalsReceived proposals:
                        var answers = proposals.Proposals.Select(_owner.Decide).ToArray();
                        output.AddRange(await ProcessAsync(_protocol.Advance(
                            new FbbProposalDecisions(answers)), cancellationToken).ConfigureAwait(false));
                        break;
                    case FbbMessageDelivered delivered:
                        var outcome = await _owner.ReceiveAsync(Peer, delivered, cancellationToken)
                            .ConfigureAwait(false);
                        if (outcome == ForwardedMessageOutcome.Stored) _received++;
                        else if (outcome == ForwardedMessageOutcome.Rejected)
                        {
                            _rejected++;
                            _failure = "Received message is unsupported or has invalid/inconsistent B2 content; session aborted.";
                            _events.Add(_failure);
                            throw new InvalidDataException(_failure);
                        }
                        break;
                    case FbbOutboundResult result:
                        if (result.Answer.Kind is FsAnswerKind.Accept or FsAnswerKind.AlreadyHave)
                        {
                            // FS acceptance is only permission to send, not a
                            // receipt. Commit at graceful session completion.
                            _acceptedMids.Add(result.Message.Bid);
                        }
                        else
                        {
                            // A deferred/rejected message stays pending. The
                            // single global Forwarded flag is intentionally
                            // never used as a per-neighbour acknowledgement.
                            _events.Add($"Message {result.Message.Bid} remains pending ({result.Answer.Kind}).");
                        }
                        break;
                    case FbbProtocolError error:
                        _failure = error.ErrorLine;
                        _events.Add(error.ErrorLine);
                        break;
                    case FbbSessionOver over:
                        if (!over.Graceful) _failure ??= "The forwarding session ended abnormally.";
                        else if (_failure is null)
                        {
                            foreach (var message in _owner._store.PendingForwardFor(Peer)
                                         .Where(m => _acceptedMids.Contains(m.Mid)))
                            {
                                if (await _owner._store.MarkForwardedAsync(message.Number, Peer, cancellationToken)
                                        .ConfigureAwait(false)) _sent++;
                            }
                        }
                        break;
                }
            }
            return output;
        }

        public BbsForwardResult Result => new(
            Peer, Phase == FbbSessionPhase.Finished, _sent, _received, _rejected, _failure);
    }
}
