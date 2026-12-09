using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The runtime feed is what the node did, kept with a time and a severity. A
/// fault that has scrolled off the console must still be findable, and the list
/// must not grow without limit on a node that runs for weeks.
/// </summary>
public class RuntimeEventLogTests
{
    private static RuntimeEvent Event(string message, DiagnosticSeverity severity = DiagnosticSeverity.Info,
        int second = 0) =>
        new(DateTimeOffset.UtcNow.AddSeconds(second), severity, "Node", message);

    [Fact]
    public void TheNewestEventComesFirst()
    {
        var log = new RuntimeEventLog();

        log.Add(Event("first"));
        log.Add(Event("second"));

        var snapshot = log.Snapshot();

        Assert.Equal(2, snapshot.Count);
        Assert.Equal("second", snapshot[0].Message);
        Assert.Equal("first", snapshot[1].Message);
    }

    [Fact]
    public void TheOldestEventsGoWhenTheLimitIsReached()
    {
        var log = new RuntimeEventLog(capacity: 3);

        for (int i = 1; i <= 5; i++) log.Add(Event($"event {i}"));

        var snapshot = log.Snapshot();

        Assert.Equal(3, snapshot.Count);
        Assert.Equal(3, log.Capacity);
        Assert.Equal(["event 5", "event 4", "event 3"], snapshot.Select(e => e.Message));
    }

    [Fact]
    public void AnEventHandlerIsToldAfterTheEventIsStored()
    {
        var log = new RuntimeEventLog();
        RuntimeEvent? raised = null;

        log.Added += (_, e) => raised = e;
        log.Add(Event("port 1 is down", DiagnosticSeverity.Warning));

        Assert.NotNull(raised);
        Assert.Equal("port 1 is down", raised!.Message);
        Assert.Equal("WARNING", raised.SeverityText);
        Assert.Single(log.Snapshot());
    }

    [Fact]
    public void ASeverityReadsAsAWordForTheScreen()
    {
        Assert.Equal("ERROR", Event("x", DiagnosticSeverity.Error).SeverityText);
        Assert.Equal("WARNING", Event("x", DiagnosticSeverity.Warning).SeverityText);
        Assert.Equal("INFO", Event("x", DiagnosticSeverity.Info).SeverityText);
    }
}
