using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The three ways a configuration can be got wrong, and what stops each: a save
/// that loses the previous file, a reload nobody looked at, and a port that takes
/// an evening to set up and cannot be moved.
/// </summary>
public sealed class ConfigSafetyTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-cfgsafe-" + Guid.NewGuid().ToString("N"));

    public ConfigSafetyTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private string Config(string name = "qspacket.cfg") => Path.Combine(_dir, name);

    // ------------------------------------------------------------ copies

    [Fact]
    public void EverySaveLeavesThePreviousFileBehind()
    {
        string path = Config();
        File.WriteAllText(path, "NODECALL=GB7TST\n");

        string? copy = ConfigBackups.CopyBeforeSave(path, DateTimeOffset.Parse("2026-12-09T12:00:00Z"));

        Assert.NotNull(copy);
        Assert.True(File.Exists(copy));
        Assert.Equal("NODECALL=GB7TST\n", File.ReadAllText(copy!));
        Assert.Single(ConfigBackups.Copies(path));
    }

    [Fact]
    public void OnlyTheTenNewestCopiesAreKept()
    {
        string path = Config();
        File.WriteAllText(path, "NODECALL=GB7TST\n");

        for (int i = 0; i < 13; i++)
            ConfigBackups.CopyBeforeSave(path, new DateTimeOffset(2026, 12, 9, 12, 0, i, TimeSpan.Zero));

        Assert.Equal(ConfigBackups.Keep, ConfigBackups.Copies(path).Count);

        // The newest is still there; the first three are gone.
        Assert.Contains("120012", Path.GetFileName(ConfigBackups.Copies(path)[0]));
    }

    [Fact]
    public void TheFirstSaveHasNothingToCopy()
    {
        Assert.Null(ConfigBackups.CopyBeforeSave(Config()));
        Assert.Empty(ConfigBackups.Copies(Config()));
    }

    // -------------------------------------------------------------- diff

    [Fact]
    public void AChangedSettingIsNamedInTheDiff()
    {
        const string before = "NODECALL=GB7TST\nTELNETPORT=8001\n";
        const string after = "NODECALL=GB7TST\nTELNETPORT=6300\n";

        Assert.True(ConfigDiff.HasChanges(before, after));

        string text = ConfigDiff.Describe(before, after);

        Assert.Contains("- TELNETPORT=8001", text);
        Assert.Contains("+ TELNETPORT=6300", text);
    }

    [Fact]
    public void CommentsOrderAndLineEndingsAreNotChanges()
    {
        const string before = "# a note\r\nNODECALL=GB7TST\r\nTELNETPORT=8001\r\n";
        const string after = "TELNETPORT=8001\n\n# another note\nNODECALL=GB7TST\n";

        Assert.False(ConfigDiff.HasChanges(before, after));
        Assert.Equal("", ConfigDiff.Describe(before, after));
    }

    // --------------------------------------------------------- port block

    private const string TwoPorts = """
        NODECALL=GB7TST
        NODEALIAS=TSTNOD

        PORT
        PORTNUM=1
        ID=2m
        TYPE=KISS
        PROTOCOL=AX25
        SPEED=1200

        PORT
        PORTNUM=2
        ID=70cm
        TYPE=KISS
        PROTOCOL=AX25
        SPEED=9600
        """;

    [Fact]
    public void APortBlockHoldsOnePortAndNothingElse()
    {
        string block = PortBlock.Export(TwoPorts, 2);

        Assert.Contains("PORTNUM=2", block);
        Assert.Contains("ID=70cm", block);
        Assert.DoesNotContain("ID=2m", block);
        Assert.DoesNotContain("NODECALL", block);
        Assert.Equal(2, PortBlock.PortNumber(block));
    }

    [Fact]
    public void AnImportReplacesThatPortAndLeavesTheRestAlone()
    {
        string block = PortBlock.Export(TwoPorts, 2)
            .Replace("ID=70cm", "ID=23cm")
            .Replace("SPEED=9600", "SPEED=1200");

        string merged = PortBlock.Replace(TwoPorts, block);
        var config = new ConfigParser().Parse(merged);

        Assert.Equal("GB7TST", config.NodeCall);
        Assert.Equal(2, config.Ports.Count);
        Assert.Equal("2m", config.Ports.Single(p => p.PortNum == 1).Id);

        var port = config.Ports.Single(p => p.PortNum == 2);
        Assert.Equal("23cm", port.Id);
        Assert.Equal(1200, port.BaudRate);
    }

    [Fact]
    public void ABlockWithNoPortNumberChangesNothing()
    {
        Assert.Equal(TwoPorts, PortBlock.Replace(TwoPorts, "# nothing here\n"));
        Assert.Null(PortBlock.PortNumber("# nothing here\n"));
        Assert.Equal("", PortBlock.Export(TwoPorts, 9));
    }
}
