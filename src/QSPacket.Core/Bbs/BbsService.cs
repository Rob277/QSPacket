using System.Text;
using Packet.Fbb;
using QSPacket.Core.Node;

namespace QSPacket.Core.Bbs;

/// <summary>
/// The commands a user types once they are in the BBS.
/// <para>
/// This is the mailbox prompt every packet operator knows: <c>L</c> to list,
/// <c>R</c> to read, <c>S</c> to send, <c>K</c> to kill. The command letters
/// are the FBB ones, so a sysop coming from BPQ or FBB finds what they expect.
/// </para>
/// <para>
/// The service is deliberately free of any transport: it takes a line of input
/// and returns lines to send. That is what lets the same code serve a station
/// over RF and, later, over a telnet or web front end.
/// </para>
/// </summary>
public sealed class BbsService
{
    private readonly BbsStore _store;
    private readonly string _boardCall;
    private readonly string _boardAlias;
    private readonly Func<DateTimeOffset> _clock;

    public BbsService(
        BbsStore store,
        string boardCall,
        string boardAlias,
        Func<DateTimeOffset>? clock = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _boardCall = boardCall ?? throw new ArgumentNullException(nameof(boardCall));
        _boardAlias = boardAlias ?? "";
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// The default bulletin areas a new BBS offers. A sysop can send to any
    /// area name; these are the ones that are advertised, matching what FBB
    /// networks conventionally carry.
    /// </summary>
    public static IReadOnlyList<string> DefaultAreas { get; } =
        ["GENERAL", "SYSOP", "RADIO", "TECH", "DX", "WANTED", "SALE", "HUMOUR"];

    /// <summary>
    /// Produces the BBS banner shown when a user enters.
    /// </summary>
    public IEnumerable<string> Enter(UserSession user)
    {
        var unread = _store.UnreadFor(user.Call).Count;

        yield return "";
        yield return $"{_boardCall} packet bulletin board" +
                     (_boardAlias.Length > 0 ? $" ({_boardAlias})" : "");
        yield return $"{user.Call} last connected — you have {unread} new message(s).";
        yield return "";
        yield return "Commands: L list, R read, S send, K kill, H help, B bye";
        yield return "";
    }

    /// <summary>
    /// Help, as a user sees it.
    /// </summary>
    public IEnumerable<string> Help()
    {
        yield return "";
        yield return "  L [n]        list messages (n = last n only)";
        yield return "  LM           list messages addressed to you";
        yield return "  LN           list new messages only";
        yield return "  R <n>        read message number n";
        yield return "  RM           read all new messages addressed to you";
        yield return "  S <call>     send a personal message";
        yield return "  SB <area>    send a bulletin to an area";
        yield return $"  Areas        {string.Join(", ", DefaultAreas)}";
        yield return "  K <n>        kill (delete) a message you sent";
        yield return "  A            list the areas in use";
        yield return "  H            this help";
        yield return "  B            leave the BBS";
        yield return "";
    }

    /// <summary>
    /// Result of handling one line. Returned rather than written directly so a
    /// test can assert on it without a transport.
    /// </summary>
    public sealed class Reply
    {
        /// <summary>Lines to send to the user.</summary>
        public List<string> Lines { get; } = [];

        /// <summary>True when the user should leave the BBS.</summary>
        public bool Leave { get; set; }

        /// <summary>
        /// Set when the BBS wants to start composing a message. The caller
        /// collects the rest of the message from the user and calls back.
        /// </summary>
        public ComposerRequest? Compose { get; set; }
    }

    /// <summary>Asks the caller to collect a message body from the user.</summary>
    public sealed class ComposerRequest
    {
        public required B2MessageType Type { get; init; }
        public required string To { get; init; }
        public string Subject { get; init; } = "";
    }

    /// <summary>
    /// Handles one command line from a user in the BBS.
    /// </summary>
    public Reply Handle(string line, UserSession user)
    {
        var reply = new Reply();
        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        if (parts.Length == 0)
        {
            AddStatus(reply, user);
            return reply;
        }

        string command = parts[0].ToUpperInvariant();


        switch (command)
        {
            case "L" or "LIST":
                List(reply, user, parts);
                break;

            case "LM":
                ListPersonal(reply, user);
                break;

            case "LN":
                ListNew(reply, user);
                break;

            case "R" or "READ":
                Read(reply, user, parts);
                break;

            case "RM":
                ReadNew(reply, user);
                break;

            case "S" or "SEND":
                BeginSend(reply, parts, isBulletin: false);
                break;

            case "SB":
                BeginSend(reply, parts, isBulletin: true);
                break;

            case "KH":
                KillForSysop(reply, user, parts);
                break;

            case "KL":
                ListKilled(reply, user);
                break;

            case "LL":
                ListAll(reply, user);
                break;

            case "K" or "KILL":
                Kill(reply, user, parts);
                break;

            case "A" or "AREAS":
                Areas(reply);
                break;

            case "H" or "HELP" or "?":
                foreach (var l in Help()) reply.Lines.Add(l);
                break;

            case "B" or "BYE" or "Q" or "QUIT":
                reply.Lines.Add($"{_boardCall} BBS out.");
                reply.Leave = true;
                break;

            default:
                reply.Lines.Add($"Unknown command: {parts[0]}. Type H for help.");
                break;
        }

        return reply;
    }
    // ------------------------------------------------------------- commands

    private void List(Reply reply, UserSession user, string[] parts)
    {
        var messages = _store.VisibleTo(user.Call);

        // An optional count limits the listing to the newest n.
        if (parts.Length > 1 && int.TryParse(parts[1], out int limit) && limit > 0)
            messages = messages.Take(limit).ToList();

        if (messages.Count == 0)
        {
            reply.Lines.Add("No messages.");
            AddStatus(reply, user);
            return;
        }

        reply.Lines.Add("");
        reply.Lines.Add("  Num   Date              Type     From       To             R Subject");
        reply.Lines.Add("  " + new string('-', 72));

        foreach (var m in messages)
            reply.Lines.Add("  " + m.Summary(user.Call));

        AddStatus(reply, user);
    }

    private void ListPersonal(Reply reply, UserSession user)
    {
        var messages = _store.VisibleTo(user.Call)
            .Where(m => m.Type == B2MessageType.Private && m.Involves(user.Call))
            .ToList();

        if (messages.Count == 0)
        {
            reply.Lines.Add($"No personal messages for {user.Call}.");
            AddStatus(reply, user);
            return;
        }

        reply.Lines.Add("");
        foreach (var m in messages)
            reply.Lines.Add("  " + m.Summary(user.Call));

        AddStatus(reply, user);
    }

    private void ListNew(Reply reply, UserSession user)
    {
        var messages = _store.UnreadFor(user.Call);

        if (messages.Count == 0)
        {
            reply.Lines.Add("No new messages.");
            AddStatus(reply, user);
            return;
        }

        reply.Lines.Add("");
        foreach (var m in messages)
            reply.Lines.Add("  " + m.Summary(user.Call));

        AddStatus(reply, user);
    }

    private void Read(Reply reply, UserSession user, string[] parts)
    {
        if (parts.Length < 2 || !int.TryParse(parts[1], out int number))
        {
            reply.Lines.Add("Usage: R <message number>");
            return;
        }

        var message = _store.Find(number);

        if (message is null)
        {
            reply.Lines.Add($"No message number {number}.");
            return;
        }

        if (message.Killed)
        {
            reply.Lines.Add($"Message {number} has been killed.");
            return;
        }

        // A private message is for its sender, its addressees and its copies.
        // Anyone else asking for it is told nothing beyond that it is private.
        if (message.Type == B2MessageType.Private && !message.Involves(user.Call))
        {
            reply.Lines.Add($"Message {number} is private.");
            return;
        }

        reply.Lines.Add("");
        reply.Lines.Add($"Message  : {message.Number}");
        reply.Lines.Add($"From     : {message.From}");
        reply.Lines.Add($"To       : {string.Join(", ", message.To)}");
        if (message.Cc.Count > 0)
            reply.Lines.Add($"Copy to  : {string.Join(", ", message.Cc)}");
        reply.Lines.Add($"Subject  : {message.Subject}");
        reply.Lines.Add($"Date     : {message.Date}");
        reply.Lines.Add($"Type     : {message.Type}");
        reply.Lines.Add("");

        foreach (var bodyLine in SplitBody(message.Body))
            reply.Lines.Add($"  {bodyLine}");

        reply.Lines.Add("");

        // Reading is what marks a message read, so this happens here rather
        // than in the list, which is what a real BBS does — scrolling past a
        // message does not mean you read it.
        //
        // The mark is written synchronously so a test (or a station reading a
        // message and immediately disconnecting) cannot race the write.
        _store.MarkReadAsync(message.Number, user.Call).GetAwaiter().GetResult();
    }

    private void ReadNew(Reply reply, UserSession user)
    {
        var messages = _store.UnreadFor(user.Call);
        if (messages.Count == 0)
        {
            reply.Lines.Add("No new messages.");
            return;
        }

        foreach (var m in messages)
            Read(reply, user, ["R", m.Number.ToString()]);
    }

    private void BeginSend(Reply reply, string[] parts, bool isBulletin)
    {
        string usage = isBulletin ? "Usage: SB <area>" : "Usage: S <callsign>";

        if (parts.Length < 2)
        {
            reply.Lines.Add(usage);
            return;
        }

        string destination = parts[1].ToUpperInvariant();

        // Anything after the destination is taken as the subject, which is how
        // FBB lets you send in one line: S GB7ABC Hello there
        string subject = parts.Length > 2 ? string.Join(' ', parts[2..]) : "";

        reply.Compose = new ComposerRequest
        {
            Type = isBulletin ? B2MessageType.Bulletin : B2MessageType.Private,
            To = destination,
            Subject = subject,
        };

        if (isBulletin)
        {
            bool known = DefaultAreas.Contains(destination, StringComparer.OrdinalIgnoreCase) ||
                         _store.Areas.Contains(destination, StringComparer.OrdinalIgnoreCase);

            if (!known)
                reply.Lines.Add($"{destination} is not a known area; sending anyway.");
        }
    }

    private void Kill(Reply reply, UserSession user, string[] parts)
    {
        if (parts.Length < 2 || !int.TryParse(parts[1], out int number))
        {
            reply.Lines.Add("Usage: K <message number>");
            return;
        }

        var message = _store.Find(number);

        if (message is null)
        {
            reply.Lines.Add($"No message number {number}.");
            return;
        }

        // Only the sender may kill a message. Letting anyone delete anything
        // would make the mailbox useless on a shared network.
        if (!string.Equals(message.From, user.Call, StringComparison.OrdinalIgnoreCase))
        {
            reply.Lines.Add($"Message {number} was not sent by you, so it cannot be killed.");
            return;
        }

        if (message.Killed)
        {
            reply.Lines.Add($"Message {number} is already killed.");
            return;
        }

        _store.KillAsync(number).GetAwaiter().GetResult();
        reply.Lines.Add($"Message {number} killed.");
    }

    private void KillForSysop(Reply reply, UserSession user, string[] parts)
    {
        if (user.Role != UserRole.Sysop)
        {
            reply.Lines.Add("KH is a sysop command. Use K to kill your own messages.");
            return;
        }
        if (parts.Length < 2 || !int.TryParse(parts[1], out int number))
        {
            reply.Lines.Add("Usage: KH <message number>");
            return;
        }
        var message = _store.Find(number);
        if (message is null) { reply.Lines.Add($"No message number {number}."); return; }
        if (message.Killed) { reply.Lines.Add($"Message {number} is already killed."); return; }
        _store.KillAsync(number).GetAwaiter().GetResult();
        reply.Lines.Add($"Message {number} killed by sysop.");
    }

    private void ListKilled(Reply reply, UserSession user)
    {
        if (user.Role != UserRole.Sysop) { reply.Lines.Add("KL is a sysop command."); return; }
        var killed = _store.All.Where(m => m.Killed).ToList();
        if (killed.Count == 0) { reply.Lines.Add("No killed messages."); return; }
        reply.Lines.Add("Killed messages:");
        foreach (var m in killed) reply.Lines.Add("  " + m.Summary(user.Call));
    }

    private void ListAll(Reply reply, UserSession user)
    {
        if (user.Role != UserRole.Sysop) { reply.Lines.Add("LL is a sysop command."); return; }
        var all = _store.All;
        if (all.Count == 0) { reply.Lines.Add("No messages."); return; }
        reply.Lines.Add("All messages (sysop view):");
        reply.Lines.Add("  Num   Date              Type     From       To             R K Subject");
        reply.Lines.Add("  " + new string('-', 78));
        foreach (var m in all)
        {
            string killed = m.Killed ? "X" : "-";
            reply.Lines.Add("  " + m.Summary(user.Call).PadRight(72).Substring(0, 72) + " " + killed);
        }
    }

    private void Areas(Reply reply)
    {
        var used = _store.Areas;

        reply.Lines.Add("");
        reply.Lines.Add("Standard areas : " + string.Join(", ", DefaultAreas));
        reply.Lines.Add("Areas in use   : " + (used.Count == 0 ? "(none)" : string.Join(", ", used)));
        reply.Lines.Add("");
    }

    // -------------------------------------------------------------- sending

    /// <summary>
    /// Completes a message the user has composed and stores it.
    /// </summary>
    /// <returns>Lines to send back, and whether the message was stored.</returns>
    public async Task<(List<string> Lines, bool Stored)> CompleteMessageAsync(
        ComposerRequest request,
        string from,
        string subject,
        string body,
        CancellationToken cancellationToken = default)
    {
        var lines = new List<string>();

        if (subject.Trim().Length == 0)
        {
            lines.Add("Message abandoned: no subject.");
            return (lines, false);
        }

        if (body.Trim().Length == 0)
        {
            lines.Add("Message abandoned: empty body.");
            return (lines, false);
        }

        var message = new BbsMessage
        {
            Type = request.Type,
            From = from.ToUpperInvariant(),
            To = [request.To],
            Subject = subject.Trim(),
            Body = NormaliseBody(body),
        };

        await _store.StoreAsync(message, cancellationToken).ConfigureAwait(false);

        lines.Add($"Message {message.Number} stored" +
                  (request.Type == B2MessageType.Bulletin
                      ? $" in {request.To}."
                      : $" for {request.To}."));

        return (lines, true);
    }

    // ---------------------------------------------------------------- helpers

    private void AddStatus(Reply reply, UserSession user)
    {
        int unread = _store.UnreadFor(user.Call).Count;
        int total = _store.Count;

        reply.Lines.Add("");
        reply.Lines.Add($"{total} message(s), {unread} new for you.");
    }

    /// <summary>
    /// Splits a stored body into lines, normalising whatever line endings it
    /// arrived with. A message from another BBS may use any of them.
    /// </summary>
    private static IEnumerable<string> SplitBody(string body)
    {
        var lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var line in lines)
            yield return line;
    }

    /// <summary>
    /// Puts a body into the form the store keeps: CR-terminated lines, with a
    /// trailing CR so the message always ends cleanly on the wire.
    /// </summary>
    private static string NormaliseBody(string body)
    {
        var lines = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var sb = new StringBuilder();

        foreach (var line in lines)
        {
            // A single dot on its own ends the message, which is how the
            // composer signals completion; it never reaches the store.
            if (line.Trim() == ".") break;
            sb.Append(line).Append('\r');
        }

        return sb.ToString();
    }
}
