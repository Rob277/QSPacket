using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Packet.Fbb;

namespace QSPacket.Core.Bbs;

/// <summary>
/// The BBS's message store: a persistent list of messages with the queries a
/// mailbox needs.
/// <para>
/// Storage is a single JSON file next to the config. That is not a database and
/// does not pretend to be one — a personal BBS holds thousands of messages, not
/// millions, and a file that can be read, backed up and inspected with a text
/// editor is worth more to a sysop than a schema nobody can look at.
/// </para>
/// <para>
/// Every change is written through. A node that loses power mid-evening should
/// not lose the messages it accepted.
/// </para>
/// </summary>
public sealed class BbsStore
{
    private readonly string _path;
    private readonly object _gate = new();
    // One store instance owns a path. Serialize load/save operations so an older
    // snapshot cannot replace a newer one, and take snapshots while holding _gate.
    private readonly SemaphoreSlim _persistenceGate = new(1, 1);
    private readonly List<BbsMessage> _messages = [];

    /// <summary>
    /// The next sequence number to hand out. Kept across restarts, so a message
    /// number is never reused even after the ones before it are purged.
    /// </summary>
    private int _nextNumber = 1;

    /// <summary>
    /// The next network-wide message ID sequence. Separate from the local
    /// number because an MID must be unique among every BBS, not just this one.
    /// </summary>
    private int _nextMidSequence = 1;

    private readonly string _boardCall;

    /// <param name="path">Where the store lives.</param>
    /// <param name="boardCall">
    /// This BBS's callsign, used to build message IDs. FBB message IDs are
    /// <c>&lt;sequence&gt;_&lt;board&gt;</c> and must be unique across the
    /// network, so the board callsign is part of every one.
    /// </param>
    public BbsStore(string path, string boardCall)
    {
        _path = path ?? throw new ArgumentNullException(nameof(path));
        _boardCall = boardCall ?? throw new ArgumentNullException(nameof(boardCall));
    }

    /// <summary>Every message, newest first. Includes killed ones.</summary>
    public IReadOnlyList<BbsMessage> All
    {
        get { lock (_gate) return _messages.OrderByDescending(m => m.Number).ToList(); }
    }

    /// <summary>How many messages are held, including killed ones.</summary>
    public int Count { get { lock (_gate) return _messages.Count; } }

    /// <summary>The next message number that will be assigned.</summary>
    public int NextNumber { get { lock (_gate) return _nextNumber; } }

    // ------------------------------------------------------------ persistence

    /// <summary>
    /// Loads the store from disk. A missing file is an empty store, not an
    /// error: a new BBS has no messages yet, which is normal.
    /// </summary>
    public async Task LoadAsync(CancellationToken cancellationToken = default)
    {
        await _persistenceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!File.Exists(_path)) return;
            await using var stream = File.OpenRead(_path);
            var data = await JsonSerializer.DeserializeAsync<StoreFile>(stream, JsonOptions, cancellationToken)
                .ConfigureAwait(false);

            if (data is null) return;

            lock (_gate)
            {
                _messages.Clear();
                _messages.AddRange(data.Messages);
                _nextNumber = Math.Max(data.NextNumber, _messages.Count == 0 ? 1 : _messages.Max(m => m.Number) + 1);
                _nextMidSequence = data.NextMidSequence;
            }
        }
        catch (JsonException ex)
        {
            // A corrupt store must not stop the node starting, but it must not
            // be silently discarded either — the sysop needs to know their
            // messages are not there.
            throw new InvalidDataException(
                $"The BBS message store at '{_path}' could not be read: {ex.Message}. " +
                "It has been left in place; move it aside to start with an empty BBS.", ex);
        }
        finally
        {
            _persistenceGate.Release();
        }
    }

    /// <summary>
    /// Writes the store to disk. Called after every change.
    /// </summary>
    public async Task SaveAsync(CancellationToken cancellationToken = default)
    {
        await _persistenceGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        string? temp = null;
        try
        {
            byte[] snapshot;
            lock (_gate)
            {
                // Serialize under the state lock: message records and their lists
                // are mutable, so a shallow list copy is not a safe snapshot.
                snapshot = JsonSerializer.SerializeToUtf8Bytes(new StoreFile
                {
                    NextNumber = _nextNumber,
                    NextMidSequence = _nextMidSequence,
                    Messages = [.. _messages],
                }, JsonOptions);
            }

            // The folder can be gone - a fresh install, or a sysop tidying up -
            // and a mailbox that cannot save is worse than one that recreates
            // its own file.
            string? folder = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(folder)) Directory.CreateDirectory(folder);

            // A unique sibling avoids collisions and keeps the rename on the
            // same filesystem. Failed/cancelled writes leave the old file intact.
            temp = _path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            await File.WriteAllBytesAsync(temp, snapshot, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            File.Move(temp, _path, overwrite: true);
        }
        finally
        {
            if (temp is not null)
            {
                try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            _persistenceGate.Release();
        }
    }

    // --------------------------------------------------------------- writing

    /// <summary>
    /// Stores a new message, assigning it a number and a message ID.
    /// </summary>
    /// <returns>The stored message, with its number and MID filled in.</returns>
    public async Task<BbsMessage> StoreAsync(BbsMessage message, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            message.Number = _nextNumber++;

            if (message.Mid.Length == 0)
                message.Mid = NextMid();

            message.StoredAt = DateTimeOffset.UtcNow;

            if (message.Date.Length == 0)
                message.Date = DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss");

            _messages.Add(message);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return message;
    }

    /// <summary>
    /// Builds the next message ID: a sequence and the board's base callsign.
    /// <para>
    /// FBB limits a MID to twelve characters, and Packet.Fbb enforces it when
    /// it writes a proposal line, so a longer ID would not merely look odd - it
    /// would throw in the middle of a forwarding or RMS session. The sequence
    /// keeps IDs unique, so the board part is what gets shortened.
    /// </para>
    /// </summary>
    private string NextMid()
    {
        string sequence = (_nextMidSequence++).ToString(CultureInfo.InvariantCulture);

        string board = _boardCall;
        int dash = board.IndexOf('-');
        if (dash > 0) board = board[..dash];

        int room = 12 - sequence.Length - 1;
        if (room < 1) return sequence[..Math.Min(12, sequence.Length)];
        if (board.Length > room) board = board[..room];

        return sequence + "_" + board;
    }

    /// <summary>
    /// Stores a message received from another BBS, keeping its own MID so a
    /// re-sent copy is recognised rather than duplicated.
    /// </summary>
    /// <returns>The message, or null when one with that MID is already held.</returns>
    public Task<BbsMessage?> StoreForwardedAsync(
        BbsMessage message, CancellationToken cancellationToken = default) =>
        StoreForwardedCoreAsync(message, null, cancellationToken);

    /// <summary>Stores inbound mail and records its ingress peer to prevent echo.</summary>
    public Task<BbsMessage?> StoreForwardedAsync(
        BbsMessage message, string ingressPeer, CancellationToken cancellationToken = default) =>
        StoreForwardedCoreAsync(message, NormalizePeer(ingressPeer), cancellationToken);

    private async Task<BbsMessage?> StoreForwardedCoreAsync(
        BbsMessage message, string? ingressPeer, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (string.IsNullOrWhiteSpace(message.Mid))
            throw new ArgumentException("A forwarded message must have a MID.", nameof(message));

        lock (_gate)
        {
            if (_messages.Any(m =>
                string.Equals(m.Mid, message.Mid, StringComparison.OrdinalIgnoreCase)))
                return null;

            message.Number = _nextNumber++;
            if (ingressPeer is not null) message.IngressPeer = ingressPeer;
            _messages.Add(message);
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return message;
    }

    /// <summary>
    /// Records successful completion for a specific peer. Idempotent, and
    /// writes through even on a repeat call so a previous failed save can be retried.
    /// Returns false if the message no longer exists.
    /// </summary>
    public async Task<bool> MarkForwardedAsync(int number, string peer, CancellationToken cancellationToken = default)
    {
        peer = NormalizePeer(peer);
        lock (_gate)
        {
            var message = _messages.FirstOrDefault(m => m.Number == number);
            if (message is null) return false;
            if (!message.HasBeenForwardedTo(peer)) message.ForwardedTo.Add(peer);
        }
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }

    private static string NormalizePeer(string peer)
    {
        if (string.IsNullOrWhiteSpace(peer))
            throw new ArgumentException("A peer callsign is required.", nameof(peer));
        return peer.Trim().ToUpperInvariant();
    }

    /// <summary>Marks a message as read by a callsign.</summary>
    public async Task MarkReadAsync(int number, string callsign, CancellationToken cancellationToken = default)
    {
        bool changed;
        lock (_gate)
        {
            var msg = _messages.FirstOrDefault(m => m.Number == number);
            changed = msg is not null && !msg.HasBeenReadBy(callsign);
            if (changed) msg!.ReadBy.Add(callsign);
        }

        if (changed) await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Kills a message. The record stays so the number is never reused, and so
    /// a listing can still show what was there.
    /// </summary>
    public async Task<bool> KillAsync(int number, CancellationToken cancellationToken = default)
    {
        bool found;
        lock (_gate)
        {
            var msg = _messages.FirstOrDefault(m => m.Number == number);
            found = msg is not null && !msg.Killed;
            if (found) msg!.Killed = true;
        }

        if (found) await SaveAsync(cancellationToken).ConfigureAwait(false);
        return found;
    }

    // --------------------------------------------------------------- queries

    /// <summary>Whether an MID is held, including killed records, case-insensitively.</summary>
    public bool ContainsMid(string mid)
    {
        if (string.IsNullOrWhiteSpace(mid)) return false;
        lock (_gate) return _messages.Any(m => string.Equals(m.Mid, mid, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Returns non-killed bookkeeping candidates not received from or completed
    /// for this peer. This is not routing or authorization: callers must apply
    /// explicit routing policy, especially for private mail, before offering it.
    /// The legacy global Forwarded flag is not evidence of delivery to this peer.
    /// </summary>
    public IReadOnlyList<BbsMessage> PendingForwardFor(string peer)
    {
        peer = NormalizePeer(peer);
        lock (_gate)
            return _messages.Where(m => !m.Killed &&
                !string.Equals(m.IngressPeer, peer, StringComparison.OrdinalIgnoreCase) &&
                !m.HasBeenForwardedTo(peer)).OrderBy(m => m.Number).ToList();
    }

    /// <summary>
    /// Every message the board holds, newest first, for the mailbox window a
    /// sysop uses. This is the sysop's view, not a user's: it includes private
    /// mail addressed to other stations, which is why it is only reachable
    /// from the desktop program.
    /// </summary>
    public IReadOnlyList<BbsMessage> VisibleToSysop()
    {
        lock (_gate)
        {
            return _messages
                .Where(m => !m.Killed)
                .OrderByDescending(m => m.Number)
                .ToList();
        }
    }

    /// <summary>Finds a message by its number.</summary>
    public BbsMessage? Find(int number)
    {
        lock (_gate) return _messages.FirstOrDefault(m => m.Number == number);
    }

    /// <summary>
    /// Every message a callsign can see: private mail addressed to them, and
    /// every bulletin.
    /// </summary>
    public IReadOnlyList<BbsMessage> VisibleTo(string callsign)
    {
        lock (_gate)
        {
            return _messages
                .Where(m => !m.Killed && (
                    m.Type == B2MessageType.Bulletin ||
                    m.Involves(callsign)))
                .OrderByDescending(m => m.Number)
                .ToList();
        }
    }

    /// <summary>
    /// New messages for a callsign: everything they can see that they have not
    /// read yet.
    /// </summary>
    public IReadOnlyList<BbsMessage> UnreadFor(string callsign)
    {
        lock (_gate)
        {
            return _messages
                .Where(m => !m.Killed && !m.HasBeenReadBy(callsign) && (
                    m.Type == B2MessageType.Bulletin ||
                    m.Involves(callsign)))
                .OrderBy(m => m.Number)
                .ToList();
        }
    }

    /// <summary>Every distinct bulletin area in use.</summary>
    public IReadOnlyList<string> Areas
    {
        get
        {
            lock (_gate)
            {
                return _messages
                    .Where(m => !m.Killed && m.Type == B2MessageType.Bulletin && m.To.Count > 0)
                    .Select(m => m.To[0].ToUpperInvariant())
                    .Distinct()
                    .OrderBy(a => a)
                    .ToList();
            }
        }
    }

    /// <summary>Messages held for forwarding on to another station.</summary>
    public IReadOnlyList<BbsMessage> PendingForward
    {
        get
        {
            lock (_gate)
                return _messages.Where(m => !m.Killed && !m.Forwarded).OrderBy(m => m.Number).ToList();
        }
    }

    // ---------------------------------------------------------------- upkeep

    /// <summary>
    /// Removes exactly the messages named. An expiry run builds its plan first
    /// and hands it here, so what goes is what the sysop saw counted, not a
    /// fresh decision made while the file is being written.
    /// </summary>
    /// <returns>How many were removed.</returns>
    public async Task<int> RemoveMessagesAsync(
        IEnumerable<int> numbers, CancellationToken cancellationToken = default)
    {
        var set = numbers.ToHashSet();
        if (set.Count == 0) return 0;

        int removed;
        lock (_gate) removed = _messages.RemoveAll(m => set.Contains(m.Number));

        if (removed > 0) await SaveAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }

    /// <summary>
    /// Renames a bulletin area on every bulletin in it. A rename rather than a
    /// delete and a re-post: the messages keep their numbers, dates and read
    /// marks, so a reader who saw the old area name does not see them as new.
    /// </summary>
    /// <returns>How many bulletins were changed.</returns>
    public async Task<int> RenameAreaAsync(
        string from, string to, CancellationToken cancellationToken = default)
    {
        to = to.Trim().ToUpperInvariant();
        if (to.Length == 0) return 0;

        int changed = 0;
        lock (_gate)
        {
            foreach (var message in _messages)
            {
                if (message.Killed || message.Type != B2MessageType.Bulletin || message.To.Count == 0) continue;
                if (!string.Equals(message.To[0], from, StringComparison.OrdinalIgnoreCase)) continue;

                message.To[0] = to;
                changed++;
            }
        }

        if (changed > 0) await SaveAsync(cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>
    /// Removes messages that are finished with: killed, older than the hold
    /// time, and not a bulletin that is still unread.
    /// </summary>
    /// <returns>How many were removed.</returns>
    public async Task<int> PurgeAsync(TimeSpan maxAge, CancellationToken cancellationToken = default)
    {
        var cutoff = DateTimeOffset.UtcNow - maxAge;
        int removed;

        lock (_gate)
        {
            removed = _messages.RemoveAll(m =>
                m.Killed ||
                (m.StoredAt < cutoff && m.Type != B2MessageType.Bulletin));

            // Bulletins older than the hold time go too, but only once they
            // have been forwarded: an unforwarded bulletin still has work to do.
            removed += _messages.RemoveAll(m =>
                m.StoredAt < cutoff && m.Type == B2MessageType.Bulletin && m.Forwarded);
        }

        if (removed > 0) await SaveAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }

    /// <summary>
    /// Replaces the whole store's contents. Used when a sysop restores a
    /// backup, and by tests.
    /// </summary>
    public async Task ReplaceAllAsync(
        IEnumerable<BbsMessage> messages, int nextNumber, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _messages.Clear();
            _messages.AddRange(messages);
            _nextNumber = nextNumber;
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    // ----------------------------------------------------------- serialisation

    private sealed class StoreFile
    {
        public int NextNumber { get; set; } = 1;
        public int NextMidSequence { get; set; } = 1;
        public List<BbsMessage> Messages { get; set; } = [];
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };
}
