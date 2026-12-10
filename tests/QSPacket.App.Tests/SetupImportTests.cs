using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A port import is an edit like any other: it is staged on screen, and only
/// Apply writes the file.
/// </summary>
public sealed class SetupImportTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-import-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private static string Block(string id, int tcpPort) =>
        "PORT\nPORTNUM=2\nID=" + id + "\nTYPE=KISS\nTCPPORT=" + tcpPort + "\nENDPORT\n";

    private (SetupMenuViewModel Setup, string Path) Build()
    {
        Directory.CreateDirectory(_dir);

        var main = new MainWindowViewModel { ConfigPath = Path.Combine(_dir, "qspacket.cfg") };
        main.Config.NodeCall = "W1ABC-7";
        main.Config.Ports.Add(new PortConfig { PortNum = 1, Id = "VHF", Type = "KISS", TcpPort = 8001 });
        main.Config.Ports.Add(new PortConfig { PortNum = 2, Id = "UHF", Type = "KISS", TcpPort = 8002 });

        File.WriteAllText(main.ConfigPath, new ConfigParser().Serialize(main.Config));

        return (new SetupMenuViewModel(main), main.ConfigPath);
    }

    [Fact]
    public void An_import_stages_the_port_and_leaves_the_file_alone()
    {
        var (setup, path) = Build();
        string before = File.ReadAllText(path);

        string message = setup.ImportPortBlock(Block("NEW", 8099));

        Assert.Equal("Port 2 is on screen. Press Apply to save it.", message);
        Assert.Equal(before, File.ReadAllText(path));
        Assert.Contains(setup.Ports, p => p.PortNum == 2 && p.Id == "NEW" && p.TcpPort == 8099);
    }

    [Fact]
    public async Task Apply_writes_the_imported_block_and_keeps_the_other_port()
    {
        var (setup, path) = Build();

        setup.ImportPortBlock(Block("NEW", 8099));
        await setup.ApplyCommand.ExecuteAsync(null);

        string text = File.ReadAllText(path);

        Assert.Equal("", setup.SaveMessage);
        Assert.Contains("ID=NEW", text);
        Assert.Contains("ID=VHF", text);
        Assert.Contains("NODECALL=W1ABC-7", text);
    }
}
