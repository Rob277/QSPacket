namespace QSPacket.Core.Node;

/// <summary>
/// Counts failed sign-ins per key, and locks the key after too many.
/// <para>
/// A telnet console lets anyone reach the node's prompt, so a password guess can
/// be repeated as fast as the network allows. Counting failures per callsign
/// costs a guesser a fixed wait per callsign, and a sysop who mistypes twice
/// loses nothing. The clock is passed in, so a test never has to wait.
/// </para>
/// </summary>
public sealed class LoginThrottle
{
    private sealed class Attempts
    {
        public int Failures { get; set; }
        public DateTimeOffset First { get; set; }
        public DateTimeOffset LockedUntil { get; set; }
    }

    private readonly Dictionary<string, Attempts> _attempts =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _gate = new();

    /// <param name="maximumFailures">Wrong answers in the window that lock the key.</param>
    /// <param name="window">How long earlier failures keep counting.</param>
    /// <param name="lockout">How long the key stays locked.</param>
    public LoginThrottle(
        int maximumFailures = 5, TimeSpan? window = null, TimeSpan? lockout = null)
    {
        MaximumFailures = maximumFailures >= 1
            ? maximumFailures
            : throw new ArgumentOutOfRangeException(nameof(maximumFailures));

        Window = window ?? TimeSpan.FromMinutes(10);
        Lockout = lockout ?? TimeSpan.FromMinutes(15);

        if (Window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(window));
        if (Lockout <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(lockout));
    }

    /// <summary>Wrong answers allowed before the key is locked.</summary>
    public int MaximumFailures { get; }

    /// <summary>How long earlier failures keep counting toward the limit.</summary>
    public TimeSpan Window { get; }

    /// <summary>How long a locked key stays locked.</summary>
    public TimeSpan Lockout { get; }

    /// <summary>
    /// True while the key is locked. <paramref name="retryAfter"/> says how long
    /// is left, rounded by the caller for display.
    /// </summary>
    public bool IsLocked(string key, DateTimeOffset now, out TimeSpan retryAfter)
    {
        retryAfter = TimeSpan.Zero;

        if (string.IsNullOrWhiteSpace(key)) return false;

        lock (_gate)
        {
            if (!_attempts.TryGetValue(key, out var entry)) return false;

            if (entry.LockedUntil <= now)
            {
                // The lock has run out: the key starts again with a clean count,
                // so one old lock cannot combine with new failures.
                if (entry.LockedUntil != default) _attempts.Remove(key);
                return false;
            }

            retryAfter = entry.LockedUntil - now;
            return true;
        }
    }

    /// <summary>Records one wrong answer, and locks the key when the limit is reached.</summary>
    public void RecordFailure(string key, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(key)) return;

        lock (_gate)
        {
            if (!_attempts.TryGetValue(key, out var entry))
            {
                entry = new Attempts { First = now };
                _attempts[key] = entry;
            }
            else if (now - entry.First > Window)
            {
                // A failure older than the window does not add to this one.
                entry.Failures = 0;
                entry.First = now;
            }

            entry.Failures++;

            if (entry.Failures >= MaximumFailures)
            {
                entry.Failures = 0;
                entry.First = now;
                entry.LockedUntil = now + Lockout;
            }

            Prune(now);
        }
    }

    /// <summary>Clears the key, because it signed in.</summary>
    public void RecordSuccess(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return;
        lock (_gate) _attempts.Remove(key);
    }

    /// <summary>
    /// Keeps the table small. A telnet caller can send a new callsign with every
    /// attempt, and a counter for each one would grow without limit.
    /// </summary>
    private void Prune(DateTimeOffset now)
    {
        if (_attempts.Count <= 512) return;

        foreach (string key in _attempts
                     .Where(kv => kv.Value.LockedUntil <= now && now - kv.Value.First > Window)
                     .Select(kv => kv.Key)
                     .ToList())
            _attempts.Remove(key);
    }
}

/// <summary>
/// Allows a fixed number of events per key in a sliding window, so one address
/// cannot open connections in a loop.
/// </summary>
public sealed class AdmissionWindow
{
    private readonly Dictionary<string, Queue<DateTimeOffset>> _events =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _gate = new();

    /// <param name="maximum">Events allowed per key in one window.</param>
    /// <param name="window">How long an event keeps counting.</param>
    public AdmissionWindow(int maximum, TimeSpan window)
    {
        Maximum = maximum >= 1
            ? maximum
            : throw new ArgumentOutOfRangeException(nameof(maximum));

        Window = window > TimeSpan.Zero
            ? window
            : throw new ArgumentOutOfRangeException(nameof(window));
    }

    /// <summary>Events allowed per key in one window.</summary>
    public int Maximum { get; }

    /// <summary>How long an event keeps counting.</summary>
    public TimeSpan Window { get; }

    /// <summary>Takes a place in the window, or answers false when it is full.</summary>
    public bool TryAdmit(string key, DateTimeOffset now)
    {
        lock (_gate)
        {
            if (!_events.TryGetValue(key, out var times))
            {
                times = new Queue<DateTimeOffset>();
                _events[key] = times;
            }

            while (times.Count > 0 && now - times.Peek() >= Window) times.Dequeue();

            if (times.Count >= Maximum) return false;

            times.Enqueue(now);
            return true;
        }
    }
}
