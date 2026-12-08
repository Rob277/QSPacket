using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The console accepts an application's name the way a sysop types it, rather
/// than passing it to the assistant, which has no business guessing at commands.
/// </summary>
public sealed class ConsoleApplicationTests
{
    private static MainWindowViewModel Console(params string[] aliases)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-console-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        main.Config.NodeCall = "GB7TST-7";

        int num = 1;
        foreach (string alias in aliases)
        {
            main.Config.Applications.Add(new ApplicationConfig
            {
                ApplNum = num++,
                Alias = alias,
                Callsign = $"GB7TST-{num}",
            });
        }

        return main;
    }

    [Theory]
    [InlineData("chat")]
    [InlineData("open chat")]
    [InlineData("take me to chat")]
    [InlineData("Please take me to the chat room.")]
    [InlineData("join the chat")]
    [InlineData("go to chat")]
    public void TheConsoleUnderstandsHowASysopAsksForTheRoom(string typed)
    {
        Assert.Equal("chat", MainWindowViewModel.NormaliseNavigation(typed));
    }

    [Fact]
    public void AskingForAnApplicationTheNodeRuns_IsTakenAsTheApplication()
    {
        var main = Console("CHAT");

        // No chat service is running in this test, so the answer is that the
        // room is not running - but the line was still understood as the room.
        Assert.True(main.TryOpenApplication("take me to chat"));
        Assert.Contains(main.Lines, line => line.Text.Contains("configured but is not running"));
    }

    [Fact]
    public void AnApplicationWithNoDesktopScreen_SaysWhereItIs()
    {
        var main = Console("DX");

        Assert.True(main.TryOpenApplication("dx"));

        Assert.Contains(main.Lines, line => line.Text.Contains("GB7TST-2"));
        Assert.Contains(main.Lines, line => line.Text.Contains("has no desktop screen yet"));
    }

    [Fact]
    public void AMailboxThatIsConfiguredButNotRunning_SaysSo()
    {
        var main = Console("BBS");

        Assert.True(main.TryOpenApplication("bbs"));

        Assert.Contains(main.Lines, line => line.Text.Contains("configured but is not running"));
    }

    [Fact]
    public void AnythingElseIsLeftToTheCommandSurface()
    {
        var main = Console("CHAT");
        int before = main.Lines.Count;

        Assert.False(main.TryOpenApplication("show me the ports"));
        Assert.False(main.TryOpenApplication("what is packet radio"));
        Assert.Equal(before, main.Lines.Count);
    }
}
