using System.Net;
using System.Text.Json;
using QSPacket.Core.Node;

namespace QSPacket.Core.Config;

/// <summary>How loud a note is. Order matters: the banner shows errors first.</summary>
public enum NoteSeverity
{
    Info = 0,
    Warning = 1,
    Error = 2,
}

/// <summary>
/// Something about this node the sysop should see once, in the main window,
/// until they say they have seen it.
/// <para>
/// The console scrolls and the Warnings table has to be opened; a note is the
/// third thing, for conditions that stay true while the node runs. The id is
/// stable for the condition, not for the wording, so a dismissed note stays
/// dismissed when the sentence is improved.
/// </para>
/// </summary>
public sealed record ConfigNote(string Id, NoteSeverity Severity, string Text);

/// <summary>
/// Remembers which notes have been dismissed, beside the configuration.
/// <para>
/// A note that is dismissed and then becomes true again stays dismissed: the
/// sysop has read it. A note with a new id is not covered by an old dismissal,
/// which is what makes a new fault show itself.
/// </para>
/// </summary>
public sealed class ConfigNoteStore
{
    /// <summary>The file that holds the dismissed ids.</summary>
    public const string FileName = "qspacket.notes.json";

    private readonly string _directory;

    public ConfigNoteStore(string directory) => _directory = directory;

    /// <summary>Where the dismissals are kept. Null directory means nowhere.</summary>
    public string Path => string.IsNullOrWhiteSpace(_directory)
        ? ""
        : System.IO.Path.Combine(_directory, FileName);

    /// <summary>The ids dismissed so far. A missing or broken file means none.</summary>
    public IReadOnlySet<string> Dismissed()
    {
        if (Path.Length == 0) return new HashSet<string>();

        try
        {
            if (!File.Exists(Path)) return new HashSet<string>();

            var ids = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(Path));
            return (ids ?? []).Where(id => id.Length > 0).ToHashSet(StringComparer.Ordinal);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // A file that cannot be read is treated as empty: the sysop sees a
            // note twice, which is better than never seeing it.
            return new HashSet<string>();
        }
    }

    /// <summary>Records that a note has been read. A failure here is not fatal.</summary>
    public bool Dismiss(string id)
    {
        if (Path.Length == 0 || id.Length == 0) return false;

        var ids = Dismissed().ToList();
        if (ids.Contains(id, StringComparer.Ordinal)) return true;

        ids.Add(id);

        try
        {
            Directory.CreateDirectory(_directory);
            File.WriteAllText(Path, JsonSerializer.Serialize(ids));
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

/// <summary>
/// Turns what the node knows about itself into the notes the banner shows.
/// <para>
/// Only conditions that stay true belong here. A single dropped frame is a
/// console line; "this node has no callsign" is a note, because it is true
/// until somebody acts.
/// </para>
/// </summary>
public static class ConfigNotes
{
    /// <summary>Every current note, worst first, including dismissed ones.</summary>
    /// <param name="config">The configuration the node is running or about to run.</param>
    /// <param name="safeMode">True when this run started with the network services off.</param>
    /// <param name="modelMissing">
    /// True when the assistant is on and its model file is not where the sysop
    /// pointed it. Passed in because finding a model is the resolver's job.
    /// </param>
    public static IReadOnlyList<ConfigNote> Build(
        QspacketConfig config, bool safeMode, bool modelMissing)
        => Build(config, safeMode, modelMissing, null, DateTimeOffset.UtcNow);

    /// <summary>
    /// Builds the notes, with the licence database's own date so a stale
    /// database can say so.
    /// <para>
    /// The node never refreshes the database by itself: a download is about
    /// 193 MB and reaches the internet, so it stays a button. This note is the
    /// reminder that the button exists, and it appears only when the sysop set
    /// a refresh interval and the database is older than it.
    /// </para>
    /// </summary>
    public static IReadOnlyList<ConfigNote> Build(
        QspacketConfig config,
        bool safeMode,
        bool modelMissing,
        DateTimeOffset? databaseAsOf,
        DateTimeOffset now)
    {
        var notes = new List<ConfigNote>();

        if (safeMode)
        {
            notes.Add(new ConfigNote(
                "safe-mode", NoteSeverity.Error,
                "The last run did not stop cleanly, so this run has every network service off. " +
                "Reload the configuration when you are ready to start them again."));
        }

        if (config.NodeCall.Trim().Length == 0)
        {
            notes.Add(new ConfigNote(
                "no-callsign", NoteSeverity.Error,
                "This node has no callsign, so it will not go on the air. " +
                "File > Setup, Station tab, sets one."));
        }

        if (config.Ports.Count == 0)
        {
            notes.Add(new ConfigNote(
                "no-ports", NoteSeverity.Warning,
                "No ports are configured, so nothing can connect over the air. " +
                "File > Setup, Ports tab, adds one."));
        }

        AddExposure(notes, "telnet-exposed", config.TelnetEnabled, config.TelnetBind, config.TelnetPort,
            "the telnet console",
            "Anyone who reaches it can read the tables and type commands, and PASSWORD is the only door.");

        AddExposure(notes, "snmp-exposed", config.SnmpEnabled, config.SnmpBind, config.SnmpPort,
            "the SNMP agent",
            "It answers counter reads to anyone with the community string.");

        AddExposure(notes, "web-status-exposed", config.WebStatusPort > 0, config.WebStatusBind,
            config.WebStatusPort,
            "the status page",
            "It is read-only, but it names the ports and the stations heard, and it asks for a token.");

        AddExposure(notes, "rms-telnet-exposed", config.WinlinkRmsEnabled, config.RmsTelnetBind,
            config.RmsTelnetPort,
            "the Winlink telnet port",
            "It serves other people's mail.");

        if (config.ArdopEnabled && !IsLoopback(config.ArdopHost))
        {
            notes.Add(new ConfigNote(
                "ardop-exposed", NoteSeverity.Warning,
                $"The HF gateway waits for its modem on {config.ArdopHost}, " +
                "which is not this computer. Make sure that is the modem you mean."));
        }

        if (modelMissing)
        {
            notes.Add(new ConfigNote(
                "no-model", NoteSeverity.Warning,
                "The assistant is on but its model file is not there, so it will not answer. " +
                "File > Setup, Models tab, downloads one."));
        }

        // The database's age is only worth a note when a sysop asked for a
        // refresh interval; with 0 the database is a one-off import they chose.
        if (databaseAsOf is { } asOf && config.CallsignDbRefreshIntervalDays > 0)
        {
            int age = (int)Math.Floor((now - asOf).TotalDays);
            if (age >= config.CallsignDbRefreshIntervalDays)
            {
                notes.Add(new ConfigNote(
                    "licence-db-old", NoteSeverity.Info,
                    $"The licence database was built {age} day(s) ago, and the refresh interval " +
                    $"is {config.CallsignDbRefreshIntervalDays}. File > Setup, Callsigns tab, " +
                    "downloads the current one; the node will not do it on its own."));
            }
        }

        // OrderByDescending is stable, so notes of one severity keep the order
        // they were built in, which reads like a priority list.
        return notes.OrderByDescending(note => note.Severity).ToList();
    }

    /// <summary>True for an address only this computer can reach.</summary>
    public static bool IsLoopback(string bind) =>
        bind.Trim().Length == 0 ||
        (IPAddress.TryParse(bind.Trim(), out var address) && ListenerExposure.IsLoopback(address));

    private static void AddExposure(
        List<ConfigNote> notes, string id, bool enabled, string bind, int port,
        string name, string detail)
    {
        if (!enabled || port <= 0 || IsLoopback(bind)) return;

        notes.Add(new ConfigNote(
            id, NoteSeverity.Warning,
            $"{name} is reachable from the network on {bind.Trim()}:{port}. {detail}"));
    }
}
