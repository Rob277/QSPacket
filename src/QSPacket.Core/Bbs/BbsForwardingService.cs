using System.Text;
using Packet.Fbb;
using QSPacket.Core.Forwarding;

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
    public const int MaximumMessageBytes = FbbSessionPump.MaximumMessageBytes;

    private readonly BbsStore _store;
    private readonly string _boardCall;
    private readonly Func<BbsMessage, string, bool>? _route;
    private readonly BbsUserStore? _users;
    private readonly Func<IReadOnlyList<string>>? _neighbours;

    /// <param name="route">
    /// Optional per-peer routing decision. When supplied, every outbound
    /// message must pass it. When omitted the caller explicitly accepts the
    /// conservative default: bulletins only, never personal mail.
    /// </param>
    /// <param name="users">
    /// The board's user list. When supplied, personal mail addressed to a user
    /// who has a home BBS is routed there, as BPQ's white pages are used.
    /// </param>
    /// <param name="neighbours">
    /// The configured forwarding partners, asked afresh so a peer added while
    /// the node runs is seen. They let a home BBS written with a different SSID
    /// still find its board instead of waiting for a peer that does not exist.
    /// </param>
    public BbsForwardingService(
        BbsStore store,
        string boardCall,
        Func<BbsMessage, string, bool>? route = null,
        BbsUserStore? users = null,
        Func<IReadOnlyList<string>>? neighbours = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(boardCall))
            throw new ArgumentException("The BBS callsign is required.", nameof(boardCall));
        _boardCall = boardCall;
        _route = route;
        _users = users;
        _neighbours = neighbours;
    }

    /// <summary>
    /// Builds a session for one peer. The returned stream begins with the SID
    /// (answering side), or waits for the peer's SID (calling side).
    /// </summary>
    /// <param name="directStation">
    /// True when the peer is a Winlink station rather than a BBS neighbour.
    /// A gateway's mailbox is the station itself, so mail addressed to that
    /// callsign is offered even when this board shares its base callsign -
    /// which an RMS slot on GB7TST-10 and a BBS on GB7TST-1 always do.
    /// </param>
    public BbsForwardSession Begin(string peer, FbbRole role, bool directStation = false)
    {
        if (string.IsNullOrWhiteSpace(peer))
            throw new ArgumentException("A forwarding neighbour is required.", nameof(peer));
        peer = peer.Trim().ToUpperInvariant();

        // Build the queue for this peer only. Store-level completion is per
        // peer, not a single Forwarded bit: sending to A must never prevent
        // delivery to B. Do not return a message to the peer that supplied it.
        var outbound = OutboundFor(peer, directStation);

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

    /// <summary>
    /// The messages that would be offered to one peer, in wire form. Exposed so
    /// the AT field of a proposal can be checked without a radio: the routing
    /// that depends on it is invisible in the queue count alone.
    /// </summary>
    public IReadOnlyList<FbbOutboundMessage> OutboundFor(string peer, bool directStation = false) =>
        _store.PendingForwardFor(peer)
            .Where(message => OwnMessageForPeer(message, peer, directStation))
            .Select(message => ToOutbound(message, ReachedAt(message)))
            .ToArray();

    /// <summary>
    /// How many messages are waiting for one peer right now. The sysop's FWD
    /// command shows it, so a queue that is not moving is visible as a queue
    /// rather than as silence.
    /// </summary>
    public int QueueLength(string peer, bool directStation = false) =>
        _store.PendingForwardFor(peer)
            .Count(message => OwnMessageForPeer(message, peer, directStation));

    /// <summary>
    /// Whether forwarding still owes this message to any configured peer. It is
    /// the same question the send queue asks, one peer at a time, so the
    /// mailbox's expiry plan counts what will really be sent. A message already
    /// sent to the only peer is owed to nobody; a message sent to one of two is
    /// still owed.
    /// <para>
    /// With no peer list the old answer stands: until something marks the
    /// message forwarded, it may yet be owed, so it is spared.
    /// </para>
    /// </summary>
    public bool IsOwedToAnyPeer(BbsMessage message)
    {
        if (message.Killed) return false;

        IReadOnlyList<string> peers = _neighbours?.Invoke() ?? [];
        if (peers.Count == 0) return !message.Forwarded;

        return peers.Any(peer =>
            !string.IsNullOrWhiteSpace(peer) &&
            OwnMessageForPeer(message, peer.Trim().ToUpperInvariant(), directStation: false));
    }

    private bool OwnMessageForPeer(BbsMessage message, string peer, bool directStation)
    {
        if (message.Killed || message.HasBeenForwardedTo(peer) ||
            string.Equals(message.IngressPeer, peer, StringComparison.OrdinalIgnoreCase))
            return false;

        // A message with a named destination travels only to that BBS and is
        // held here until a peer for it is configured. That is what the @BBS
        // (the "AT" of an FBB/BPQ message) is for, and a user's home BBS names
        // the same destination without the sender having to know it.
        // A Winlink station collects the mail addressed to it by name. This is
        // checked before the board test because the callsigns share a base
        // callsign and would otherwise look like local mail.
        if (directStation && AddressesStation(message, peer)) return true;

        string destination = ReachedAt(message);

        if (!IsThisBoard(destination))
            return destination.Equals(peer, StringComparison.OrdinalIgnoreCase);

        if (_route is not null) return _route(message, peer);

        // The safe default. A node with several configured neighbours must not
        // disclose personal mail to the wrong BBS just because both can
        // forward bulletins. Explicit routes opt a message in.
        return message.Type == B2MessageType.Bulletin;
    }

    /// <summary>
    /// Where a message must go, and on which call it is actually reached. An
    /// explicit @BBS wins, otherwise personal mail follows the recipient's
    /// home BBS, and anything else is local (how BPQ uses its user records). A
    /// configured peer on the same base call then supplies the real call, so a
    /// home BBS written as GB7XYZ-1 travels to a neighbour configured as
    /// GB7XYZ instead of waiting for a board that will never be dialled.
    /// </summary>
    private string ReachedAt(BbsMessage message)
    {
        string destination = message.AtBbs.Length > 0
            ? message.AtBbs
            : BbsRouting.HomeBoard(message, _boardCall, _users) is { Length: > 0 } home
                ? home
                : _boardCall;

        // Mail for this board is already at the board it is reached on; a
        // neighbour on the same base call must not rename it.
        if (IsThisBoard(destination)) return _boardCall;

        return BbsRouting.MatchPeer(destination, _neighbours?.Invoke()) ?? destination;
    }

    /// <summary>
    /// Whether a destination is this board. The SSID is ignored: a user who
    /// records "GB7TST" as their home BBS means the mailbox at GB7TST-1 just
    /// as surely as one who records the full call.
    /// </summary>
    private bool IsThisBoard(string callsign) => BbsCalls.SameBoard(callsign, _boardCall);

    /// <summary>
    /// Whether a message is addressed to this station personally. The route
    /// field, when present, must name the same station: mail routed through a
    /// different BBS is not this call's to collect.
    /// </summary>
    private static bool AddressesStation(BbsMessage message, string peer)
    {
        if (message.AtBbs.Length > 0 && !BbsCalls.SameBoard(message.AtBbs, peer)) return false;

        return message.To.Concat(message.Cc).Any(address => BbsCalls.SameBoard(address, peer));
    }

    private FbbOutboundMessage ToOutbound(BbsMessage message, string atBbs)
    {
        // FBB compressed forwarding transfers a B2F object, not the human
        // readable body alone. This preserves subject, addresses and MID.
        var b2 = message.ToB2().Encode();
        return new FbbOutboundMessage
        {
            MessageType = message.Type == B2MessageType.Bulletin ? 'B' : 'P',
            From = message.From,
            // The FA proposal's third field is the BBS the recipient is reached
            // at - FBB's AT. A message routed through another board must carry
            // that board, or the peer will deliver it locally and never pass it
            // on. Locally-addressed mail carries this board, which is where the
            // recipient is.
            AtBbs = atBbs,
            To = message.ToSummary,
            Bid = message.Mid,
            Title = message.Subject,
            Body = Encoding.ASCII.GetBytes(message.Body),
            B2Object = b2,
        };
    }

    private FsAnswer Decide(Proposal proposal)
    {
        // Only accept, already-have and defer exist as emitted answers; a hard
        // reject is parse-only in the spec, and Packet.Fbb will not put one on
        // the wire. Defer also keeps a refused message at the sender instead of
        // losing it, which is what "not today" should mean on RF.
        if (!FbbProposals.TryIdentity(proposal, out string? mid, out _)) return FsAnswer.Defer;

        if (string.IsNullOrWhiteSpace(mid) || mid.Length > 80 ||
            mid.Any(char.IsControl))
            return FsAnswer.Defer;

        if (FbbProposals.Size(proposal) > MaximumMessageBytes) return FsAnswer.Defer;

        return _store.ContainsMid(mid)
            ? FsAnswer.AlreadyHave
            : FsAnswer.Accept;
    }

    private async Task<ForwardedMessageOutcome> ReceiveAsync(
        string peer, FbbMessageDelivered delivered, CancellationToken cancellationToken)
    {
        if (!FbbProposals.TryIdentity(delivered.Proposal, out string? mid, out string? sender))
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
            if (!string.Equals(b2.Mid, mid, StringComparison.OrdinalIgnoreCase) ||
                !string.IsNullOrWhiteSpace(sender) &&
                !string.Equals(b2.From, sender, StringComparison.OrdinalIgnoreCase))
                return ForwardedMessageOutcome.Rejected;

            if (_store.ContainsMid(mid)) return ForwardedMessageOutcome.AlreadyHeld;

            var message = BbsMessage.FromB2(b2, 0);

            // A B2F header has no AT field: Winlink carries the hierarchy in
            // the addressee (CALL@BBS), which FromB2 has already read. An FA
            // proposal carries it separately, so take it from there when the
            // addressee did not name one.
            if (message.AtBbs.Length == 0 &&
                delivered.Proposal is FaProposal fa &&
                fa.AtBbs.Length > 0 &&
                !fa.AtBbs.Equals(_boardCall, StringComparison.OrdinalIgnoreCase))
            {
                message.AtBbs = fa.AtBbs;
            }
            var stored = await _store.StoreForwardedAsync(message, peer, cancellationToken)
                .ConfigureAwait(false);
            return stored is null ? ForwardedMessageOutcome.AlreadyHeld : ForwardedMessageOutcome.Stored;
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException or InvalidDataException or OverflowException)
        {
            return ForwardedMessageOutcome.Rejected;
        }
    }

    /// <summary>
    /// One forwarding exchange, driven by the pump shared with the RMS gateway.
    /// Only the mailbox's own questions - what to offer, where to store, what
    /// to mark - are answered here.
    /// </summary>
    public sealed class BbsForwardSession
    {
        private readonly FbbSessionPump _pump;

        internal BbsForwardSession(
            BbsForwardingService owner, string peer, FbbSessionConfig config,
            IEnumerable<FbbOutboundMessage> outbound)
        {
            Peer = peer;
            Role = config.Role;
            _pump = new FbbSessionPump(
                new FbbSession(config, outbound), new Mailbox(owner, peer));
        }

        public string Peer { get; }

        /// <summary>Which side of the exchange this is: the answerer sends its SID first.</summary>
        public FbbRole Role { get; }

        public FbbSessionPhase Phase => _pump.Phase;
        public bool IsComplete => _pump.IsComplete;
        public IReadOnlyList<string> Events => _pump.Events;

        /// <summary>Starts the exchange. All returned bytes must be sent in order.</summary>
        public Task<IReadOnlyList<byte[]>> StartAsync(CancellationToken cancellationToken = default) =>
            _pump.StartAsync(cancellationToken);

        /// <summary>
        /// Feeds bytes exactly as received, including binary blocks and CR/LF.
        /// Do not split, trim or ASCII-decode the forwarding stream first.
        /// </summary>
        public Task<IReadOnlyList<byte[]>> ReceiveAsync(
            ReadOnlyMemory<byte> bytes, CancellationToken cancellationToken = default) =>
            _pump.ReceiveAsync(bytes, cancellationToken);

        public BbsForwardResult Result => new(
            Peer, Phase == FbbSessionPhase.Finished,
            _pump.Sent, _pump.Received, _pump.Rejected, _pump.Failure);

        private sealed class Mailbox(BbsForwardingService owner, string peer) : IFbbExchangeHost
        {
            public FsAnswer Decide(Proposal proposal) => owner.Decide(proposal);

            public async Task<FbbReceiveOutcome> ReceiveAsync(
                FbbMessageDelivered delivered, CancellationToken cancellationToken) =>
                await owner.ReceiveAsync(peer, delivered, cancellationToken).ConfigureAwait(false) switch
                {
                    ForwardedMessageOutcome.Stored => FbbReceiveOutcome.Stored,
                    ForwardedMessageOutcome.AlreadyHeld => FbbReceiveOutcome.AlreadyHeld,
                    _ => FbbReceiveOutcome.Rejected,
                };

            public async Task<bool> CommitAsync(string bid, CancellationToken cancellationToken)
            {
                var message = owner._store.PendingForwardFor(peer)
                    .FirstOrDefault(m => m.Mid.Equals(bid, StringComparison.OrdinalIgnoreCase));

                return message is not null &&
                    await owner._store.MarkForwardedAsync(message.Number, peer, cancellationToken)
                        .ConfigureAwait(false);
            }
        }
    }
}
