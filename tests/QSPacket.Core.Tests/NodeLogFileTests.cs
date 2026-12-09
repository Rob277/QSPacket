using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The node's log file: the lines a sysop needs after a fault, kept beside the
/// configuration and rotated so they cannot fill the disk.
/// </summary>
public sealed class NodeLogFileTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-log-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    [Fact]
    public void ALineIsWrittenWithTheTimeItHappened()
    {
        string path = Path.Combine(_dir, "qspacket.log");

        using (var log = new NodeLogFile(path))
        {
            log.Write("INFO    BBS started: GB7TST-1 (BBS), 0 message(s) held");
        }

        string text = File.ReadAllText(path);

        Assert.Contains("BBS started: GB7TST-1", text);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2} \d{2}:\d{2}:\d{2} ", text);
    }

    /// <summary>
    /// A long-running node must not fill the disk. The current file is dropped
    /// to the first rotated name, and the oldest is deleted, so the newest lines
    /// are always the ones kept.
    /// </summary>
    [Fact]
    public void TheLogRotatesAndKeepsTheNewestLines()
    {
        string path = Path.Combine(_dir, "qspacket.log");

        using (var log = new NodeLogFile(path, maxBytes: 400, keep: 2))
        {
            for (int i = 0; i < 60; i++) log.Write($"line {i} of a long run");
        }

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(path + ".1"));
        Assert.True(File.Exists(path + ".2"));

        // Nothing older than the two kept files survives.
        Assert.False(File.Exists(path + ".3"));

        // The newest line is in the current file, not in a rotated one.
        Assert.Contains("line 59", File.ReadAllText(path));
    }

    [Fact]
    public void TheDirectoryIsCreatedWhenItIsMissing()
    {
        string path = Path.Combine(_dir, "nested", "deeper", "qspacket.log");

        using (var log = new NodeLogFile(path))
        {
            log.Write("INFO    first line");
        }

        Assert.True(File.Exists(path));
    }

    /// <summary>
    /// A log that cannot be written must not take the node down: the console
    /// still shows the line, and the node carries on.
    /// </summary>
    [Fact]
    public void ALogThatCannotBeWrittenDoesNotThrow()
    {
        // A directory where the file should be: every write fails.
        string path = Path.Combine(_dir, "qspacket.log");
        Directory.CreateDirectory(path);

        using var log = new NodeLogFile(path);

        log.Write("INFO    this cannot be written");

        Assert.False(log.HasWritten);
    }

    [Fact]
    public void WritingAfterDisposeIsIgnored()
    {
        string path = Path.Combine(_dir, "qspacket.log");

        var log = new NodeLogFile(path);
        log.Write("INFO    before");
        log.Dispose();

        log.Write("INFO    after");

        Assert.DoesNotContain("after", File.ReadAllText(path));
    }
}
