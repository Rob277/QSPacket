using System.Collections.Concurrent;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QSPacket.Core.Licensing;

/// <summary>
/// The node's licence database: who is allowed to do what, and how we know.
/// <para>
/// Three modes, chosen by the sysop:
/// </para>
/// <list type="bullet">
/// <item>
/// <b>FullLocalDatabase</b> — the whole FCC amateur database is imported
/// locally. Lookups never touch the network.
/// </item>
/// <item>
/// <b>CacheWithLookup</b> — a small cache, with unknown callsigns looked up on
/// demand. This is the only mode that reaches the network, and only when the
/// sysop has separately enabled on-demand lookup.
/// </item>
/// <item>
/// <b>CacheOnly</b> — the default. An unknown callsign stays unknown and is
/// treated as unprivileged.
/// </item>
/// </list>
/// <para>
/// The rule throughout: <b>absence of data is not permission</b>. A callsign we
/// cannot resolve fails privilege checks. We never guess in the operator's
/// favour, because the cost of being wrong is an unlicensed transmission.
/// </para>
/// </summary>
public sealed class LicenseDatabase
{
    private readonly ConcurrentDictionary<string, LicenseRecord> _records =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly ConcurrentDictionary<string, LicenseRecord> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly object _persistGate = new();

    public LicenseDatabase(LicenseDatabaseOptions? options = null)
    {
        Options = options ?? new LicenseDatabaseOptions();
    }

    public LicenseDatabaseOptions Options { get; }

    /// <summary>How many licence records are held.</summary>
    public int RecordCount => _records.Count;

    /// <summary>How many cached lookups are held.</summary>
    public int CacheCount => _cache.Count;

    /// <summary>
    /// A record the database already holds, with no lookup of any kind.
    /// <para>
    /// The table row hints read this. A pointer passing over a row must not
    /// start a network request, so the answer here is only what is in memory or
    /// on disk. False means "not looked up", not "not licensed": the caller
    /// must say so in those words rather than implying a denial.
    /// </para>
    /// </summary>
    public bool TryGetCached(string callsign, out LicenseRecord? record)
    {
        record = null;

        string bare = Bare(callsign);
        if (bare.Length == 0) return false;

        if (Options.Overrides.TryGetValue(bare, out var overridden))
        {
            record = overridden;
            return true;
        }

        if (_records.TryGetValue(bare, out var local))
        {
            record = local;
            return true;
        }

        if (_cache.TryGetValue(bare, out var cached))
        {
            record = cached;
            return true;
        }

        return false;
    }

    /// <summary>When the local database was last built or loaded.</summary>
    public DateTimeOffset? DatabaseAsOf { get; private set; }

    /// <summary>
    /// Optional on-demand lookup. Only consulted when the mode permits it and
    /// the sysop has enabled it; otherwise it is never called.
    /// </summary>
    public ILicenseLookupProvider? NetworkProvider { get; set; }

    // ------------------------------------------------------------------ lookup

    /// <summary>
    /// Resolves a callsign. SSIDs are stripped: W1ABC-7 and W1ABC are the same
    /// licensee, and treating them differently would be both wrong and a way to
    /// evade a deny list.
    /// </summary>
    public async Task<LicenseLookupResult> LookupAsync(
        string callsign, CancellationToken cancellationToken = default)
    {
        string bare = Bare(callsign);

        if (bare.Length == 0)
            return LicenseLookupResult.NotFound(callsign, "No callsign was supplied.");

        // A sysop override wins over everything, including a stale database.
        if (Options.Overrides.TryGetValue(bare, out var overridden))
        {
            return LicenseLookupResult.ForRecord(
                bare, overridden, LicenseLookupSource.SysopOverride, DateTimeOffset.UtcNow);
        }

        // The full local database, when it holds a record.
        if (_records.TryGetValue(bare, out var local))
        {
            return LicenseLookupResult.ForRecord(
                bare, local, LicenseLookupSource.LocalDatabase, DatabaseAsOf);
        }

        // A previously resolved callsign.
        if (_cache.TryGetValue(bare, out var cached))
        {
            return LicenseLookupResult.ForRecord(
                bare, cached, LicenseLookupSource.Cache, DatabaseAsOf);
        }

        // On-demand lookup: only in the mode that permits it, only when the
        // sysop enabled it, and only when a provider exists. Three separate
        // conditions, because this is the one path that touches the network.
        if (Options.Mode == Config.CallsignDbMode.CacheWithLookup &&
            Options.OnDemandLookupEnabled &&
            NetworkProvider is not null)
        {
            var fetched = await NetworkProvider.LookupAsync(bare, cancellationToken);

            if (fetched is not null)
            {
                _cache[bare] = fetched;
                PersistCache();
                return LicenseLookupResult.ForRecord(
                    bare, fetched, LicenseLookupSource.NetworkLookup, DateTimeOffset.UtcNow);
            }

            return LicenseLookupResult.NotFound(
                bare, $"No licence record found for {bare}.");
        }

        // Unknown. This is the expected outcome in CacheOnly mode, and it is
        // not an error: it simply means no privileges are granted.
        return LicenseLookupResult.NotFound(
            bare,
            Options.Mode == Config.CallsignDbMode.CacheOnly
                ? $"{bare} is not in the local cache. The database is in cache-only mode, " +
                  "so no network lookup is attempted."
                : $"No licence record found for {bare}.");
    }

    /// <summary>
    /// Resolves a callsign, following a club station's trustee when the club
    /// itself has no operator class.
    /// <para>
    /// A club station is operated under a control operator's licence, so the
    /// trustee's class is the one that determines what the station may do.
    /// </para>
    /// </summary>
    public async Task<LicenseLookupResult> LookupWithTrusteeAsync(
        string callsign, CancellationToken cancellationToken = default)
    {
        var result = await LookupAsync(callsign, cancellationToken);

        if (result.Record is not { IsClub: true, TrusteeCallsign: { Length: > 0 } trustee })
            return result;

        var trusteeResult = await LookupAsync(trustee, cancellationToken);
        if (!trusteeResult.Found) return result;

        // Re-present the club under the trustee's class, keeping the club's own
        // callsign and name.
        var effective = new LicenseRecord
        {
            Callsign = result.Record.Callsign,
            Class = trusteeResult.Record!.Class,
            Status = result.Record.Status,
            FirstName = result.Record.FirstName,
            IsClub = true,
            TrusteeCallsign = trustee,
            GrantDate = result.Record.GrantDate,
            ExpiryDate = result.Record.ExpiryDate,
        };

        return LicenseLookupResult.ForRecord(
            result.Callsign, effective, result.Source, result.DataAsOf);
    }

    // ------------------------------------------------------------------ loading

    /// <summary>
    /// Loads records into the local database, replacing anything already there.
    /// <para>
    /// <b>Callsigns are not unique in the FCC data.</b> The live database has
    /// 1,702,812 records but only 1,608,752 distinct callsigns: 85,203 callsigns
    /// appear more than once, because a call sign is reissued and its history is
    /// retained. <c>AA0AC</c> is both an Extra that expired in 2000 and an
    /// active Extra granted in 2025.
    /// </para>
    /// <para>
    /// A naive last-wins assignment would therefore let an expired record
    /// overwrite an active one, and the node would refuse a perfectly valid
    /// licence — or, worse, grant access on a cancelled one. So when a callsign
    /// repeats, the more authoritative record wins.
    /// </para>
    /// </summary>
    public void Load(IEnumerable<LicenseRecord> records)
    {
        _records.Clear();
        int superseded = 0;

        foreach (var record in records)
        {
            if (_records.TryGetValue(record.Callsign, out var existing))
            {
                superseded++;
                if (!IsMoreAuthoritative(record, existing)) continue;
            }

            _records[record.Callsign] = record;
        }

        SupersededRecordCount = superseded;
        DatabaseAsOf = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// How many duplicate records were resolved during the last load. Reported
    /// so an import can show that the duplicates were seen and handled rather
    /// than silently dropped.
    /// </summary>
    public int SupersededRecordCount { get; private set; }

    /// <summary>
    /// Decides which of two records for the same callsign to keep.
    /// <para>
    /// An operable licence always beats a non-operable one, because that is the
    /// record that describes what the licensee may do today. Between two
    /// operable records, or two non-operable ones, the more recent grant wins:
    /// a reissued call sign supersedes its own history.
    /// </para>
    /// </summary>
    private static bool IsMoreAuthoritative(LicenseRecord candidate, LicenseRecord existing)
    {
        if (candidate.IsOperable != existing.IsOperable)
            return candidate.IsOperable;

        // A known class beats an unknown one at equal operability, so a club
        // record does not displace a resolvable individual record.
        if ((candidate.Class != LicenseClass.Unknown) != (existing.Class != LicenseClass.Unknown))
            return candidate.Class != LicenseClass.Unknown;

        // Otherwise the later grant date wins; a record with no date loses.
        if (candidate.GrantDate.HasValue != existing.GrantDate.HasValue)
            return candidate.GrantDate.HasValue;

        if (candidate.GrantDate.HasValue && existing.GrantDate.HasValue)
            return candidate.GrantDate > existing.GrantDate;

        return false;
    }

    /// <summary>Adds or replaces one record, keeping the more authoritative one.</summary>
    public void Add(LicenseRecord record)
    {
        if (_records.TryGetValue(record.Callsign, out var existing) &&
            !IsMoreAuthoritative(record, existing))
        {
            return;
        }

        _records[record.Callsign] = record;
    }

    /// <summary>True when the local database holds a record for this callsign.</summary>
    public bool Contains(string callsign) => _records.ContainsKey(Bare(callsign));

    public void Clear()
    {
        _records.Clear();
        DatabaseAsOf = null;
    }

    // -------------------------------------------------------------- persistence

    /// <summary>
    /// Saves the local database to disk.
    /// <para>
    /// Compressed, because the raw JSON is about 344 MB for the full FCC
    /// database and gzip takes that to roughly a tenth of the size. A sysop on
    /// a Raspberry Pi's SD card cares about that difference, and decompression
    /// on load costs far less than reading the extra bytes.
    /// </para>
    /// <para>
    /// Written to a temporary file and then moved into place, so an interrupted
    /// save cannot leave a half-written database that would silently return
    /// wrong answers on the next start.
    /// </para>
    /// </summary>
    public async Task SaveAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = new PersistedDatabase
        {
            SavedAt = DateTimeOffset.UtcNow,
            Records = _records.Values.ToList(),
        };

        await WriteAtomicAsync(path, payload, cancellationToken);
    }

    /// <summary>
    /// Loads the local database from disk. A missing file is not an error: it
    /// means the database has not been built yet.
    /// <para>
    /// Handles both the compressed form written now and the uncompressed form
    /// written before compression was added, so an existing database is not
    /// thrown away by an upgrade.
    /// </para>
    /// </summary>
    public async Task<bool> LoadAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return false;

        try
        {
            await using var file = File.OpenRead(path);
            await using var stream = OpenPossiblyCompressed(file);

            var payload = await JsonSerializer.DeserializeAsync<PersistedDatabase>(
                stream, JsonOptions, cancellationToken);

            if (payload?.Records is null) return false;

            Load(payload.Records);
            DatabaseAsOf = payload.SavedAt;
            return true;
        }
        catch (JsonException)
        {
            // A corrupt database must not crash the node, and must not be
            // silently treated as empty either: the caller decides.
            return false;
        }
        catch (InvalidDataException)
        {
            // Not a valid gzip stream and not valid JSON either.
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    /// <summary>
    /// Wraps the stream in a decompressor when the file is gzip, and passes it
    /// through unchanged otherwise.
    /// </summary>
    private static Stream OpenPossiblyCompressed(Stream file)
    {
        // Gzip files start with the magic bytes 0x1F 0x8B. Reading two bytes to
        // check is cheaper than trying and catching, and it lets both formats
        // coexist without a version flag in the payload.
        Span<byte> magic = stackalloc byte[2];
        int read = file.Read(magic);
        file.Seek(0, SeekOrigin.Begin);

        if (read == 2 && magic[0] == 0x1F && magic[1] == 0x8B)
            return new GZipStream(file, CompressionMode.Decompress);

        return file;
    }

    /// <summary>Saves the cache of previously resolved callsigns.</summary>
    public async Task SaveCacheAsync(string path, CancellationToken cancellationToken = default)
    {
        var payload = new PersistedDatabase
        {
            SavedAt = DateTimeOffset.UtcNow,
            Records = _cache.Values.ToList(),
        };

        await WriteAtomicAsync(path, payload, cancellationToken);
    }

    /// <summary>Loads the cache of previously resolved callsigns.</summary>
    public async Task<bool> LoadCacheAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path)) return false;

        try
        {
            await using var stream = File.OpenRead(path);
            var payload = await JsonSerializer.DeserializeAsync<PersistedDatabase>(
                stream, JsonOptions, cancellationToken);

            if (payload?.Records is null) return false;

            foreach (var record in payload.Records)
                _cache[record.Callsign] = record;

            return true;
        }
        catch (JsonException) { return false; }
        catch (IOException) { return false; }
    }

    private void PersistCache()
    {
        if (Options.CachePath.Length == 0) return;

        lock (_persistGate)
        {
            try
            {
                var payload = new PersistedDatabase
                {
                    SavedAt = DateTimeOffset.UtcNow,
                    Records = _cache.Values.ToList(),
                };

                string json = JsonSerializer.Serialize(payload, JsonOptions);
                File.WriteAllText(Options.CachePath, json);
            }
            catch (IOException)
            {
                // A cache that cannot be written is not worth failing a lookup
                // over; the in-memory copy still works.
            }
        }
    }

    /// <summary>
    /// Writes the payload to a temporary file and moves it into place.
    /// </summary>
    private static async Task WriteAtomicAsync(
        string path, PersistedDatabase payload, CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(path) ?? ".";
        Directory.CreateDirectory(directory);

        string temp = path + ".tmp";

        await using (var file = File.Create(temp))
        await using (var compressed = new GZipStream(file, CompressionLevel.Optimal))
        {
            await JsonSerializer.SerializeAsync(compressed, payload, JsonOptions, cancellationToken);
        }

        // Move over the target in one step, so a crash cannot leave a partial file.
        File.Move(temp, path, overwrite: true);
    }

    // ----------------------------------------------------------------- helpers

    /// <summary>
    /// Strips an SSID. W1ABC-7 and W1ABC are the same licensee, and treating
    /// them as different people would let someone evade a deny list by
    /// connecting with a different SSID.
    /// </summary>
    public static string Bare(string callsign)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return "";

        string trimmed = callsign.Trim().ToUpperInvariant();
        int dash = trimmed.IndexOf('-');
        return dash > 0 ? trimmed[..dash] : trimmed;
    }

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        // Defaults are omitted, which matters at this scale: writing
        // "IsClub":false for 1.5 million non-club records would add roughly
        // 24 MB of pure noise to a file that is already the largest thing the
        // node owns.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
        Converters = { new JsonStringEnumConverter() },
    };

    private sealed class PersistedDatabase
    {
        public DateTimeOffset SavedAt { get; set; }
        public List<LicenseRecord> Records { get; set; } = [];
    }
}

/// <summary>
/// Settings for the licence database.
/// </summary>
public sealed class LicenseDatabaseOptions
{
    /// <summary>Which resolution strategy to use.</summary>
    public Config.CallsignDbMode Mode { get; set; } = Config.CallsignDbMode.CacheOnly;

    /// <summary>
    /// Whether on-demand network lookup is permitted. Off by default, and only
    /// consulted in <see cref="Config.CallsignDbMode.CacheWithLookup"/> mode.
    /// </summary>
    public bool OnDemandLookupEnabled { get; set; }

    /// <summary>Where the full local database is stored.</summary>
    public string DatabasePath { get; set; } = "";

    /// <summary>Where the small cache of resolved callsigns is stored.</summary>
    public string CachePath { get; set; } = "";

    /// <summary>
    /// Sysop-supplied records that override everything else. Useful for
    /// correcting a stale database or for a local arrangement.
    /// </summary>
    public Dictionary<string, LicenseRecord> Overrides { get; set; } =
        new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Something that can look a callsign up over the network. Implemented
/// separately so the database itself has no networking code and can be tested
/// without one.
/// </summary>
public interface ILicenseLookupProvider
{
    /// <summary>
    /// Looks up a callsign. Returns null when no record exists. Throws on
    /// network failure, which the caller reports rather than swallowing.
    /// </summary>
    Task<LicenseRecord?> LookupAsync(string callsign, CancellationToken cancellationToken = default);
}
