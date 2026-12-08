namespace QSPacket.Core.Chat;

/// <summary>
/// The room behind the CHAT application.
/// <para>
/// A chat room is one conversation shared by every station that has joined it,
/// whichever port they arrived on: a local 2 m user, a station routed in over
/// NET/ROM, and a neighbour across a 9600 backbone link all sit in the same
/// room. That is the whole point of the application, so the room keys on the
/// callsign alone and records the port only to show it in <c>N</c> and on the
/// sysop's screen.
/// </para>
/// <para>
/// The service is transport-free, like the BBS: it takes a line and returns the
/// lines to send and the members to send them to. The node does the sending,
/// which keeps air time under one policy and lets a test drive the room with no
/// radio at all.
/// </para>
/// </summary>
public sealed class ChatService
{
    /// <summary>
    /// The most stations the room will hold. This is an air-time limit, not a
    /// memory one: every line is repeated to every member, so a large room on a
    /// 1200 baud channel stops being usable long before it runs out of memory.
    /// </summary>
    public const int MaxMembers = 24;

    /// <summary>How many lines are kept for <c>L</c> and for a late joiner.</summary>
    public const int MaxLines = 120;

    /// <summary>The most characters one message may carry.</summary>
    public const int MaxMessageLength = 240;

    private readonly object _gate = new();
    private readonly Dictionary<string, Member> _members = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<ChatLine> _lines = [];
    private readonly Func<DateTimeOffset> _clock;

    public ChatService(string callsign, string alias, Func<DateTimeOffset>? clock = null)
    {
        Callsign = callsign ?? throw new ArgumentNullException(nameof(callsign));
        Alias = alias ?? "";
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    /// <summary>The chat's own callsign, the one a station dials to reach it.</summary>
    public string Callsign { get; }

    /// <summary>The alias stations type at the node prompt, conventionally CHAT.</summary>
    public string Alias { get; }

    /// <summary>The room's topic, or empty when none is set. Only the sysop sets it.</summary>
    public string Topic { get; private set; } = "";

    /// <summary>
    /// Every line added to the room, for the sysop's console. Sending to the
    /// air is the node's job; this is how the desktop gets to watch the room it
    /// is sitting in.
    /// </summary>
    public event EventHandler<ChatLine>? LineAdded;

    /// <summary>What a station is doing in the room.</summary>
    public sealed class Member
    {
        public required string Callsign { get; init; }
        public required int PortNum { get; init; }
        public required string PortId { get; init; }
        public bool IsSysop { get; init; }
        public DateTimeOffset JoinedAt { get; init; }
    }

    /// <summary>What a line is: speech, or an event the room should see.</summary>
    public enum LineKind
    {
        Said,
        Joined,
        Left,
        Topic,
    }

    /// <summary>One line of the room's history.</summary>
    public sealed record ChatLine(DateTimeOffset At, string From, string Text, LineKind Kind)
    {
        /// <summary>
        /// The line as a station sees it. Plain ASCII with a 24-hour timestamp:
        /// packet terminals are not all UTF-8, and a stray character would show
        /// as rubbish for everyone in the room.
        /// </summary>
        public string Format() => Kind == LineKind.Said
            ? $"{At.LocalDateTime:HH:mm} {From}: {Text}"
            : $"*** {Text}";
    }

    /// <summary>What happened when a station tried to join.</summary>
    public sealed class JoinResult
    {
        public bool Entered { get; init; }
        public string Refusal { get; init; } = "";

        /// <summary>Lines for the station that joined, banner included.</summary>
        public List<string> Lines { get; } = [];

        /// <summary>Members to tell that someone arrived.</summary>
        public List<Member> Others { get; } = [];
    }

    /// <summary>What happened when a station said something.</summary>
    public sealed class SayResult
    {
        public bool Said { get; init; }
        public string Refusal { get; init; } = "";
        public ChatLine? Line { get; init; }

        /// <summary>Everyone who should receive the line, the speaker included.</summary>
        public List<Member> Recipients { get; } = [];
    }

    /// <summary>Who is in the room, by callsign.</summary>
    public IReadOnlyList<Member> Members
    {
        get
        {
            lock (_gate)
            {
                return _members.Values
                    .OrderBy(m => m.Callsign, StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
        }
    }

    public bool IsPresent(string callsign)
    {
        lock (_gate) return _members.ContainsKey(callsign);
    }

    /// <summary>The most recent lines, oldest first.</summary>
    public IReadOnlyList<ChatLine> Recent(int count)
    {
        lock (_gate)
        {
            int take = Math.Clamp(count, 0, _lines.Count);
            return _lines.Skip(_lines.Count - take).ToList();
        }
    }

    /// <summary>
    /// Puts a station in the room, or moves it when it reconnects on another
    /// port. A station already present is not refused: a reconnect is not a
    /// reason to lock someone out of a conversation they are having.
    /// </summary>
    public JoinResult Join(string callsign, int portNum, string portId, bool isSysop)
    {
        lock (_gate)
        {
            bool known = _members.TryGetValue(callsign, out var existing);

            if (!known && _members.Count >= MaxMembers)
            {
                return new JoinResult
                {
                    Entered = false,
                    Refusal = $"The room is full ({MaxMembers} stations). Try again later.",
                };
            }

            var member = new Member
            {
                Callsign = callsign,
                PortNum = portNum,
                PortId = portId,
                IsSysop = isSysop || existing?.IsSysop == true,
                JoinedAt = known ? existing!.JoinedAt : _clock(),
            };

            _members[callsign] = member;

            var result = new JoinResult { Entered = true };

            result.Lines.Add("");
            result.Lines.Add($"{Callsign} chat room" + (Alias.Length > 0 ? $" ({Alias})" : ""));
            if (Topic.Length > 0) result.Lines.Add($"Topic: {Topic}");

            result.Lines.Add(_members.Count == 1
                ? "You are the only station here."
                : $"{_members.Count} stations here: {string.Join(", ", _members.Keys.Order(StringComparer.OrdinalIgnoreCase))}");

            result.Lines.Add("Type to talk. N names, L last lines, T topic, M <call> private, B leave.");

            if (!known)
            {
                AddLine(new ChatLine(member.JoinedAt, callsign, $"{callsign} joined from {portId}", LineKind.Joined));
                result.Others.AddRange(_members.Values.Where(m =>
                    !m.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase)));
            }

            return result;
        }
    }

    /// <summary>What leaving produced: who to tell, and the line they missed.</summary>
    public sealed class LeaveResult
    {
        public ChatLine? Notice { get; init; }
        public List<Member> Others { get; } = [];
    }

    /// <summary>Takes a station out of the room.</summary>
    public LeaveResult? Leave(string callsign)
    {
        lock (_gate)
        {
            if (!_members.Remove(callsign, out var member)) return null;

            var notice = new ChatLine(_clock(), callsign, $"{callsign} left", LineKind.Left);
            AddLine(notice);

            var result = new LeaveResult { Notice = notice };
            result.Others.AddRange(_members.Values);
            return result;
        }
    }

    /// <summary>
    /// Says something to the room. Returns the recipients rather than sending:
    /// the node owns the radio, so it owns the sending.
    /// </summary>
    public SayResult Say(string callsign, string text)
    {
        string spoken = text.Trim();

        if (spoken.Length == 0) return new SayResult { Said = false };

        if (spoken.Length > MaxMessageLength)
        {
            return new SayResult
            {
                Said = false,
                Refusal = $"That is too long for one line ({MaxMessageLength} characters).",
            };
        }

        lock (_gate)
        {
            if (!_members.ContainsKey(callsign))
                return new SayResult { Said = false, Refusal = "You are not in the room." };

            var line = new ChatLine(_clock(), callsign, spoken, LineKind.Said);
            AddLine(line);

            var result = new SayResult { Said = true, Line = line };
            result.Recipients.AddRange(_members.Values);
            return result;
        }
    }

    /// <summary>
    /// Sends a line to one member. The recipient is told even if the sender is
    /// not present, so a private reply from someone leaving still arrives.
    /// </summary>
    public SayResult Private(string callsign, string to, string text)
    {
        string spoken = text.Trim();
        if (spoken.Length == 0) return new SayResult { Said = false };

        lock (_gate)
        {
            if (!_members.TryGetValue(to, out var target))
                return new SayResult { Said = false, Refusal = $"{to} is not in the room." };

            var line = new ChatLine(_clock(), callsign, $"(to {target.Callsign}) {spoken}", LineKind.Said);

            var result = new SayResult { Said = true, Line = line };
            result.Recipients.Add(target);

            if (_members.TryGetValue(callsign, out var sender)) result.Recipients.Add(sender);
            return result;
        }
    }

    /// <summary>Sets the topic, telling no one: the node broadcasts that.</summary>
    public void SetTopic(string topic)
    {
        lock (_gate)
        {
            Topic = topic.Trim();
            AddLine(new ChatLine(_clock(), Callsign, Topic.Length > 0 ? $"Topic: {Topic}" : "Topic cleared", LineKind.Topic));
        }
    }

    private void AddLine(ChatLine line)
    {
        _lines.Add(line);
        if (_lines.Count > MaxLines) _lines.RemoveAt(0);

        LineAdded?.Invoke(this, line);
    }
}
