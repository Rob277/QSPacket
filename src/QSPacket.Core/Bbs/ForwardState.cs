using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QSPacket.Core.Bbs;

/// <summary>
/// What the node remembers about one peer between runs.
/// <para>
/// Failures drive the backoff, so they must outlive a restart: a node that
/// forgets them retries a dead peer every cycle for ever, which on the air is
/// worse than a wait. The held flag is the sysop's own decision and is kept for
/// the same reason.
/// </para>
/// </summary>
public sealed class ForwardPeerState
{
    public string Callsign { get; set; } = "";

    /// <summary>Failures since the last success. Drives the backoff and the limit.</summary>
    public int Failures { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }

    public string LastError { get; set; } = "";

    public DateTimeOffset? LastSuccessAt { get; set; }

    /// <summary>True when the sysop stopped this peer's tries.</summary>
    public bool Held { get; set; }

    /// <summary>
    /// Set by Forward now. The next cycle tries the peer whatever the wait
    /// says, and the flag clears itself when the try is recorded, so the
    /// instruction is used once and not kept as a standing override.
    /// </summary>
    public bool DueNow { get; set; }

    /// <summary>Message number to priority, for a message moved ahead of its peers.</summary>
    public Dictionary<int, int> Priorities { get; set; } = [];
}

/// <summary>The forwarding state of every peer, and the file it lives in.</summary>
public sealed class ForwardStateStore
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private readonly string _path;
    private readonly Dictionary<string, ForwardPeerState> _peers = new(StringComparer.OrdinalIgnoreCase);

    private ForwardStateStore(string path) => _path = path;

    /// <summary>The file this store reads and writes.</summary>
    public string Path => _path;

    /// <summary>
    /// Loads a store from a file. A missing or broken file is an empty store,
    /// not an error: a node that cannot start because of a scratch file is
    /// worse than a node that starts with no backoff memory.
    /// </summary>
    public static ForwardStateStore Load(string path)
    {
        var store = new ForwardStateStore(path);

        try
        {
            if (!File.Exists(path)) return store;

            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Options);
            if (saved?.Peers is null) return store;

            foreach (var peer in saved.Peers)
            {
                if (string.IsNullOrWhiteSpace(peer.Callsign)) continue;
                store._peers[peer.Callsign.Trim()] = peer;
            }
        }
        catch (JsonException) { /* a broken file reads as empty */ }
        catch (IOException) { /* a file in use reads as empty */ }

        return store;
    }

    /// <summary>The state for a peer, created on first use.</summary>
    public ForwardPeerState For(string callsign)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(callsign);

        string call = callsign.Trim();
        if (_peers.TryGetValue(call, out var state)) return state;

        state = new ForwardPeerState { Callsign = call };
        _peers[call] = state;
        return state;
    }

    /// <summary>Writes the store. A failure to write is not fatal to a forward.</summary>
    public void Save()
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var saved = new Saved { Peers = _peers.Values.OrderBy(p => p.Callsign, StringComparer.OrdinalIgnoreCase).ToList() };
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(saved, Options));
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException) { /* the next save tries again */ }
        catch (UnauthorizedAccessException) { /* read-only folder: keep working in memory */ }
    }

    // ------------------------------------------------------------------ updates

    public void RecordSuccess(string callsign, DateTimeOffset at)
    {
        var state = For(callsign);
        state.Failures = 0;
        state.LastError = "";
        state.LastAttemptAt = at;
        state.LastSuccessAt = at;
        state.DueNow = false;
        Save();
    }

    public void RecordFailure(string callsign, DateTimeOffset at, string error)
    {
        var state = For(callsign);
        state.Failures++;
        state.LastError = error;
        state.LastAttemptAt = at;
        state.DueNow = false;
        Save();
    }

    /// <summary>Clears the failures and the wait, the sysop saying try again now.</summary>
    public void Retry(string callsign)
    {
        var state = For(callsign);
        state.Failures = 0;
        state.LastError = "";
        state.Held = false;
        Save();
    }

    public void Hold(string callsign, bool held)
    {
        For(callsign).Held = held;
        Save();
    }

    /// <summary>Makes the peer due at the next cycle, if it is not held or stuck.</summary>
    public ForwardDecision AskNow(string callsign, ForwardPolicy policy, DateTimeOffset now)
    {
        var state = For(callsign);

        if (state.Held) return ForwardDecision.No(ForwardDecisions.HeldReason);
        if (state.Failures >= Math.Max(1, policy.RetryLimit))
            return ForwardDecision.No(ForwardDecisions.LimitReason(policy.RetryLimit), stuck: true);

        var due = ForwardDecisions.For(state, policy, hasMail: true, sessionOpen: false, now);

        // The window and an open session are facts, so Forward now cannot
        // promise a try when either would still say no.
        if (!due.Allowed && !due.Reason.StartsWith("Its own interval", StringComparison.OrdinalIgnoreCase)
            && !due.Reason.StartsWith("Backing off", StringComparison.OrdinalIgnoreCase))
        {
            return due;
        }

        state.DueNow = true;
        Save();
        return ForwardDecision.Yes("Asked for now; the next cycle tries this peer.");
    }

    public int PriorityOf(string callsign, int number) =>
        For(callsign).Priorities.TryGetValue(number, out int priority) ? priority : 0;

    public void SetPriority(string callsign, int number, int priority)
    {
        var state = For(callsign);
        if (priority == 0) state.Priorities.Remove(number);
        else state.Priorities[number] = Math.Clamp(priority, 0, 9);
        Save();
    }

    private sealed class Saved
    {
        public List<ForwardPeerState> Peers { get; set; } = [];
    }
}

/// <summary>Why a peer's mail is or is not being tried right now.</summary>
public sealed record ForwardDecision(bool Allowed, string Reason, bool Stuck)
{
    public static ForwardDecision Yes(string reason) => new(true, reason, false);
    public static ForwardDecision No(string reason, bool stuck = false) => new(false, reason, stuck);
}

/// <summary>
/// The order in which the node decides whether to try a peer.
/// <para>
/// The sysop's hold comes first because it is an instruction, not a condition.
/// The retry limit comes next: after it is reached nothing will change until
/// someone acts, so no other reason is worth saying. The window and the backoff
/// are the ordinary reasons a healthy peer waits.
/// </para>
/// </summary>
public static class ForwardDecisions
{
    public const string HeldReason = "Held by the sysop; no tries until it is released.";
    public const string NoMailReason = "Nothing waits for this peer.";
    public const string OffReason = "Forwarding is off; nothing is scheduled.";

    public static ForwardDecision For(
        ForwardPeerState state,
        ForwardPolicy policy,
        bool hasMail,
        bool sessionOpen,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(policy);

        if (state.Held) return ForwardDecision.No(HeldReason);

        bool stuck = state.Failures >= Math.Max(1, policy.RetryLimit);
        if (stuck) return ForwardDecision.No(LimitReason(policy.RetryLimit), stuck: true);

        if (!hasMail) return ForwardDecision.No(NoMailReason);

        if (policy.IntervalMinutes <= 0) return ForwardDecision.No(OffReason);

        // Forward now is an instruction, so it outranks the interval and the
        // backoff, but not the window or an open session: those are facts.
        if (state.DueNow) return ForwardDecision.Yes("Forward now was asked for.");

        if (!ForwardPolicies.IsWindowOpen(policy.WindowStartHour, policy.WindowEndHour, TimeOnly.FromDateTime(now.LocalDateTime)))
        {
            return ForwardDecision.No(
                $"Outside the window ({ForwardPolicies.DescribeWindow(policy.WindowStartHour, policy.WindowEndHour)}).");
        }

        if (sessionOpen)
            return ForwardDecision.No("A session with this peer is open; the next try waits for it to end.");

        // A peer with its own longer interval is not due on every node cycle.
        if (state.Failures == 0 && state.LastSuccessAt is { } lastSuccess &&
            state.LastAttemptAt is { } lastTry &&
            policy.IntervalMinutes > 0)
        {
            DateTimeOffset nextByItself = (lastSuccess > lastTry ? lastSuccess : lastTry)
                + TimeSpan.FromMinutes(policy.IntervalMinutes);

            if (nextByItself > now)
            {
                return ForwardDecision.No(
                    "Its own interval has not elapsed; the next try is at " +
                    nextByItself.ToString("HH:mm", CultureInfo.InvariantCulture) + ".");
            }
        }

        if (state.Failures > 0 && state.LastAttemptAt is { } last)
        {
            TimeSpan wait = ForwardBackoff.WaitFor(state.Failures);
            DateTimeOffset due = last + wait;

            if (due > now)
            {
                return ForwardDecision.No(
                    $"Backing off after {state.Failures} failure(s); the next try is at " +
                    due.ToString("HH:mm", CultureInfo.InvariantCulture) + ".");
            }
        }

        return ForwardDecision.Yes("Due now.");
    }

    public static string LimitReason(int limit) =>
        $"The retry limit is reached ({limit} tries). Release it with Retry when the peer is ready.";
}
