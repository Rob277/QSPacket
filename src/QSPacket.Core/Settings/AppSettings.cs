using System.Text.Json;
using System.Text.Json.Nodes;

namespace QSPacket.Core.Settings;

/// <summary>
/// The small settings that describe the screen rather than the node, in one
/// file beside the configuration: the panel layout, the palette and the notes
/// the sysop has dismissed.
/// <para>
/// Each one has its own section, so a writer for one section reads the file
/// before it writes and cannot drop the others. A section that is not there is
/// the shipped default, and a file that cannot be read is never overwritten:
/// losing a panel width is small, losing three settings at once is not.
/// </para>
/// <para>
/// The older files (<c>shell.json</c>, <c>theme.json</c>,
/// <c>qspacket.notes.json</c>) are moved in once on start by
/// <see cref="MigrateLegacy"/>, and deleted only after the new file is written.
/// </para>
/// </summary>
public static class AppSettings
{
    /// <summary>The one file that holds every screen setting.</summary>
    public const string FileName = "qspacket.settings.json";

    public const string ShellSection = "shell";
    public const string ThemeSection = "theme";
    public const string NotesSection = "notes";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>One writer at a time, so two sections cannot clobber each other.</summary>
    private static readonly object Gate = new();

    public static string PathFor(string configPath) =>
        PathIn(Path.GetDirectoryName(configPath) ?? ".");

    public static string PathIn(string directory) => Path.Combine(directory, FileName);

    /// <summary>
    /// One section, or null when it is not there. A missing, broken or
    /// half-written file reads as null, so the caller's default is used.
    /// </summary>
    public static T? Read<T>(string path, string section) where T : class
    {
        try
        {
            if (!File.Exists(path)) return null;

            return Find(ReadObject(path), section)?.Deserialize<T>(Json);
        }
        catch (Exception ex) when (IsFileFailure(ex) || ex is InvalidOperationException)
        {
            return null;
        }
    }

    /// <summary>
    /// Replaces one section and leaves the rest as they are. Throws when the
    /// file exists and cannot be parsed: writing then would lose the others.
    /// </summary>
    public static void Write<T>(string path, string section, T value) where T : class
    {
        lock (Gate)
        {
            JsonObject root = File.Exists(path) ? ReadObject(path) : new JsonObject();

            // A section spelled differently by a hand edit is replaced, not
            // added beside, so the file never holds two copies of one setting.
            foreach (string key in root.Select(pair => pair.Key).ToList())
            {
                if (key.Equals(section, StringComparison.OrdinalIgnoreCase)) root.Remove(key);
            }

            root[section] = JsonSerializer.SerializeToNode(value, Json);
            WriteObject(path, root);
        }
    }

    /// <summary>
    /// Moves the settings from the older one-file-per-setting layout into
    /// <see cref="FileName"/>, once.
    /// <para>
    /// A section that is already in the new file wins, so a start after a
    /// backup restore does not bring an old palette back. An old file is
    /// deleted only after the new file is written, and a file that cannot be
    /// read is left where it is. True when something was moved.
    /// </para>
    /// </summary>
    public static bool MigrateLegacy(string configPath)
    {
        string folder = Path.GetDirectoryName(configPath) ?? ".";
        string path = PathIn(folder);

        (string Section, string File)[] legacy =
        [
            (ShellSection, "shell.json"),
            (ThemeSection, "theme.json"),
            (NotesSection, "qspacket.notes.json"),
        ];

        var present = legacy
            .Where(entry => File.Exists(Path.Combine(folder, entry.File)))
            .ToList();

        if (present.Count == 0) return false;

        lock (Gate)
        {
            JsonObject root;

            try
            {
                root = File.Exists(path) ? ReadObject(path) : new JsonObject();
            }
            catch (Exception ex) when (IsFileFailure(ex))
            {
                // A new file that can be neither read nor trusted is not
                // overwritten, and no old file is deleted behind its back.
                return false;
            }

            bool moved = false;
            var done = new List<string>();

            foreach (var (section, file) in present)
            {
                string oldPath = Path.Combine(folder, file);

                if (Find(root, section) is not null)
                {
                    // The new file already has it: the old one is a leftover.
                    done.Add(oldPath);
                    continue;
                }

                try
                {
                    JsonNode? node = JsonNode.Parse(File.ReadAllText(oldPath));
                    if (node is null) continue;

                    root[section] = node;
                    moved = true;
                    done.Add(oldPath);
                }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    // Left in place: a sysop can still read it by hand.
                }
            }

            if (moved)
            {
                try
                {
                    WriteObject(path, root);
                }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    return false;
                }
            }

            foreach (string oldPath in done)
            {
                try
                {
                    File.Delete(oldPath);
                }
                catch (Exception ex) when (IsFileFailure(ex))
                {
                    // Not worth a console line: the settings are in the new file.
                }
            }

            return moved;
        }
    }

    private static JsonObject ReadObject(string path) =>
        JsonNode.Parse(File.ReadAllText(path)) as JsonObject
        ?? throw new JsonException("the settings file is not an object");

    private static void WriteObject(string path, JsonObject root)
    {
        string? folder = Path.GetDirectoryName(path);
        if (folder is not null) Directory.CreateDirectory(folder);

        // The same write-then-move as the configuration: an interrupted write
        // cannot leave half a settings file behind.
        string temp = path + ".tmp";
        File.WriteAllText(temp, root.ToJsonString(Json));
        File.Move(temp, path, overwrite: true);
    }

    private static JsonNode? Find(JsonObject root, string section) =>
        root.FirstOrDefault(pair => pair.Key.Equals(section, StringComparison.OrdinalIgnoreCase)).Value;

    private static bool IsFileFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException;
}
