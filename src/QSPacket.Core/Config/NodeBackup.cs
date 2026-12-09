using System.IO.Compression;
using System.Text.Json;
using QSPacket.Core.Bbs;

namespace QSPacket.Core.Config;

/// <summary>
/// Backs up the files a node is built from, and puts them back.
/// <para>
/// The configuration, the mailbox and the licence cache are the things a sysop
/// cannot rebuild by hand: a set of port settings, a year of mail and a file
/// that takes an hour to download. A copy of them in one zip is the difference
/// between a reinstall and a rebuild.
/// </para>
/// </summary>
public static class NodeBackup
{
    /// <summary>
    /// The files a backup holds. A short list on purpose: anything else beside
    /// the configuration is either a log or a file the node can make again.
    /// </summary>
    public static readonly IReadOnlyList<string> Files =
    [
        "qspacket.cfg",
        "info.txt",
        "bbs-messages.json",
        "bbs-users.json",
        "licenses.json",
        "license-cache.json",
    ];

    /// <summary>
    /// Writes the files that exist into one zip.
    /// </summary>
    /// <returns>The names of the files that went in.</returns>
    public static IReadOnlyList<string> Create(string dataDirectory, string destination)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);

        using var zip = ZipFile.Open(destination, ZipArchiveMode.Create);
        var added = new List<string>();

        foreach (string name in Files)
        {
            string path = Path.Combine(dataDirectory, name);
            if (!File.Exists(path)) continue;

            // A mailbox password hash is not something to carry to another
            // computer in a file a sysop may email: the backup keeps the users
            // and drops the hashes.
            if (name.Equals("bbs-users.json", StringComparison.OrdinalIgnoreCase))
            {
                string? stripped = UsersWithoutPasswords(path);
                if (stripped is null) continue;

                using (var writer = new StreamWriter(
                           zip.CreateEntry(name, CompressionLevel.Optimal).Open()))
                    writer.Write(stripped);

                added.Add(name);
                continue;
            }

            // Stored as a bare name, so a restore never has to find a folder.
            zip.CreateEntryFromFile(path, name, CompressionLevel.Optimal);
            added.Add(name);
        }

        return added;
    }

    /// <summary>
    /// Copies the files in a zip over the ones in the data directory.
    /// <para>
    /// Only the names in <see cref="Files"/> are taken, and only the file name
    /// of each entry is used. A zip made by someone else can therefore not
    /// write anywhere else on the computer.
    /// </para>
    /// </summary>
    /// <returns>The names of the files that were put back.</returns>
    public static IReadOnlyList<string> Restore(string dataDirectory, string source)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);

        using var zip = ZipFile.OpenRead(source);
        var restored = new List<string>();

        foreach (ZipArchiveEntry entry in zip.Entries)
        {
            string name = Path.GetFileName(entry.FullName.Replace('\\', '/'));

            if (!Files.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;

            // The name as the node writes it, not as the zip spells it.
            name = Files.First(f => f.Equals(name, StringComparison.OrdinalIgnoreCase));

            entry.ExtractToFile(Path.Combine(dataDirectory, name), overwrite: true);
            restored.Add(name);
        }

        return restored;
    }

    /// <summary>
    /// The user list as it goes into a backup: the profiles, without the
    /// mailbox password hashes. Null when the file cannot be read as a user
    /// list, in which case the backup leaves it out rather than copying a
    /// damaged file.
    /// </summary>
    private static string? UsersWithoutPasswords(string path)
    {
        try
        {
            var users = JsonSerializer.Deserialize<List<BbsUserRecord>>(File.ReadAllText(path));
            if (users is null) return null;

            foreach (var user in users) user.PasswordHash = "";

            return JsonSerializer.Serialize(users, new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
