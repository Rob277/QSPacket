using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A forwarding run that will not end must not hold a stop open. The node
/// stops anyway and says so, so a sysop knows a message may be half sent.
/// </summary>
public class ForwardStopTests
{
    [Fact]
    public async Task AStuckForwardingRunCannotHoldAStopOpen()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => new QspacketConfig { NodeCall = "GB7TST" });

        var logs = new List<NodeHostLogEventArgs>();
        host.Logged += (_, e) => logs.Add(e);

        // The bound is short here: the real one is 30 s, and waiting that long
        // would only test the clock.
        host.ForwardStopTimeout = TimeSpan.FromMilliseconds(60);

        var stuck = new TaskCompletionSource();
        var watch = System.Diagnostics.Stopwatch.StartNew();

        await host.AwaitForwardingStopAsync(stuck.Task);

        watch.Stop();

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(5));
        Assert.Contains(logs, e => e.Message.Contains("did not end within"));
    }

    [Fact]
    public async Task AForwardingRunThatEndsIsNotReportedAsStuck()
    {
        var runtime = new NodeRuntime();
        await using var host = new NodeHost(runtime, () => new QspacketConfig { NodeCall = "GB7TST" });

        var logs = new List<NodeHostLogEventArgs>();
        host.Logged += (_, e) => logs.Add(e);

        await host.AwaitForwardingStopAsync(Task.CompletedTask);

        Assert.DoesNotContain(logs, e => e.Message.Contains("did not end within"));
    }
}
