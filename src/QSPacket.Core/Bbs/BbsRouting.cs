using Packet.Fbb;

namespace QSPacket.Core.Bbs;

/// <summary>
/// Finding where a message must go. Forwarding and the listings both need the
/// same answer, so it is worked out in one place: two copies of this reasoning
/// would drift and a listing would promise a route forwarding does not take.
/// </summary>
public static class BbsRouting
{
    /// <summary>
    /// The home BBS of the first addressee who names one that is not this
    /// board, or empty. A message's own AT field is the caller's business: it
    /// is an explicit route and outranks anything the user list says.
    /// </summary>
    public static string HomeBoard(BbsMessage message, string boardCall, BbsUserStore? users)
    {
        if (users is null || message.Type != B2MessageType.Private) return "";

        foreach (var addressee in message.To)
        {
            string call = addressee.Split('@')[0].Trim();
            if (call.Length == 0) continue;

            var record = users.Find(call);
            if (record is null || record.HomeBbs.Length == 0) continue;

            // A home BBS naming this board means the recipient collects here.
            if (BbsCalls.SameBoard(record.HomeBbs, boardCall)) continue;

            return record.HomeBbs;
        }

        return "";
    }

    /// <summary>
    /// The configured neighbour a destination is reached through: the exact
    /// match if there is one, otherwise the only neighbour on the same base
    /// call. Two neighbours sharing a base call is ambiguous, and guessing
    /// would send mail to the wrong board, so it returns null and the caller
    /// keeps the destination as written.
    /// </summary>
    public static string? MatchPeer(string destination, IEnumerable<string>? neighbours)
    {
        if (neighbours is null) return null;

        string? byBaseCall = null;

        foreach (var peer in neighbours)
        {
            if (peer.Length == 0) continue;

            if (peer.Equals(destination, StringComparison.OrdinalIgnoreCase)) return peer;

            if (!BbsCalls.SameBoard(peer, destination)) continue;

            // A second neighbour on the same base call makes it a guess.
            if (byBaseCall is not null) return null;

            byBaseCall = peer;
        }

        return byBaseCall;
    }
}
