using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Forwarding;

namespace QSPacket.Core.Rms;

/// <summary>What one step of an RMS session produced.</summary>
/// <param name="Chunks">Bytes to send to the station, in order and unmodified.</param>
/// <param name="IsHuman">True when the peer turned out to be a person, not a B2F client.</param>
/// <param name="Complete">True when the session has nothing left to do.</param>
public sealed record RmsUpdate(
    IReadOnlyList<byte[]> Chunks,
    bool IsHuman,
    bool Complete,
    string? Failure);

/// <summary>
/// One Winlink RMS session, with no transport underneath it.
/// <para>
/// Winlink clients (Winlink Express, Pat, Paclink) and people both dial the same
/// callsign, so the first thing this does is send the station's SID - a B2F
/// client expects it before it will say anything, and a person sees a line of
/// software identification instead of a menu they did not ask for. The first
/// bytes the peer sends then decide: a SID line means B2F and the session is
/// handed to Packet.Fbb in the answering role; anything else means a person and
/// they get the gateway page.
/// </para>
/// <para>
/// The protocol pumping itself lives in <see cref="FbbSessionPump"/>, shared with
/// the mailbox's forwarding, so FS answers and completion rules exist once.
/// This class supplies only what is specific to a gateway: what mail the station
/// may collect, and where accepted mail is filed.
/// </para>
/// </summary>
public sealed class RmsExchange
{
    /// <summary>How much text is buffered while deciding what the peer is.</summary>
    private const int MaximumProbeBytes = 512;

    private readonly BbsStore _store;
    private readonly string _ownCallsign;
    private readonly string _peer;
    private readonly Func<IReadOnlyList<string>>? _humanPage;

    private readonly List<byte> _probe = [];
    private readonly Dictionary<string, int> _offerNumbers = new(StringComparer.OrdinalIgnoreCase);

    private FbbSessionPump? _pump;
    private bool _decided;
    private bool _human;

    /// <param name="store">The mailbox the gateway reads and writes.</param>
    /// <param name="ownCallsign">The gateway's callsign, as advertised in the SID.</param>
    /// <param name="peerCallsign">The station that connected, from the link itself.</param>
    /// <param name="humanPage">
    /// The lines a person gets. Supplied by the caller so the gateway does not
    /// have to know about configuration or the node's command surface.
    /// </param>
    public RmsExchange(
        BbsStore store,
        string ownCallsign,
        string peerCallsign,
        Func<IReadOnlyList<string>>? humanPage = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        if (string.IsNullOrWhiteSpace(ownCallsign))
            throw new ArgumentException("The gateway callsign is required.", nameof(ownCallsign));
        if (string.IsNullOrWhiteSpace(peerCallsign))
            throw new ArgumentException("The calling station is required.", nameof(peerCallsign));

        _ownCallsign = ownCallsign.Trim().ToUpperInvariant();
        _peer = peerCallsign.Trim().ToUpperInvariant();
        _humanPage = humanPage;
    }

    /// <summary>The station on the other end, as the link reported it.</summary>
    public string Peer => _peer;

    /// <summary>True once the peer has been identified as a person.</summary>
    public bool IsHuman => _human;

    /// <summary>True when there is nothing left to send.</summary>
    public bool IsComplete => _human || _pump?.IsComplete == true;

    /// <summary>Why the session failed, when it did.</summary>
    public string? Failure => _pump?.Failure;

    /// <summary>Messages handed to the peer this session.</summary>
    public int Sent => _pump?.Sent ?? 0;

    /// <summary>Messages accepted from the peer this session.</summary>
    public int Received => _pump?.Received ?? 0;

    /// <summary>
    /// Sends the gateway's SID. A B2F client waits for it; a person sees the
    /// software identify itself and is offered the page when they type.
    /// </summary>
    public async Task<RmsUpdate> StartAsync(CancellationToken cancellationToken = default)
    {
        if (_pump is not null)
            throw new InvalidOperationException("The RMS session has already started.");

        // The answering side speaks first. Packet.Fbb owns the SID format, the
        // role handling and everything after it.
        var protocol = new FbbSession(
            new FbbSessionConfig
            {
                Role = FbbRole.Answerer,
                OwnCallsign = _ownCallsign,
                SidVersion = "1.0",
                OfferB2 = true,
            },
            Offers());

        _pump = new FbbSessionPump(protocol, new Gateway(_store, _peer, _offerNumbers));

        var output = await _pump.StartAsync(cancellationToken).ConfigureAwait(false);
        return new RmsUpdate(output, false, IsComplete, Failure);
    }

    /// <summary>Feeds bytes exactly as received, without trimming or decoding.</summary>
    public async Task<RmsUpdate> ReceiveAsync(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken = default)
    {
        if (_human) return new RmsUpdate([], true, true, null);
        if (_pump is null) await StartAsync(cancellationToken).ConfigureAwait(false);

        if (!_decided)
        {
            _probe.AddRange(data.ToArray());
            string text = Encoding.ASCII.GetString([.. _probe]);

            // Decide only on a complete line. A SID split across two I-frames
            // would otherwise look like a person typing a bracket. Silence of
            // its own is not a decision either; only an overflowing buffer is.
            bool lineComplete = text.Contains('\r') || text.Contains('\n');
            string? first = lineComplete ? FirstNonEmptyLine(text) : null;

            if (first is null)
                return _probe.Count <= MaximumProbeBytes
                    ? new RmsUpdate([], false, false, null)
                    : Human();

            if (!IsProtocolOpening(first)) return Human();

            _decided = true;
            byte[] buffered = [.. _probe];
            _probe.Clear();
            return await AdvanceAsync(buffered, cancellationToken).ConfigureAwait(false);
        }

        return await AdvanceAsync(data, cancellationToken).ConfigureAwait(false);
    }

    private async Task<RmsUpdate> AdvanceAsync(
        ReadOnlyMemory<byte> data, CancellationToken cancellationToken)
    {
        var output = await _pump!.ReceiveAsync(data, cancellationToken).ConfigureAwait(false);
        return new RmsUpdate(output, false, IsComplete, Failure);
    }

    /// <summary>
    /// Whether an opening line belongs to a B2F client. A SID is the usual
    /// case; a leading <c>;</c> is a client's comment or control line, which
    /// some send before their SID.
    /// </summary>
    private static bool IsProtocolOpening(string line)
    {
        if (line.StartsWith(';')) return true;

        try
        {
            return Sid.TryParse(line, out _);
        }
        catch (Exception)
        {
            // A malformed bracket line is a person, not a reason to fail.
            return false;
        }
    }

    private static string? FirstNonEmptyLine(string text)
    {
        foreach (string line in text.Split('\r', '\n'))
            if (line.Trim().Length > 0) return line.Trim();
        return null;
    }

    private RmsUpdate Human()
    {
        _human = true;
        _decided = true;

        var lines = new List<string>(_humanPage?.Invoke() ?? []);
        lines.Add($"73 de {_ownCallsign}");

        var chunks = lines.Select(line => Encoding.ASCII.GetBytes(line + "\r")).ToArray();
        return new RmsUpdate(chunks, true, true, null);
    }

    /// <summary>
    /// The mail this station may collect: private messages addressed to it that
    /// have not already been handed over on this link.
    /// </summary>
    private List<FbbOutboundMessage> Offers()
    {
        var offers = new List<FbbOutboundMessage>();

        // Not VisibleTo: that matches the exact callsign, and a station that
        // dials in as CALL-7 must still see mail addressed to CALL. The
        // AddressedTo check below compares base calls and is the real filter.
        foreach (var message in _store.All.OrderBy(m => m.Number))
        {
            if (message.Killed || message.Type != B2MessageType.Private) continue;
            if (message.HasBeenForwardedTo(_peer)) continue;
            if (!AddressedTo(message, _peer)) continue;

            byte[] encoded = message.ToB2().Encode();
            if (encoded.Length > FbbSessionPump.MaximumMessageBytes)
                continue;

            offers.Add(new FbbOutboundMessage
            {
                MessageType = 'P',
                From = message.From,
                AtBbs = _ownCallsign,
                To = _peer,
                Bid = message.Mid,
                Title = message.Subject,
                Body = Encoding.ASCII.GetBytes(message.Body),
                B2Object = encoded,
            });

            _offerNumbers[message.Mid] = message.Number;
        }

        return offers;
    }

    /// <summary>
    /// Whether the message names this station, ignoring the SSID: a user with a
    /// -7 mailbox still collects mail addressed to the base call.
    /// </summary>
    private static bool AddressedTo(BbsMessage message, string callsign) =>
        message.To.Concat(message.Cc).Any(address => SameStation(address, callsign));

    private static bool SameStation(string left, string right) =>
        Bare(left).Equals(Bare(right), StringComparison.OrdinalIgnoreCase);

    private static string Bare(string callsign)
    {
        int dash = callsign.IndexOf('-');
        return (dash > 0 ? callsign[..dash] : callsign).Trim();
    }

    /// <summary>The gateway's answers to the pump's application questions.</summary>
    private sealed class Gateway(
        BbsStore store, string peer, IReadOnlyDictionary<string, int> offerNumbers)
        : IFbbExchangeHost
    {
        public FsAnswer Decide(Proposal proposal)
        {
            // FS has three answers on the wire: accept, already have, and
            // defer. A defer keeps the message at the sender rather than
            // losing it because this gateway would not take it today.
            if (!FbbProposals.TryIdentity(proposal, out string? mid, out _))
                return FsAnswer.Defer;

            if (string.IsNullOrWhiteSpace(mid) || mid.Length > 80 || mid.Any(char.IsControl))
                return FsAnswer.Defer;

            if (FbbProposals.Size(proposal) > FbbSessionPump.MaximumMessageBytes)
                return FsAnswer.Defer;

            return store.ContainsMid(mid) ? FsAnswer.AlreadyHave : FsAnswer.Accept;
        }

        public async Task<FbbReceiveOutcome> ReceiveAsync(
            FbbMessageDelivered delivered, CancellationToken cancellationToken)
        {
            if (!FbbProposals.TryIdentity(delivered.Proposal, out string? mid, out string? sender))
                return FbbReceiveOutcome.Rejected;

            if (mid is null || delivered.Body.Length > FbbSessionPump.MaximumMessageBytes)
                return FbbReceiveOutcome.Rejected;

            try
            {
                // The body is authoritative; a proposal may not claim one MID
                // and deliver another, or name a different sender.
                var b2 = B2Message.Decode(delivered.Body.Span);

                if (!string.Equals(b2.Mid, mid, StringComparison.OrdinalIgnoreCase))
                    return FbbReceiveOutcome.Rejected;

                if (!string.IsNullOrWhiteSpace(sender) &&
                    !string.Equals(b2.From, sender, StringComparison.OrdinalIgnoreCase))
                    return FbbReceiveOutcome.Rejected;

                if (store.ContainsMid(mid)) return FbbReceiveOutcome.AlreadyHeld;
                if (b2.Files.Sum(file => (long)file.Content.Length) > FbbSessionPump.MaximumMessageBytes)
                    return FbbReceiveOutcome.Rejected;

                var message = BbsMessage.FromB2(b2, 0);
                var stored = await store.StoreForwardedAsync(message, peer, cancellationToken)
                    .ConfigureAwait(false);

                return stored is null ? FbbReceiveOutcome.AlreadyHeld : FbbReceiveOutcome.Stored;
            }
            catch (Exception ex) when (
                ex is ArgumentException or FormatException or InvalidDataException or OverflowException)
            {
                return FbbReceiveOutcome.Rejected;
            }
        }

        public async Task<bool> CommitAsync(string bid, CancellationToken cancellationToken)
        {
            if (!offerNumbers.TryGetValue(bid, out int number)) return false;

            return await store.MarkForwardedAsync(number, peer, cancellationToken)
                .ConfigureAwait(false);
        }
    }
}
