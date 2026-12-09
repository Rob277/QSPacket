using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Warnings view shows two kinds of message: what the file says before the
/// node starts, and what the node did since. A fault must be in the second list
/// with a time, or it only exists in a console that has scrolled on.
/// </summary>
public class RuntimeFeedTests
{
    private static (MainWindowViewModel Main, string Dir) Open()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-runtimefeed-" + Guid.NewGuid().ToString("N"));

        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(dir, "qspacket.cfg"),
        };

        return (main, dir);
    }

    private static RuntimeEvent Event(string message, DiagnosticSeverity severity = DiagnosticSeverity.Warning) =>
        new(DateTimeOffset.UtcNow, severity, "Node", message);

    [Fact]
    public async Task AFaultReachesTheFeedNewestFirst()
    {
        var (main, dir) = Open();

        try
        {
            main.State.AddRuntimeEventNow(Event("Port 1 is down"));
            main.State.AddRuntimeEventNow(Event("Port 1 is up", DiagnosticSeverity.Info));

            Assert.Equal(2, main.State.RuntimeEventCount);
            Assert.Equal(2, main.State.RuntimeEvents.Count);
            Assert.Equal("Port 1 is up", main.State.RuntimeEvents[0].Message);
            Assert.Equal("Port 1 is down", main.State.RuntimeEvents[1].Message);
            Assert.Equal("WARNING", main.State.RuntimeEvents[1].Severity);
            Assert.Contains("last ", main.State.RuntimeLastActive);
        }
        finally
        {
            await main.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task TheFeedKeepsItsNewestTwoHundredEvents()
    {
        var (main, dir) = Open();

        try
        {
            for (int i = 1; i <= 205; i++) main.State.AddRuntimeEventNow(Event($"event {i}"));

            Assert.Equal(NodeStateViewModel.RuntimeFeedLimit, main.State.RuntimeEvents.Count);
            Assert.Equal("event 205", main.State.RuntimeEvents[0].Message);
            Assert.Equal("event 6", main.State.RuntimeEvents[^1].Message);
        }
        finally
        {
            await main.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task TheViewCanSwitchBetweenConfigWarningsAndRuntimeEvents()
    {
        var (main, dir) = Open();

        try
        {
            Assert.False(main.State.ShowRuntimeEvents);

            main.State.ShowRuntimeCommand.Execute(null);
            Assert.True(main.State.ShowRuntimeEvents);

            main.State.ShowConfigWarningsCommand.Execute(null);
            Assert.False(main.State.ShowRuntimeEvents);
        }
        finally
        {
            await main.DisposeAsync();
            try { Directory.Delete(dir, recursive: true); } catch { /* best effort */ }
        }
    }
}
