using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Core;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The count of failed outbound connects is kept once, in the session layer, so
/// the desktop Connect bar, the console's C command, an RF caller's C, NET/ROM
/// and forwarding all feed the same rule. These tests hit that seam in the two
/// shapes a sysop meets: a call the node cannot place, and a call that works.
/// </summary>
public class ConnectFailureTests
{
    [Fact]
    public async Task A_console_C_on_an_unattached_port_counts_one_failed_connect()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new PortConfig { PortNum = 1, Id = "2m", Type = "INTERNAL" }]);

        await using var sessions = new SessionManager(runtime, null, n => n == 1 ? new PortConfig { PortNum = 1 } : null);

        // This is the message the console sends back as "Connect failed: ...".
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sessions.ConnectAsync(1, "W1ABC"));

        Assert.Contains("No AX.25 listener", ex.Message);

        var failure = Assert.Single(runtime.RecentConnectFailures);
        Assert.True(failure <= DateTimeOffset.UtcNow);
    }

    [Fact]
    public async Task A_second_failed_call_adds_a_second_failure()
    {
        var runtime = new NodeRuntime();
        await using var sessions = new SessionManager(runtime, null, _ => null);

        await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.ConnectAsync(1, "W1AAA"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => sessions.ConnectAsync(1, "W1BBB"));

        Assert.Equal(2, runtime.RecentConnectFailures.Count);
    }

    [Fact]
    public async Task An_outbound_call_that_connects_counts_nothing()
    {
        var port = new PortConfig { PortNum = 1, Id = "test", Type = "INTERNAL", Band = PortBand.NonRadio };
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([port]);

        await using var pair = new CrossedPairTransport();
        await using var manager = new PortManager(runtime, _ => pair.StationB);
        await using var sessions = new SessionManager(runtime, null, n => n == 1 ? port : null);

        await manager.OpenPortAsync(port);
        await sessions.AttachAsync(1, manager.GetTransport(1)!, "N0NODE");
        await pair.StationA.OpenAsync();

        await using var station = new Ax25Listener(
            pair.StationA.AsAx25Transport(),
            new Ax25ListenerOptions { MyCall = Callsign.Parse("W1ABC") });
        await station.StartAsync(CancellationToken.None);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var session = await sessions.ConnectAsync(1, "W1ABC", timeout.Token);

        Assert.Contains("Connected", session.CurrentState, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(runtime.RecentConnectFailures);
    }
}
