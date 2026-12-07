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

    public string Subject { get; set; } = "";

    /// <summary>The message text, as typed. Lines end with CR.</summary>
    public string Body { get; set; } = "";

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
        To = [.. To],
        Cc = [.. Cc],
        Subject = Subject,
        Body = System.Text.Encoding.ASCII.GetBytes(Body),
        Date = Date,
        Mbo = "",
    };

    /// <summary>
    /// Creates a stored message from an FBB message received from another BBS.
    /// </summary>
    public static BbsMessage FromB2(B2Message b2, int number) => new()
    {
        Number = number,
        Mid = b2.Mid,
        Type = b2.Type,
        // The FBB type marks these three optional, but a stored message always
        // carries them: a listing and a forward both assume a value.
        From = b2.From ?? "",
        To = [.. b2.To],
        Cc = [.. b2.Cc],
        Subject = b2.Subject ?? "",
        Body = System.Text.Encoding.ASCII.GetString(b2.Body.Span),
        Date = b2.Date ?? "",
        StoredAt = DateTimeOffset.UtcNow,
    };

    /// <summary>A one-line summary, as a listing shows it.</summary>
    public string Summary(string reader) =>
        $"{Number,5} {Date} {Type,-8} {Truncate(From, 10),-10} " +
        $"{Truncate(ToSummary, 14),-14} {(HasBeenReadBy(reader) ? "R" : " ")} {Subject}";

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
