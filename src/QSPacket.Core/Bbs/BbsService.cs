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

    /// <summary>The mailbox this BBS owns, for services that share it.</summary>
    public BbsStore Store => _store;

    /// <summary>
    /// The day counters, or null when the node runs without them. Set once by
    /// the host after the service is built, so a stored message is counted in
    /// the one place a message is accepted rather than in every caller.
    /// </summary>
    public StatisticsStore? Statistics { get; set; }
    private readonly string _boardCall;
    private readonly string _boardAlias;
    private readonly Func<DateTimeOffset> _clock;
    private readonly BbsUserStore? _users;
    private readonly Func<IReadOnlyList<string>>? _neighbours;

    /// <summary>
    /// Details still being asked for, per caller. <c>Chain</c> marks the
    /// first-visit run of questions; a single question (N, Q, Z, Home typed on
    /// their own) ends as soon as it is answered.
    /// </summary>
    private readonly Dictionary<string, (ProfileField Field, bool Chain)> _asking =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The password exchange a caller is in: signing in, or choosing a new one.
    /// Kept apart from the profile questions because a password is never shown
    /// back and never stored as typed.
    /// </summary>
    private readonly Dictionary<string, (PasswordStep Step, int Failures)> _passwordWaits =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Callers refused at the door for a block. Kept so every later line is
    /// refused too: a blocked station must not reach a command by typing one
    /// after the refusal.
    /// </summary>
    private readonly HashSet<string> _refused = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Wrong mailbox passwords allowed before the caller is put out.</summary>
    public const int MaximumPasswordAttempts = 3;

    /// <summary>What a line typed at the password prompt means.</summary>
    private enum PasswordStep
    {
        /// <summary>Answering the prompt on entry.</summary>
        Login,

        /// <summary>Choosing a new password, or clearing it.</summary>
        Set,
    }

    public BbsService(
        BbsStore store,
        string boardCall,
        string boardAlias,
        Func<DateTimeOffset>? clock = null,
        BbsUserStore? users = null,
        Func<IReadOnlyList<string>>? neighbours = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _boardCall = boardCall ?? throw new ArgumentNullException(nameof(boardCall));
        _boardAlias = boardAlias ?? "";
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _users = users;
        _neighbours = neighbours;
    }

    /// <summary>The first-visit questions, in the order a new caller answers them.</summary>
    private enum ProfileField
    {
        Name,
        Qth,
        Zip,
        HomeBbs,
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
        // A blocked call sign is turned away before the password or the
        // first-visit questions: a block is the sysop's decision and there is
        // nothing a caller can type to undo it. A sysop is never blocked out.
        var known = _users?.Find(user.Call);

        if (UserDirectory.IsRefused(known, user.Role == UserRole.Sysop))
        {
            lock (_refused) _refused.Add(user.Call);

            yield return "";
            yield return UserDirectory.Refusal(_boardCall, known!);
            yield break;
        }

        lock (_refused) _refused.Remove(user.Call);

        // A caller who set a mailbox password answers it before anything else.
        // The board holds a hash, never the password, so a copied user list
        // cannot be replayed.
        if (known is not null && BbsPassword.IsHash(known.PasswordHash))
        {
            lock (_passwordWaits) _passwordWaits[user.Call] = (PasswordStep.Login, 0);

            yield return "";
            yield return $"{_boardCall} packet bulletin board" +
                         (_boardAlias.Length > 0 ? $" ({_boardAlias})" : "");
            yield return "This mailbox has a password. Type it to continue.";
            yield return "Password (the node will not repeat it):";
            yield break;
        }

        foreach (var line in EnterLines(user)) yield return line;
    }

    private IEnumerable<string> EnterLines(UserSession user)
    {
        var unread = _store.UnreadFor(user.Call).Count;

        yield return "";
        yield return $"{_boardCall} packet bulletin board" +
                     (_boardAlias.Length > 0 ? $" ({_boardAlias})" : "");

        // A first visit asks what a BPQ mailbox asks: who you are, and where
        // your mail should go. Without a name, a personal message is only an
        // address; without a home BBS, it cannot be routed onward.
        if (_users is not null)
        {
            var record = _users.Touch(user.Call, _clock());

            if (record.Name.Length == 0)
            {
                lock (_asking) _asking[user.Call] = (ProfileField.Name, true);

                yield return "";
                yield return "First visit: a few details so mail can reach you.";
                yield return PromptFor(ProfileField.Name);
                yield return $"You have {unread} new message(s).";
                yield return "";
                yield break;
            }

            // A return visit is data too. Without this the count only moves when
            // the caller happens to change a profile field.
            _users.Save();
        }

        yield return $"{user.Call} last connected — you have {unread} new message(s).";
        yield return "";
        yield return "Commands: L list, R read, S send, K kill, H help, B bye";
        yield return "";
    }

    private static string PromptFor(ProfileField field) => field switch
    {
        ProfileField.Name => "Your name, please:",
        ProfileField.Qth => "Your QTH (town or locator), or blank to skip:",
        ProfileField.Zip => "ZIP or postcode, or blank to skip:",
        ProfileField.HomeBbs => "Home BBS for your mail, or blank to leave it here:",
        _ => "",
    };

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
        yield return "  SP <call>    the same, as FBB spells it";
        yield return "  SB <area>    send a bulletin to an area";
        yield return "  SR <n>       reply to message n";
        yield return "  LN           list only new messages";
        yield return "";
        yield return "Your details:";
        yield return "  N [name]     set your name (asked if you give none, 12 characters)";
        yield return "  Q [qth]      set your QTH";
        yield return "  Z [zip]      set your ZIP or postcode";
        yield return "  HOME [bbs]   set the BBS your mail is routed through; . clears it";
        yield return "  U            show what this board holds about you";
        yield return "  PW           set or clear the password for your mailbox profile";
        yield return "  I            this mailbox: callsign, areas, counts";
        yield return "  S <call> @ <bbs>   send through another board";
        yield return $"  Areas        {string.Join(", ", DefaultAreas)}";
        yield return "  K <n>        kill (delete) a message you sent";
        yield return "  A            list the areas in use";
        yield return "  WP [n|call]  White Pages: who is listed here, or one call";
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

        /// <summary>The BBS the message is addressed to, when it names one.</summary>
        public string AtBbs { get; init; } = "";

        public string Subject { get; init; } = "";
    }

    /// <summary>
    /// Handles one command line from a user in the BBS.
    /// </summary>
    public Reply Handle(string line, UserSession user)
    {
        var reply = new Reply();

        // A refused caller gets the same sentence whatever is typed, and is
        // asked to leave, so no command is reachable through a block.
        bool refused;
        lock (_refused) refused = _refused.Contains(user.Call);

        if (refused)
        {
            reply.Lines.Add(UserDirectory.Refusal(_boardCall, _users?.Find(user.Call) ?? new BbsUserRecord()));
            reply.Leave = true;
            return reply;
        }

        (PasswordStep Step, int Failures) waiting;
        bool passwordPending;

        lock (_passwordWaits) passwordPending = _passwordWaits.TryGetValue(user.Call, out waiting);

        // A caller at the password prompt has every line taken as the password,
        // including one that looks like a command.
        if (passwordPending) return AnswerPassword(user, waiting, line.Trim());

        var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);

        // A caller still answering the first-visit questions has every line
        // taken as an answer, including one that looks like a command.
        (ProfileField Field, bool Chain) asking;
        bool answerPending;

        lock (_asking) answerPending = _asking.TryGetValue(user.Call, out asking);

        if (answerPending)
        {
            AnswerProfile(reply, user, asking.Field, asking.Chain, line.Trim());
            return reply;
        }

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

            // BPQ's own letters: N for name, Q for QTH, Z for ZIP. They are
            // the ones an operator already knows, so they come first, and the
            // spelled-out forms are kept for anyone reading our help.
            case "N" or "NAME":
                SetProfile(reply, user, ProfileField.Name, Rest(line));
                break;

            case "Q" or "QTH":
                SetProfile(reply, user, ProfileField.Qth, Rest(line));
                break;

            case "Z" or "ZIP" or "POSTCODE":
                SetProfile(reply, user, ProfileField.Zip, Rest(line));
                break;

            case "HOME" or "HOMEBBS":
                SetProfile(reply, user, ProfileField.HomeBbs, Rest(line));
                break;

            case "R" or "READ":
                Read(reply, user, parts);
                break;

            case "RM":
                ReadNew(reply, user);
                break;

            case "S" or "SEND" or "SP":
                BeginSend(reply, parts, isBulletin: false);
                break;

            case "SR" or "REPLY":
                BeginReply(reply, user, parts);
                break;

            case "I" or "INFO":
                Info(reply, user);
                break;

            case "U" or "USER":
                ShowUser(reply, user);
                break;

            case "PW" or "PASSWORD":
                BeginPasswordChange(reply, user);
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

            // The White Pages: one page at a time, so a slow link is never flooded
            // and a caller is never held in a P/N prompt they cannot leave.
            case "WP" or "WHITE":
                White(reply, parts);
                break;

            case "H" or "HELP" or "?":
                foreach (var l in Help()) reply.Lines.Add(l);
                break;

            case "B" or "BYE" or "QUIT":
                lock (_passwordWaits) _passwordWaits.Remove(user.Call);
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
            reply.Lines.Add("  " + m.Summary(user.Call, RouteFor(m)));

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
            reply.Lines.Add("  " + m.Summary(user.Call, RouteFor(m)));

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
            reply.Lines.Add("  " + m.Summary(user.Call, RouteFor(m)));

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
        // A home-routed message carries no stored route: the sender only wrote
        // a callsign. Show where it will travel without rewriting the address.
        string via = RouteFor(message);

        reply.Lines.Add($"To       : {string.Join(", ", message.To)}" +
                        (via.Length > 0 ? $" @ {via}" : ""));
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

    /// <summary>
    /// Bulletins a station may see. The NETLOG application shows these to a
    /// station that wants the news without learning mail commands.
    /// </summary>
    public IReadOnlyList<BbsMessage> BulletinsFor(string callsign) =>
        _store.VisibleTo(callsign)
            .Where(message => message.Type == B2MessageType.Bulletin)
            .ToList();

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

        // An addressee may name the BBS it is reached through, in the FBB and
        // BPQ form: S M0ABC @ GB7XYZ. That @BBS is the route forwarding uses.
        string atBbs = "";
        int rest = 2;

        if (parts.Length >= 4 && parts[2] == "@")
        {
            atBbs = parts[3].ToUpperInvariant();
            rest = 4;
        }
        else if (parts.Length >= 3 && parts[2].Length > 1 && parts[2][0] == '@')
        {
            atBbs = parts[2][1..].ToUpperInvariant();
            rest = 3;
        }
        else if (destination.Contains('@'))
        {
            int at = destination.LastIndexOf('@');
            atBbs = destination[(at + 1)..];
            destination = destination[..at];
        }

        // Anything after the destination is taken as the subject, which is how
        // FBB lets you send in one line: S GB7ABC Hello there
        string subject = parts.Length > rest ? string.Join(' ', parts[rest..]) : "";

        reply.Compose = new ComposerRequest
        {
            Type = isBulletin ? B2MessageType.Bulletin : B2MessageType.Private,
            To = destination,
            AtBbs = atBbs,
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
        foreach (var m in killed) reply.Lines.Add("  " + m.Summary(user.Call, RouteFor(m)));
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
            reply.Lines.Add("  " + m.Summary(user.Call, RouteFor(m)).PadRight(72).Substring(0, 72) + " " + killed);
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

        // The directory's rules apply here, at the one place a message is kept,
        // so a limit cannot be dodged by another entry to the board.
        var sender = _users?.Find(from);
        bool isSysop = false;

        if (UserDirectory.IsRefused(sender, isSysop))
        {
            lines.Add(UserDirectory.Refusal(_boardCall, sender!));
            return (lines, false);
        }

        if (request.Type == B2MessageType.Private)
        {
            var recipient = _users?.Find(request.To);
            int held = _store.VisibleTo(request.To)
                .Count(m => !m.Killed && m.Type == B2MessageType.Private && m.To.Contains(request.To, StringComparer.OrdinalIgnoreCase));

            if (!UserDirectory.HasRoom(recipient, held))
            {
                lines.Add(UserDirectory.Full(request.To, recipient!.MaxHeld));
                return (lines, false);
            }
        }

        if (!UserDirectory.TryCountSend(sender, _clock(), out string? refusal))
        {
            lines.Add(refusal!);
            return (lines, false);
        }

        var message = new BbsMessage
        {
            Type = request.Type,
            From = from.ToUpperInvariant(),
            To = [request.To],
            AtBbs = request.AtBbs,
            Subject = subject.Trim(),
            Body = NormaliseBody(body),
        };

        await _store.StoreAsync(message, cancellationToken).ConfigureAwait(false);

        // Only what is left on the shelf counts: a read or a reply is not a new
        // message, and the numbers carry no text.
        Statistics?.RecordMessage(left: true, _clock());

        // The counter belongs to the file, so a restart does not hand the caller
        // a fresh day.
        if (sender is not null) _users?.Save();

        lines.Add($"Message {message.Number} stored" +
                  (request.Type == B2MessageType.Bulletin
                      ? $" in {AtSummary(request.To, request.AtBbs)}."
                      : $" for {AtSummary(request.To, request.AtBbs)}."));

        return (lines, true);
    }

    /// <summary>What the mailbox is and what it holds, for a station arriving.</summary>
    private void Info(Reply reply, UserSession user)
    {
        reply.Lines.Add("");
        reply.Lines.Add($"{_boardCall}" + (_boardAlias.Length > 0 ? $" ({_boardAlias})" : "") + " mailbox");
        reply.Lines.Add($"Messages : {_store.Count} held, {_store.UnreadFor(user.Call).Count} new for you");
        reply.Lines.Add($"Areas    : {(_store.Areas.Count == 0 ? "none in use" : string.Join(", ", _store.Areas))}");
        reply.Lines.Add("Address  : S <call> @ <bbs> routes through another board");
        reply.Lines.Add("");
    }

    /// <summary>
    /// Starts a reply to a message the user can read, addressed back to its
    /// sender with the same route. FBB spells this SR.
    /// </summary>
    private void BeginReply(Reply reply, UserSession user, string[] parts)
    {
        if (parts.Length < 2 || !int.TryParse(parts[1], out int number))
        {
            reply.Lines.Add("Usage: SR <message number>");
            return;
        }

        var message = _store.Find(number);

        if (message is null || message.Killed)
        {
            reply.Lines.Add($"No message number {number}.");
            return;
        }

        if (message.Type == B2MessageType.Private && !message.Involves(user.Call))
        {
            reply.Lines.Add($"Message {number} is private.");
            return;
        }

        reply.Compose = new ComposerRequest
        {
            Type = B2MessageType.Private,
            To = message.From,
            AtBbs = message.AtBbs,
            Subject = $"RE: {message.Subject}",
        };

        reply.Lines.Add($"Replying to {message.From}: {message.Subject}");
    }

    /// <summary>
    /// The board a message will travel through, for display only: an explicit
    /// route, or the recipient's home BBS. Empty when it is for this board.
    /// The stored address is never changed by asking this.
    /// </summary>
    private string RouteFor(BbsMessage message)
    {
        string route = message.AtBbs.Length > 0
            ? message.AtBbs
            : BbsRouting.HomeBoard(message, _boardCall, _users);

        if (route.Length == 0) return "";

        // Show the neighbour the mail will actually be offered to, not the
        // SSID someone happened to type, so the listing matches the queue.
        return BbsRouting.MatchPeer(route, _neighbours?.Invoke()) ?? route;
    }

    private static string AtSummary(string to, string atBbs) =>
        atBbs.Length > 0 ? $"{to} @ {atBbs}" : to;

    // ------------------------------------------------------- first-visit profile

    /// <summary>
    /// Takes one answer to the first-visit questions and asks the next, or
    /// finishes. A name is required because a mailbox is for people, not only
    /// for callsigns; everything else can be skipped.
    /// </summary>
    private void AnswerProfile(
        Reply reply, UserSession user, ProfileField field, bool chain, string answer)
    {
        if (_users is null)
        {
            lock (_asking) _asking.Remove(user.Call);
            return;
        }

        var record = _users.Find(user.Call);

        if (record is null)
        {
            lock (_asking) _asking.Remove(user.Call);
            reply.Lines.Add("Something went wrong with your details; they will be asked again next visit.");
            return;
        }

        if (field == ProfileField.Name && answer.Length == 0)
        {
            reply.Lines.Add("A name is required. " + PromptFor(ProfileField.Name));
            return;
        }

        Apply(record, field, answer);

        // A question asked on its own, by typing N, Q, Z or Home, is finished
        // by its answer: BPQ does not then run through the rest of the list.
        if (!chain)
        {
            _users.Save();
            lock (_asking) _asking.Remove(user.Call);
            reply.Lines.Add(Confirm(field, record));
            return;
        }

        ProfileField? next = field switch
        {
            ProfileField.Name => ProfileField.Qth,
            ProfileField.Qth => ProfileField.Zip,
            ProfileField.Zip => ProfileField.HomeBbs,
            _ => null,
        };

        if (next is { } wanted)
        {
            lock (_asking) _asking[user.Call] = (wanted, true);
            reply.Lines.Add(PromptFor(wanted));
            return;
        }

        _users.Save();
        lock (_asking) _asking.Remove(user.Call);

        reply.Lines.Add("");
        reply.Lines.Add($"Thanks, {record.Name}.");
        reply.Lines.Add(record.HomeBbs.Length > 0
            ? $"Mail for you is routed through {record.HomeBbs}."
            : $"Your mail is held here until you collect it.");
        reply.Lines.Add("Change it any time with NAME, QTH, ZIP or HOME; U shows your details.");
        reply.Lines.Add($"You have {_store.UnreadFor(user.Call).Count} new message(s).");
        reply.Lines.Add("");
    }

    /// <summary>
    /// Changes one detail. With no value the board asks for it, as BPQ does;
    /// this is how N, Q, Z and Home behave when typed bare.
    /// </summary>
    private void SetProfile(Reply reply, UserSession user, ProfileField field, string value)
    {
        if (_users is null)
        {
            reply.Lines.Add("This board keeps no user details.");
            return;
        }

        if (value.Length == 0)
        {
            lock (_asking) _asking[user.Call] = (field, false);
            reply.Lines.Add(PromptFor(field));
            return;
        }

        var record = _users.Touch(user.Call);
        Apply(record, field, value);
        _users.Save();
        reply.Lines.Add(Confirm(field, record));
    }

    private string Confirm(ProfileField field, BbsUserRecord record) => field switch
    {
        ProfileField.Name => $"Name set to {record.Name}.",
        ProfileField.Qth => record.Qth.Length > 0 ? $"QTH set to {record.Qth}." : "QTH cleared.",
        ProfileField.Zip => record.Zip.Length > 0 ? $"ZIP set to {record.Zip}." : "ZIP cleared.",
        _ => record.HomeBbs.Length > 0
            ? $"Home BBS set to {record.HomeBbs}."
            : $"Home BBS cleared; mail stays at {_boardCall}.",
    };

    /// <summary>
    /// Starts the short exchange that sets or clears the caller's own mailbox
    /// password. The answer is read on the next line, so the password never
    /// appears in a command, in a transcript or in a log.
    /// </summary>
    private void BeginPasswordChange(Reply reply, UserSession user)
    {
        if (_users is null)
        {
            reply.Lines.Add("This board keeps no user records, so there is no password to set.");
            return;
        }

        lock (_passwordWaits) _passwordWaits[user.Call] = (PasswordStep.Set, 0);

        reply.Lines.Add($"New password, or . to clear it. At least {BbsPassword.MinimumLength} " +
                        "characters; the node will not repeat it:");
    }

    /// <summary>
    /// Takes the line typed at the password prompt. Nothing here is echoed and
    /// nothing is written to a log; a wrong answer is simply counted.
    /// </summary>
    private Reply AnswerPassword(UserSession user, (PasswordStep Step, int Failures) waiting, string supplied)
    {
        var reply = new Reply();
        var record = _users?.Find(user.Call);

        if (record is null)
        {
            lock (_passwordWaits) _passwordWaits.Remove(user.Call);
            reply.Lines.Add("This board has no record for you.");
            return reply;
        }

        if (waiting.Step == PasswordStep.Set)
        {
            lock (_passwordWaits) _passwordWaits.Remove(user.Call);

            if (supplied == "." || supplied.Length == 0)
            {
                record.PasswordHash = "";
                _users!.Save();
                reply.Lines.Add("Password cleared. Anyone who uses your callsign can read your mail.");
                return reply;
            }

            if (supplied.Length < BbsPassword.MinimumLength)
            {
                reply.Lines.Add($"A password must be at least {BbsPassword.MinimumLength} characters. " +
                                "It was not changed.");
                return reply;
            }

            record.PasswordHash = BbsPassword.Hash(supplied);
            _users.Save();

            reply.Lines.Add($"Password set for {user.Call}. Type PW again to change or clear it.");
            return reply;
        }

        if (BbsPassword.Verify(record.PasswordHash, supplied))
        {
            lock (_passwordWaits) _passwordWaits.Remove(user.Call);
            reply.Lines.Add("Correct.");

            foreach (var line in EnterLines(user)) reply.Lines.Add(line);
            return reply;
        }

        int failures = waiting.Failures + 1;

        if (failures >= MaximumPasswordAttempts)
        {
            lock (_passwordWaits) _passwordWaits.Remove(user.Call);
            reply.Lines.Add("Incorrect password. Too many attempts, so the mailbox is closed.");
            reply.Leave = true;
            return reply;
        }

        lock (_passwordWaits) _passwordWaits[user.Call] = (PasswordStep.Login, failures);

        reply.Lines.Add($"Incorrect password. {MaximumPasswordAttempts - failures} attempt(s) left.");
        return reply;
    }

    /// <summary>Shows the caller what the board holds about them.</summary>
    /// <summary>
    /// White Pages. Listing is opt-in, and a blocked user is never shown, so this
    /// reads the user store through the one helper that enforces both rules.
    /// </summary>
    private void White(Reply reply, string[] parts)
    {
        IReadOnlyList<WhitePages.Entry> entries = _users is null
            ? []
            : WhitePages.Entries(_users.All());

        string argument = parts.Length > 1 ? parts[1].Trim() : "";

        if (argument.Length == 0)
        {
            foreach (string line in WhitePages.Page(entries, 1)) reply.Lines.Add(line);
            return;
        }

        if (int.TryParse(argument, out int page))
        {
            if (page < 1)
            {
                reply.Lines.Add("WP 1 is the first page.");
                return;
            }

            foreach (string line in WhitePages.Page(entries, page)) reply.Lines.Add(line);
            return;
        }

        foreach (string line in WhitePages.Lookup(entries, argument)) reply.Lines.Add(line);
    }

    private void ShowUser(Reply reply, UserSession user)
    {
        var record = _users?.Find(user.Call);

        if (record is null)
        {
            reply.Lines.Add("This board holds no details for you yet.");
            return;
        }

        reply.Lines.Add("");
        reply.Lines.Add($"Call     : {record.Call}");
        reply.Lines.Add($"Name     : {Shown(record.Name)}");
        reply.Lines.Add($"QTH      : {Shown(record.Qth)}");
        reply.Lines.Add($"ZIP      : {Shown(record.Zip)}");
        reply.Lines.Add($"Home BBS : {Shown(record.HomeBbs)}");
        reply.Lines.Add($"Password : {(BbsPassword.IsHash(record.PasswordHash) ? "set" : "not set")}");
        reply.Lines.Add($"Visits   : {record.Visits}, first {record.FirstSeen.LocalDateTime:yyyy-MM-dd}, " +
                        $"last {record.LastSeen.LocalDateTime:yyyy-MM-dd}");
        reply.Lines.Add("");
    }

    private static void Apply(BbsUserRecord record, ProfileField field, string value)
    {
        switch (field)
        {
            // BPQ's user names are twelve characters: a packet terminal line
            // and the white-pages listing have never had room for more.
            case ProfileField.Name:
                record.Name = value.Length > 12 ? value[..12] : value;
                break;
            case ProfileField.Qth:
                record.Qth = value;
                break;
            case ProfileField.Zip:
                record.Zip = value;
                break;
            case ProfileField.HomeBbs:
                // A point deletes the home BBS, exactly as BPQ's Home does.
                record.HomeBbs = value == "." ? "" : value.ToUpperInvariant();
                break;
        }
    }

    private static string Shown(string value) => value.Length > 0 ? value : "(not set)";

    private static string Rest(string line)
    {
        string trimmed = line.Trim();
        int space = trimmed.IndexOf(' ');

        return space < 0 ? "" : trimmed[(space + 1)..].Trim();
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
