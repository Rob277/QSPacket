using System.IO.Compression;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A backup has to be enough to get a node back: the configuration, the
/// mailbox and the licence cache. A restore must not touch anything else.
/// </summary>
public class NodeBackupTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-backup-" + Guid.NewGuid().ToString("N"));

    public NodeBackupTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string Path_(string name) => Path.Combine(_dir, name);

    [Fact]
    public void TheBackupHoldsTheConfigurationTheMailboxAndTheLicenceCache()
    {
        File.WriteAllText(Path_("qspacket.cfg"), "NODECALL=GB7TST-7\n");
        File.WriteAllText(Path_("bbs-messages.json"), "{\"Messages\":[]}");
        File.WriteAllText(Path_("license-cache.json"), "{}");

        // A log is not something to restore, and must not be picked up.
        File.WriteAllText(Path_("qspacket.log"), "noise");

        string zip = Path_("backup.zip");

        var added = NodeBackup.Create(_dir, zip);

        Assert.Contains("qspacket.cfg", added);
        Assert.Contains("bbs-messages.json", added);
        Assert.Contains("license-cache.json", added);
        Assert.DoesNotContain("qspacket.log", added);

        using var archive = ZipFile.OpenRead(zip);
        Assert.Equal(3, archive.Entries.Count);
    }

    [Fact]
    public void ARestorePutsTheFilesBack()
    {
        File.WriteAllText(Path_("qspacket.cfg"), "NODECALL=GB7TST-7\nPORT1TYPE=KISS\n");
        File.WriteAllText(Path_("bbs-messages.json"), "{\"Messages\":[{\"Number\":1}]}");

        string zip = Path_("backup.zip");
        NodeBackup.Create(_dir, zip);

        // The node is broken: the config lost its port, the mail is gone.
        File.WriteAllText(Path_("qspacket.cfg"), "NODECALL=GB7TST-7\n");
        File.WriteAllText(Path_("bbs-messages.json"), "{\"Messages\":[]}");

        var restored = NodeBackup.Restore(_dir, zip);

        Assert.Contains("qspacket.cfg", restored);
        Assert.Contains("PORT1TYPE=KISS", File.ReadAllText(Path_("qspacket.cfg")));
        Assert.Contains("\"Number\":1", File.ReadAllText(Path_("bbs-messages.json")));
    }

    [Fact]
    public void AZipFromElsewhereCannotWriteOtherFiles()
    {
        string zip = Path_("other.zip");

        using (var archive = ZipFile.Open(zip, ZipArchiveMode.Create))
        {
            WriteEntry(archive, "evil.exe", "not a node file");
            WriteEntry(archive, "../../qspacket.cfg", "NODECALL=N0CALL");
        }

        var restored = NodeBackup.Restore(_dir, zip);

        // The config is a known name, so it is taken; the folder part is dropped.
        Assert.Equal(["qspacket.cfg"], restored);
        Assert.True(File.Exists(Path_("qspacket.cfg")));
        Assert.False(File.Exists(Path_("evil.exe")));

        // The folder part was dropped, so the file landed here and nowhere else.
        Assert.Equal("NODECALL=N0CALL", File.ReadAllText(Path_("qspacket.cfg")));
    }

    private static void WriteEntry(ZipArchive archive, string name, string text)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name);

        using var writer = new StreamWriter(entry.Open());
        writer.Write(text);
    }

    /// <summary>
    /// A backup gets copied and emailed around, so a mailbox password hash must
    /// not travel in it. The users go in; the hashes do not.
    /// </summary>
    [Fact]
    public void ABackupKeepsUsersButNotTheirPasswordHashes()
    {
        File.WriteAllText(Path_("bbs-users.json"),
            "[{\"Call\":\"M0ABC\",\"Name\":\"Rob\"," +
            "\"PasswordHash\":\"pbkdf2-sha256$210000$c2FsdA==$aGFzaA==\"}]");

        string zip = Path_("backup.zip");
        NodeBackup.Create(_dir, zip);

        using var archive = ZipFile.OpenRead(zip);
        var entry = Assert.Single(archive.Entries);
        using var reader = new StreamReader(entry.Open());
        string text = reader.ReadToEnd();

        Assert.Contains("M0ABC", text);
        Assert.DoesNotContain("pbkdf2", text);
    }

}
