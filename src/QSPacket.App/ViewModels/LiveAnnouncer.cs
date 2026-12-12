namespace QSPacket.App.ViewModels;

/// <summary>One port as the announcer sees it: a number and whether it is up.</summary>
public readonly record struct LivePort(int Number, bool Up);

/// <summary>
/// The words a screen reader hears for a change of state: the node starting, a
/// port going up or down, a station arriving, and a new notice.
/// <para>
/// The rules live here, apart from the control, so they can be read and tested
/// without a window. The first reading is a baseline: three ports already up at
/// launch are not three announcements. After that, only transitions are queued.
/// Events that arrive together are said as one sentence, and the same sentence
/// is not said again a moment later.
/// </para>
/// <para>
/// Ticking counters never come through here: a screen reader that reads the
/// clock is worse than one that says nothing.
/// </para>
/// </summary>
public sealed class LiveAnnouncer
{
    /// <summary>Events this close together are said as one message.</summary>
    public static readonly TimeSpan CoalesceWindow = TimeSpan.FromSeconds(1);

    /// <summary>An identical message inside this window is dropped.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(5);

    private readonly List<string> _pending = [];

    private DateTimeOffset _pendingSince;

    private string _last = "";

    private DateTimeOffset _lastAt = DateTimeOffset.MinValue;

    private bool _startPending;

    private Dictionary<int, bool>? _portsUp;

    private HashSet<string> _sessions = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// True once the first state reading has been taken. Nothing is announced
    /// before that, because the launch state is not news.
    /// </summary>
    public bool IsSettled => _portsUp is not null;

    /// <summary>
    /// The node has started. Before the first reading the word is held back and
    /// said with the baseline; after it, the word is queued at once.
    /// </summary>
    public void NodeStarted(DateTimeOffset now)
    {
        if (!IsSettled)
        {
            _startPending = true;
            return;
        }

        Add("Node started", now);
    }

    /// <summary>
    /// One reading of the ports and the stations connected to this node.
    /// <para>
    /// The first reading only records, so a node that starts with three ports
    /// up announces nothing about them. Every later reading compares: a port
    /// that changed state, or a call that was not connected before, is news.
    /// </para>
    /// </summary>
    public void State(
        IReadOnlyList<LivePort> ports,
        IReadOnlyList<string> incomingCalls,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ports);
        ArgumentNullException.ThrowIfNull(incomingCalls);

        var up = ports.ToDictionary(port => port.Number, port => port.Up);
        var calls = new HashSet<string>(incomingCalls, StringComparer.OrdinalIgnoreCase);

        if (_portsUp is null)
        {
            _portsUp = up;
            _sessions = calls;

            if (_startPending)
            {
                _startPending = false;
                Add("Node started", now);
            }

            return;
        }

        foreach (var (number, isUp) in up)
        {
            if (_portsUp.TryGetValue(number, out bool wasUp) && wasUp != isUp)
                Add(isUp ? $"Port {number} up" : $"Port {number} down", now);
        }

        _portsUp = up;

        foreach (string call in calls)
        {
            if (!_sessions.Contains(call)) Add($"Incoming session from {call}", now);
        }

        // A call that ended leaves the set, so the same station can announce
        // again the next time it arrives.
        _sessions = calls;
    }

    /// <summary>A notice has entered the list. It is said once, with its own words.</summary>
    public void Notice(string text, DateTimeOffset now)
    {
        if (text.Length > 0) Add($"New notice: {text}", now);
    }

    /// <summary>
    /// The message to publish now, or null while events are still gathering or
    /// before the first reading is settled. A message already said inside the
    /// repeat window is dropped.
    /// </summary>
    public string? Pump(DateTimeOffset now)
    {
        if (!IsSettled)
        {
            _pending.Clear();
            return null;
        }

        if (_pending.Count == 0) return null;
        if (now - _pendingSince < CoalesceWindow) return null;

        string text = string.Join(", ", _pending);
        _pending.Clear();

        if (text == _last && now - _lastAt < RepeatWindow) return null;

        _last = text;
        _lastAt = now;
        return text;
    }

    private void Add(string text, DateTimeOffset now)
    {
        if (text.Length == 0) return;

        if (_pending.Count == 0) _pendingSince = now;
        if (!_pending.Contains(text)) _pending.Add(text);
    }
}
