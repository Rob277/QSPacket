using System.Text.Json;

namespace QSPacket.Core.Bbs;

/// <summary>
/// What the mailbox knows about one user. BPQ's first-visit questions exist so
/// a message can be routed to the right place and a personal message can be
/// addressed to a person rather than a callsign alone.
/// </summary>
public sealed class BbsUserRecord
{
    public string Call { get; set; } = "";
    public string Name { get; set; } = "";

    /// <summary>Town, or locator. Free text: packet operators use both.</summary>
    public string Qth { get; set; } = "";

    /// <summary>ZIP or postcode, for routing and for the sysop's eye.</summary>
    public string Zip { get; set; } = "";

    /// <summary>
    /// The BBS through which this user's mail should travel, as BPQ's "home
    /// BBS". Empty means the mail stays here until collected.
    /// </summary>
    public string HomeBbs { get; set; } = "";

    /// <summary>
    /// A PBKDF2 hash of the caller's own mailbox password, or empty when they
    /// have none. The password itself is never stored, echoed or logged.
    /// </summary>
    public string PasswordHash { get; set; } = "";

    public DateTimeOffset FirstSeen { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastSeen { get; set; } = DateTimeOffset.UtcNow;
    public int Visits { get; set; }

    /// <summary>
    /// The sysop's own note about this caller. A prompt for a name, a reminder
    /// that a station is a club, or a reason a station was let back in. ASCII so
    /// it survives a round trip through older tools.
    /// </summary>
    public string Note { get; set; } = "";

    /// <summary>
    /// True when this user may appear in the White Pages a caller can read on
    /// air. Off by default: appearing in a directory is the user's choice, and a
    /// station that never asked must not be published.
    /// </summary>
    public bool Listed { get; set; }

    /// <summary>A blocked caller is refused at the mailbox door, not inside it.</summary>
    public bool Blocked { get; set; }

    /// <summary>Why the block is there, in the sysop's words. Shown on the record.</summary>
    public string BlockReason { get; set; } = "";

    /// <summary>
    /// Messages this caller may send per day. 0 means no limit. The counter is
    /// kept per day rather than as a rolling rate, because "you may send five a
    /// day" is what a sysop says and what a caller can understand.
    /// </summary>
    public int MessagesPerDay { get; set; }

    /// <summary>
    /// Most private messages this caller may hold here at once. 0 means no
    /// limit. It protects a small mailbox from one person filling it.
    /// </summary>
    public int MaxHeld { get; set; }

    /// <summary>The UTC day the send counter belongs to, as yyyy-MM-dd.</summary>
    public string DayKey { get; set; } = "";

    /// <summary>Messages sent on <see cref="DayKey"/>.</summary>
    public int DayCount { get; set; }
}

/// <summary>
/// The user list, in <c>bbs-users.json</c> beside the message store. A mailbox
/// with no user records still works: it simply asks each new caller the
/// first-visit questions once.
/// </summary>
public sealed class BbsUserStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private readonly string _path;
    private readonly Dictionary<string, BbsUserRecord> _users = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _gate = new();

    public BbsUserStore(string path) => _path = path;

    /// <summary>
    /// Why the list could not be read, or null when it was read or was simply
    /// not there. A file that cannot be read is not the same as a new board: a
    /// later save writes a fresh list, so the sysop has to be told.
    /// </summary>
    public string? LoadError { get; private set; }

    public int Count
    {
        get { lock (_gate) return _users.Count; }
    }

    /// <summary>
    /// Reads the list. A file that cannot be read is not allowed to stop the
    /// mailbox: every caller is simply treated as new.
    /// </summary>
    public Task LoadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            if (File.Exists(_path))
            {
                var loaded = JsonSerializer.Deserialize<List<BbsUserRecord>>(File.ReadAllText(_path));

                if (loaded is not null)
                {
                    lock (_gate)
                    {
                        _users.Clear();
                        foreach (var user in loaded)
                            if (user.Call.Length > 0) _users[user.Call] = user;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Start with an empty list rather than refusing to open the BBS, but
            // keep the old file: the next save replaces it with a list of one
            // caller, and without a copy the profiles are gone for good.
            LoadError = $"The BBS user list at '{_path}' could not be read: {ex.Message}.";

            try
            {
                string copy = _path + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
                File.Copy(_path, copy, overwrite: true);
                LoadError += $" It was copied to '{Path.GetFileName(copy)}'.";
            }
            catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException)
            {
                LoadError += " It could not be copied aside (" + copyError.Message +
                             "), so move it yourself before a new list is written.";
            }
        }

        return Task.CompletedTask;
    }

    public BbsUserRecord? Find(string callsign)
    {
        lock (_gate) return _users.GetValueOrDefault(callsign);
    }

    /// <summary>
    /// Every record, in call-sign order. The directory shows the list as it is;
    /// the records are the live ones, so a saved edit needs <see cref="Save"/>.
    /// </summary>
    public IReadOnlyList<BbsUserRecord> All()
    {
        lock (_gate) return [.. _users.Values.OrderBy(u => u.Call, StringComparer.OrdinalIgnoreCase)];
    }

    /// <summary>
    /// Returns the record for a caller, creating it on first visit and stamping
    /// the visit. The caller decides whether the first-visit questions are due.
    /// </summary>
    public BbsUserRecord Touch(string callsign, DateTimeOffset? now = null)
    {
        DateTimeOffset stamp = now ?? DateTimeOffset.UtcNow;

        lock (_gate)
        {
            if (!_users.TryGetValue(callsign, out var user))
            {
                user = new BbsUserRecord { Call = callsign, FirstSeen = stamp };
                _users[callsign] = user;
            }

            user.LastSeen = stamp;
            user.Visits++;
            return user;
        }
    }

    /// <summary>Writes the list. Small enough to rewrite whole on every change.</summary>
    public void Save()
    {
        List<BbsUserRecord> snapshot;

        lock (_gate) snapshot = [.. _users.Values.OrderBy(u => u.Call, StringComparer.OrdinalIgnoreCase)];

        string? folder = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

        string temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";

        try
        {
            File.WriteAllText(temp, JsonSerializer.Serialize(snapshot, Json));
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
