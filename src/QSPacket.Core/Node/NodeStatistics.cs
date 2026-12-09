using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace QSPacket.Core.Node;

/// <summary>
/// One port's traffic for one day.
/// <para>
/// A day record is the smallest thing a sysop ever asks for ("what did port 2
/// carry on Tuesday"), so the file is organised by day first and port second.
/// </para>
/// </summary>
public sealed class StatisticsPortDay
{
    public int PortNum { get; set; }

    public long Tx { get; set; }

    public long Rx { get; set; }

    public long Bad { get; set; }
}

/// <summary>
/// What the node did on one UTC day.
/// <para>
/// Counters only: nothing here names a message or quotes a line, so the file
/// can be handed to a helper without leaking what people wrote.
/// </para>
/// </summary>
public sealed class StatisticsDay
{
    /// <summary>The day in UTC, as yyyy-MM-dd. UTC because a day that moves with
    /// daylight saving makes two days of one and one of none.</summary>
    public string Date { get; set; } = "";

    public Dictionary<int, StatisticsPortDay> Ports { get; set; } = [];

    /// <summary>Distinct stations heard, in the order they were first heard.
    /// Capped, because a node at the edge of a busy area could otherwise grow a
    /// file without limit from one day of beacons.</summary>
    public List<string> Stations { get; set; } = [];

    /// <summary>Stations beyond the cap on this day, counted but not named.</summary>
    public int StationsOmitted { get; set; }

    public int ConnectsAccepted { get; set; }

    public int ConnectsRefused { get; set; }

    /// <summary>Refusals grouped by the first word of the reason the node gave,
    /// so "licence", "blocked" and "busy" are told apart without storing text.</summary>
    public Dictionary<string, int> RefusalReasons { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public int MessagesLeft { get; set; }

    public int MessagesSent { get; set; }

    public int ForwardsOk { get; set; }

    public int ForwardsFailed { get; set; }

    public long UptimeSeconds { get; set; }

    /// <summary>Frames in and out on every port that day.</summary>
    [JsonIgnore]
    public long FramesTx => Ports.Values.Sum(p => p.Tx);

    [JsonIgnore]
    public long FramesRx => Ports.Values.Sum(p => p.Rx);

    [JsonIgnore]
    public long Frames => FramesTx + FramesRx;

    [JsonIgnore]
    public int StationsSeen => Stations.Count + StationsOmitted;
}

/// <summary>The numbers a day file is allowed to hold.</summary>
public static class StatisticsLimits
{
    public const int DefaultRetentionDays = 90;

    /// <summary>Ten years. Beyond that the file is an archive, not a statistic.</summary>
    public const int MaxRetentionDays = 3650;

    public const int MaxStationsPerDay = 500;

    /// <summary>How often the collector writes. Once a second would wear the
    /// disk out for numbers nobody reads that closely.</summary>
    public static readonly TimeSpan SaveInterval = TimeSpan.FromSeconds(60);

    public static int ClampRetention(int days) => Math.Clamp(days, 0, MaxRetentionDays);
}

/// <summary>The kept days, and the file they live in.</summary>
public sealed class StatisticsStore
{
    public const string FileName = "stats.json";

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private readonly string _path;
    private readonly List<StatisticsDay> _days = [];

    public StatisticsStore(string path, int retentionDays)
    {
        _path = path;
        RetentionDays = StatisticsLimits.ClampRetention(retentionDays);
    }

    public string Path => _path;

    /// <summary>Days kept, including today. Zero means today only.</summary>
    public int RetentionDays { get; set; }

    /// <summary>Newest first, as a sysop reads a table.</summary>
    public IReadOnlyList<StatisticsDay> Days =>
        _days.OrderByDescending(d => d.Date, StringComparer.Ordinal).ToList();

    public static string PathFor(string configPath) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(configPath) ?? ".", FileName);

    public static string DateKey(DateTimeOffset now) =>
        now.UtcDateTime.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>
    /// Reads the file. A missing or broken file is an empty store: statistics
    /// are worth having, but not worth a node that will not start.
    /// </summary>
    public static StatisticsStore Load(string path, int retentionDays)
    {
        var store = new StatisticsStore(path, retentionDays);

        try
        {
            if (!File.Exists(path)) return store;

            var saved = JsonSerializer.Deserialize<Saved>(File.ReadAllText(path), Json);
            if (saved?.Days is null) return store;

            foreach (var day in saved.Days)
            {
                if (!IsDateKey(day.Date)) continue;
                day.Ports ??= [];
                day.Stations ??= [];
                day.RefusalReasons ??= new(StringComparer.OrdinalIgnoreCase);
                store._days.RemoveAll(d => d.Date == day.Date);
                store._days.Add(day);
            }

            store.ApplyRetention(DateTimeOffset.UtcNow);
        }
        catch (JsonException) { /* a broken file reads as empty */ }
        catch (IOException) { /* a file in use reads as empty */ }
        catch (UnauthorizedAccessException) { /* a protected folder reads as empty */ }

        return store;
    }

    /// <summary>The record for the day that <paramref name="now"/> falls in, created on first use.</summary>
    public StatisticsDay For(DateTimeOffset now)
    {
        string key = DateKey(now);
        var day = _days.FirstOrDefault(d => d.Date == key);
        if (day is not null) return day;

        day = new StatisticsDay { Date = key };
        _days.Add(day);
        Prune(now);

        return day;
    }

    // ------------------------------------------------------------------ updates

    /// <summary>Adds traffic deltas, skipping a negative delta: a counter that
    /// went backwards means a port restarted, not minus forty frames.</summary>
    public void RecordFrames(int portNum, long txDelta, long rxDelta, long badDelta, DateTimeOffset now)
    {
        var day = For(now);

        if (!day.Ports.TryGetValue(portNum, out var port))
        {
            port = new StatisticsPortDay { PortNum = portNum };
            day.Ports[portNum] = port;
        }

        port.Tx += Math.Max(0, txDelta);
        port.Rx += Math.Max(0, rxDelta);
        port.Bad += Math.Max(0, badDelta);
    }

    /// <summary>Remembers a station once a day. False when the day is full.</summary>
    public bool RecordStation(string callsign, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(callsign)) return false;

        var day = For(now);
        string call = callsign.Trim().ToUpperInvariant();

        if (day.Stations.Any(s => string.Equals(s, call, StringComparison.OrdinalIgnoreCase))) return true;

        if (day.Stations.Count >= StatisticsLimits.MaxStationsPerDay)
        {
            day.StationsOmitted++;
            return false;
        }

        day.Stations.Add(call);
        return true;
    }

    public void RecordConnect(bool allowed, string reason, DateTimeOffset now)
    {
        var day = For(now);

        if (allowed)
        {
            day.ConnectsAccepted++;
            return;
        }

        day.ConnectsRefused++;
        string group = ReasonGroup(reason);
        day.RefusalReasons[group] = day.RefusalReasons.TryGetValue(group, out int count) ? count + 1 : 1;
    }

    /// <summary>One message left on the shelf, or one sent out by forwarding.</summary>
    public void RecordMessage(bool left, DateTimeOffset now)
    {
        var day = For(now);
        if (left) day.MessagesLeft++;
        else day.MessagesSent++;
    }

    public void RecordForward(bool ok, DateTimeOffset now)
    {
        var day = For(now);
        if (ok) day.ForwardsOk++;
        else day.ForwardsFailed++;
    }

    /// <summary>
    /// The part of today the node has been running, not the whole day: uptime
    /// of a node started at noon is twelve hours, however long the day is.
    /// </summary>
    public void RecordUptime(DateTimeOffset startedAt, DateTimeOffset now)
    {
        var day = For(now);

        DateTimeOffset endOfDay = new DateTimeOffset(now.UtcDateTime.Date.AddDays(1), TimeSpan.Zero);
        DateTimeOffset startOfDay = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);

        DateTimeOffset from = startedAt > startOfDay ? startedAt : startOfDay;
        DateTimeOffset to = now < endOfDay ? now : endOfDay;

        long seconds = (long)Math.Max(0, (to - from).TotalSeconds);
        if (seconds > day.UptimeSeconds) day.UptimeSeconds = seconds;
    }

    // ------------------------------------------------------------------- totals

    public StatisticsTotals Totals()
    {
        var days = _days;
        var busiest = days.OrderByDescending(d => d.Frames).FirstOrDefault();

        return new StatisticsTotals(
            days.Sum(d => d.FramesTx),
            days.Sum(d => d.FramesRx),
            days.Sum(d => d.ConnectsAccepted),
            days.Sum(d => d.ConnectsRefused),
            days.Sum(d => d.MessagesLeft),
            days.Sum(d => d.MessagesSent),
            days.Sum(d => d.ForwardsOk),
            days.Sum(d => d.ForwardsFailed),
            days.Sum(d => d.StationsSeen),
            days.Sum(d => d.UptimeSeconds),
            busiest?.Date ?? "",
            busiest?.Frames ?? 0);
    }

    // ---------------------------------------------------------------- retention

    /// <summary>
    /// Drops days the retention no longer keeps. A day is kept when it is one of
    /// the newest <see cref="RetentionDays"/> days on or before today.
    /// </summary>
    public int ApplyRetention(DateTimeOffset now)
    {
        int before = _days.Count;
        Prune(now);
        return before - _days.Count;
    }

    private void Prune(DateTimeOffset now)
    {
        // Zero means today only, not nothing: a file that keeps no day at all
        // would lose the day it is counting.
        int keep = Math.Max(1, StatisticsLimits.ClampRetention(RetentionDays));
        string today = DateKey(now);

        _days.Sort((a, b) => string.CompareOrdinal(b.Date, a.Date));

        var kept = new List<StatisticsDay>(_days.Count);
        int keptDays = 0;

        foreach (var day in _days)
        {
            // A future day is a clock that moved, not a day to show.
            if (string.CompareOrdinal(day.Date, today) > 0) continue;

            if (keptDays >= keep) continue;

            kept.Add(day);
            keptDays++;
        }

        _days.Clear();
        _days.AddRange(kept);
    }

    // -------------------------------------------------------------------- file

    /// <summary>Writes the file. A failure to write does not stop the node.</summary>
    public void Save()
    {
        try
        {
            string? dir = System.IO.Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            var saved = new Saved { Days = Days.ToList() };
            string temp = _path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(saved, Json));

            // Replace, not append: a half-written day file would be read as a
            // broken one and lose the whole history.
            File.Move(temp, _path, overwrite: true);
        }
        catch (IOException) { /* the next save tries again */ }
        catch (UnauthorizedAccessException) { /* read-only folder: keep working in memory */ }
    }

    // ------------------------------------------------------------------ helpers

    private static bool IsDateKey(string? value) =>
        value is { Length: 10 }
        && DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out _);

    /// <summary>The first word of a reason, lower case, for the refusal groups.</summary>
    private static string ReasonGroup(string reason)
    {
        string word = (reason ?? "").Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault() ?? "other";

        word = new string(word.Where(char.IsLetterOrDigit).ToArray()).ToLowerInvariant();
        return word.Length == 0 ? "other" : word;
    }

    private sealed class Saved
    {
        public List<StatisticsDay>? Days { get; set; }
    }
}

/// <summary>The kept days added together.</summary>
public sealed record StatisticsTotals(
    long FramesTx,
    long FramesRx,
    int ConnectsAccepted,
    int ConnectsRefused,
    int MessagesLeft,
    int MessagesSent,
    int ForwardsOk,
    int ForwardsFailed,
    int StationsSeen,
    long UptimeSeconds,
    string BusiestDay,
    long BusiestDayFrames);

/// <summary>Bar heights for the small chart, worked out where they can be tested.</summary>
public static class StatisticsChart
{
    /// <summary>
    /// Heights scaled to the largest value. A day with traffic always has a bar
    /// at least one pixel tall, so a quiet day cannot look like no day at all.
    /// </summary>
    public static IReadOnlyList<double> BarHeights(IReadOnlyList<long> values, double maxHeight)
    {
        if (values.Count == 0 || maxHeight <= 0) return [];

        long max = values.Max();
        if (max <= 0) return values.Select(_ => 0d).ToList();

        return values.Select(v => v <= 0 ? 0d : Math.Max(1, Math.Round(maxHeight * v / max, 1))).ToList();
    }
}

/// <summary>One port's counters as the collector found them.</summary>
public readonly record struct StatisticsPortSample(int PortNum, long Tx, long Rx, long Bad);

/// <summary>
/// Turns the node's running counters into daily records.
/// <para>
/// It samples rather than counting in the frame path: a node that increments a
/// file counter on every frame pays for that on every frame, and the numbers
/// here are read once a day at most. The first sample of a port only sets the
/// baseline, so a node started at noon does not credit the morning's traffic to
/// the day it started.
/// </para>
/// </summary>
public sealed class StatisticsCollector
{
    private readonly StatisticsStore _store;
    private readonly Dictionary<int, (long Tx, long Rx, long Bad)> _last = [];
    private DateTimeOffset? _lastSave;
    private string _lastDate = "";

    public StatisticsCollector(StatisticsStore store) => _store = store;

    public StatisticsStore Store => _store;

    /// <summary>
    /// Takes one reading. Safe to call once a second; the file is written at
    /// most once per <see cref="StatisticsLimits.SaveInterval"/>.
    /// </summary>
    public void Sample(
        DateTimeOffset now,
        IReadOnlyList<StatisticsPortSample> ports,
        IEnumerable<string> heard,
        DateTimeOffset? startedAt = null)
    {
        foreach (var port in ports)
        {
            if (_last.TryGetValue(port.PortNum, out var previous))
            {
                _store.RecordFrames(
                    port.PortNum,
                    port.Tx - previous.Tx,
                    port.Rx - previous.Rx,
                    port.Bad - previous.Bad,
                    now);
            }

            _last[port.PortNum] = (port.Tx, port.Rx, port.Bad);
        }

        var day = _store.For(now);
        foreach (string call in heard) _store.RecordStation(call, now);

        if (startedAt is { } start) _store.RecordUptime(start, now);

        bool dayChanged = !string.Equals(_lastDate, day.Date, StringComparison.Ordinal);
        bool due = _lastSave is not { } last || now - last >= StatisticsLimits.SaveInterval;

        if (dayChanged || due)
        {
            _store.ApplyRetention(now);
            _store.Save();
            _lastSave = now;
            _lastDate = day.Date;
        }
    }
}
