using Packet.Fbb;

namespace QSPacket.Core.Bbs;

/// <summary>
/// A message held in the BBS.
/// <para>
/// This is the BBS's own record: the FBB fields that travel on the wire when a
/// message is forwarded, plus the local bookkeeping a mailbox needs — a
/// sequence number, when it was stored, and who has read it.
/// </para>
/// </summary>
public sealed class BbsMessage
{
    /// <summary>
    /// The BBS's own sequence number for this message. This is what a user
    /// types to read or kill it, so it is per-boards and never reused.
    /// </summary>
    public int Number { get; set; }

    /// <summary>
    /// The FBB message ID: <c>&lt;sequence&gt;_&lt;board&gt;</c>, unique across
    /// the network. Assigned when the message is created.
    /// </summary>
    public string Mid { get; set; } = "";

    /// <summary>Private (personal) or Bulletin (addressed to an area).</summary>
    public B2MessageType Type { get; set; } = B2MessageType.Private;

    /// <summary>The originating station's callsign.</summary>
    public string From { get; set; } = "";

    /// <summary>
    /// Recipients. For a private message this is the addressee; for a bulletin
    /// it is the area (e.g. GENERAL). FBB allows several.
    /// </summary>
    public List<string> To { get; set; } = [];

    /// <summary>Copy recipients, for a private message.</summary>
    public List<string> Cc { get; set; } = [];

    /// <summary>
    /// The BBS a message is addressed to (<c>S M0ABC @ GB7XYZ</c>), empty when
    /// it is for this board alone. Forwarding uses it as the route: a message
    /// addressed to another BBS is offered only to the peer that is that BBS,
    /// and held until one is configured.
    /// </summary>
    public string AtBbs { get; set; } = "";

    public string Subject { get; set; } = "";

    /// <summary>The message text, as typed. Lines end with CR.</summary>
    public string Body { get; set; } = "";

    /// <summary>
    /// Files carried with the message. B2F transports them as <c>File:</c>
    /// blocks inside the same object, and Winlink clients attach forms and
    /// photographs this way, so dropping them would silently maul the mail.
    /// </summary>
    public List<BbsAttachment> Attachments { get; set; } = [];

    /// <summary>When the message was stored, in the BBS's own time.</summary>
    public DateTimeOffset StoredAt { get; set; } = DateTimeOffset.UtcNow;

    /// <summary>The date line the message carries, as it will be forwarded.</summary>
    public string Date { get; set; } = "";

    /// <summary>
    /// The callsigns that have read this message. Used for the "read" marker in
    /// a listing, which is what tells a user what they have already seen.
    /// </summary>
    public List<string> ReadBy { get; set; } = [];

    /// <summary>
    /// Legacy global forwarding flag. Retained for existing stores and callers;
    /// it does not imply delivery to any particular peer.
    /// </summary>
    public bool Forwarded { get; set; }

    /// <summary>The peer from which this message was received, if known.</summary>
    public string? IngressPeer { get; set; }

    /// <summary>Peers for which forwarding has completed successfully.</summary>
    public List<string> ForwardedTo { get; set; } = [];

    /// <summary>Whether forwarding to this peer has completed.</summary>
    public bool HasBeenForwardedTo(string peer) =>
        ForwardedTo.Any(p => string.Equals(p, peer, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// True for a message that has been killed. Kept rather than deleted
    /// outright so a listing can show it is gone without renumbering.
    /// </summary>
    public bool Killed { get; set; }

    /// <summary>The bulletin area, when this is a bulletin. Empty otherwise.</summary>
    public string Area => Type == B2MessageType.Bulletin && To.Count > 0 ? To[0] : "";

    /// <summary>True when this message is addressed to (or from) a callsign.</summary>
    public bool Involves(string callsign) =>
        string.Equals(From, callsign, StringComparison.OrdinalIgnoreCase) ||
        To.Any(t => string.Equals(t, callsign, StringComparison.OrdinalIgnoreCase)) ||
        Cc.Any(c => string.Equals(c, callsign, StringComparison.OrdinalIgnoreCase));

    public bool HasBeenReadBy(string callsign) =>
        ReadBy.Any(r => string.Equals(r, callsign, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Converts to the FBB wire form, for forwarding to another BBS.
    /// </summary>
    public B2Message ToB2() => new()
    {
        Mid = Mid,
        Type = Type,
        From = From,
        // B2F has no AT field, so Winlink-style peers carry the hierarchy in the
        // addressee itself: CALL@BBS. FBB's own FA proposal carries the same
        // route as a separate field instead - see BbsForwardingService.
        To = AtBbs.Length > 0
            ? [.. To.Take(1).Select(to => $"{to}@{AtBbs}"), .. To.Skip(1)]
            : [.. To],
        Cc = [.. Cc],
        Subject = Subject,
        Body = System.Text.Encoding.ASCII.GetBytes(ToCrLf(Body)),
        Date = ToB2Date(Date),
        Mbo = "",
        Files = [.. Attachments.Select(a => new B2Attachment(a.Name, a.Content))],
    };

    /// <summary>
    /// Creates a stored message from an FBB message received from another BBS.
    /// </summary>
    public static BbsMessage FromB2(B2Message b2, int number) => FromB2Core(b2, number);

    private static BbsMessage FromB2Core(B2Message b2, int number)
    {
        // A hierarchical addressee (CALL@BBS) is kept as an address plus a
        // route, so this board can forward it on without knowing the syntax.
        var to = new List<string>();
        string atBbs = "";

        foreach (string address in b2.To)
        {
            int at = address.LastIndexOf('@');

            // CALL@BBS is FBB's hierarchy and travels as an address plus a
            // route. user@example.com is an internet address, not a BBS, and
            // splitting it would turn one address into a station called
            // "user" bound for a board called "example.com".
            if (at > 0 && at < address.Length - 1 &&
                LooksLikeCallsign(address[..at]) && LooksLikeCallsign(address[(at + 1)..]))
            {
                to.Add(address[..at]);
                if (atBbs.Length == 0) atBbs = address[(at + 1)..];
            }
            else
            {
                to.Add(address);
            }
        }

        return new BbsMessage
        {
            Number = number,
            Mid = b2.Mid,
            Type = b2.Type,
            From = b2.From ?? "",
            To = to,
            Cc = [.. b2.Cc],
            AtBbs = atBbs,
            Subject = b2.Subject ?? "",
            Body = ToCr(System.Text.Encoding.ASCII.GetString(b2.Body.Span)),
            Date = b2.Date ?? "",
            StoredAt = DateTimeOffset.UtcNow,
            Attachments = [.. b2.Files.Select(f => new BbsAttachment(f.Name, f.Content.ToArray()))],
        };
    }

    /// <summary>
    /// B2 carries CRLF lines; the mailbox stores the CR an operator's terminal
    /// produces. A body sent with bare CR is not the same message to a Winlink
    /// client, which splits on CRLF.
    /// </summary>
    private static string ToCrLf(string body) =>
        body.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", "\r\n");

    /// <summary>The mailbox's own line ending, whatever the sender used.</summary>
    private static string ToCr(string body) =>
        body.Replace("\r\n", "\r").Replace('\n', '\r');

    /// <summary>
    /// B2F writes dates as <c>yyyy/mm/dd hh:mm</c>. The store keeps
    /// <c>yyyy-MM-dd HH:mm:ss</c>; a Winlink client parses the former.
    /// </summary>
    private static string ToB2Date(string date)
    {
        return System.DateTime.TryParse(
            date, System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.None, out var parsed)
            ? parsed.ToString("yyyy/MM/dd HH:mm", System.Globalization.CultureInfo.InvariantCulture)
            : date;
    }

    /// <summary>
    /// Whether an address has the shape of an amateur callsign or BBS name.
    /// Deliberately loose (a digit and a letter, no punctuation), because the
    /// point is only to tell CALL@BBS apart from an internet address.
    /// </summary>
    private static bool LooksLikeCallsign(string address)
    {
        if (address.Length is 0 or > 12) return false;

        bool digit = false, letter = false;

        foreach (char c in address)
        {
            if (char.IsAsciiDigit(c)) digit = true;
            else if (char.IsAsciiLetter(c)) letter = true;
            else if (c != '-') return false;
        }

        return digit && letter;
    }

    /// <summary>
    /// A one-line summary, as a listing shows it. <paramref name="viaBbs"/> is
    /// a board the message will travel through without naming it itself, such
    /// as a recipient's home BBS; it is shown, never stored.
    /// </summary>
    public string Summary(string reader, string viaBbs = "") =>
        $"{Number,5} {Date} {Type,-8} {Truncate(From, 10),-10} " +
        $"{Truncate(AddressedTo(viaBbs), 14),-14} {(HasBeenReadBy(reader) ? "R" : " ")} {Subject}";

    /// <summary>
    /// The addressee with the board it is reached at. A board supplied for
    /// display wins, because it is the resolved one (the peer its SSID actually
    /// matches); the stored route is the fallback when the caller has none.
    /// </summary>
    public string AddressedTo(string viaBbs = "") =>
        viaBbs.Length > 0 ? $"{ToSummary}@{viaBbs}"
        : AtBbs.Length > 0 ? $"{ToSummary}@{AtBbs}"
        : ToSummary;

    /// <summary>Who this message is addressed to, for display.</summary>
    public string ToSummary => To.Count switch
    {
        0 => "",
        1 => To[0],
        _ => To[0] + $"+{To.Count - 1}",
    };

    private static string Truncate(string value, int length) =>
        value.Length <= length ? value : value[..(length - 1)] + "…";

    public override string ToString() =>
        $"{Number} {Type} from {From} to {ToSummary}: {Subject}";
}

/// <summary>A file travelling with a message, exactly as B2F carries it.</summary>
public sealed record BbsAttachment(string Name, byte[] Content);
