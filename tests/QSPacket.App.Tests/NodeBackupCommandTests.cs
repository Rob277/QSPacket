using System.IO.Compression;
using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The paths the File menu calls. The zip itself is covered in the core tests;
/// this checks that the menu's route finds the node's own files.
/// </summary>
public class NodeBackupCommandTests
{
    [Fact]
    public async Task TheBackupCommandWritesTheConfigIntoAZip()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-backupcmd-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        string config = Path.Combine(dir, "qspacket.cfg");
        File.WriteAllText(config, "NODECALL=GB7TST-7\n");

        var main = new MainWindowViewModel { ConfigPath = config };

        try
        {
            string zip = Path.Combine(dir, "backup.zip");

            var files = main.BackUpData(zip);

            Assert.NotNull(files);
            Assert.Contains("qspacket.cfg", files!);
            Assert.True(File.Exists(zip));

            using var archive = ZipFile.OpenRead(zip);
            Assert.Contains(archive.Entries, e => e.FullName == "qspacket.cfg");

            Assert.Contains("Backup: 1 file(s)", main.OutputText);
        }
        finally
        {
            await main.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
