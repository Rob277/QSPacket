using System.Net;
using System.Net.Sockets;
using System.Text;
using Packet.Ax25;
using Packet.Core;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

public class LoopbackTransportTests
{
    private static byte[] MakeFrame(string text = "loopback test")
    {
        var frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            Encoding.ASCII.GetBytes(text),
            Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);
        return frame.ToBytes();
    }

    [Fact]
    public async Task Loopback_ReturnsTheFrameItWasGiven()
    {
        await using var transport = new LoopbackTransport();
        await transport.OpenAsync();

        byte[] sent = MakeFrame();
        await transport.SendAsync(sent);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var received in transport.ReceiveAsync(cts.Token))
        {
            Assert.Equal(sent, received);
            break;
        }
    }

    [Fact]
    public async Task Loopback_PreservesCallsignsAndPayloadEndToEnd()
    {
        await using var transport = new LoopbackTransport();
        await transport.OpenAsync();

        byte[] payload = Encoding.ASCII.GetBytes("end to end");
        var frame = Ax25Frame.Ui(
            new Callsign("GB7RDG", 0), new Callsign("N0CALL", 0),
            payload, Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);

        await transport.SendAsync(frame.ToBytes());

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await foreach (var received in transport.ReceiveAsync(cts.Token))
        {
            Assert.True(Ax25Frame.TryParse(received, Ax25ParseOptions.Strict, out var parsed));
            Assert.Equal("N0CALL", parsed.Source.Callsign.Base);
            Assert.Equal("GB7RDG", parsed.Destination.Callsign.Base);
            Assert.True(parsed.Info.Span.SequenceEqual(payload));
            break;
        }
    }

    /// <summary>
    /// With corruption enabled, damaged frames must be reported through
    /// FrameError and never yielded as if they were good.
    /// </summary>
    [Fact]
    public async Task Loopback_ReportsCorruptedFramesRatherThanDeliveringThem()
    {
        await using var transport = new LoopbackTransport(corruptionRate: 1.0, seed: 12345);
        await transport.OpenAsync();

        var errors = new List<FrameErrorEventArgs>();
        transport.FrameError += (_, e) => errors.Add(e);

        await transport.SendAsync(MakeFrame());

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        var delivered = new List<byte[]>();

        try
        {
            await foreach (var frame in transport.ReceiveAsync(cts.Token))
                delivered.Add(frame);
        }
        catch (OperationCanceledException) { /* expected: nothing good arrives */ }

        Assert.Empty(delivered);
        Assert.Single(errors);
        Assert.Contains("FCS", errors[0].Reason);
        Assert.Equal(1, transport.FramesCorrupted);
    }

    [Fact]
    public async Task Loopback_CountsFramesLooped()
    {
        await using var transport = new LoopbackTransport();
        await transport.OpenAsync();

        for (int i = 0; i < 5; i++)
            await transport.SendAsync(MakeFrame($"frame {i}"));

        Assert.Equal(5, transport.FramesLooped);
    }

    [Fact]
    public async Task Loopback_SendBeforeOpen_Throws()
    {
        await using var transport = new LoopbackTransport();

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => transport.SendAsync(MakeFrame()));
    }

    [Fact]
    public void Loopback_RejectsAnOutOfRangeCorruptionRate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoopbackTransport(corruptionRate: 1.5));
        Assert.Throws<ArgumentOutOfRangeException>(() => new LoopbackTransport(corruptionRate: -0.1));
    }

    [Fact]
    public async Task Loopback_SimulateFault_RaisesFaulted()
    {
        await using var transport = new LoopbackTransport();
        await transport.OpenAsync();

        TransportFaultedEventArgs? fault = null;
        transport.Faulted += (_, e) => fault = e;

        transport.SimulateFault("TNC unplugged");

        Assert.NotNull(fault);
        Assert.Equal("TNC unplugged", fault.Reason);
        Assert.True(fault.IsRetryable);
        Assert.False(transport.IsOpen);
    }
}

public class PortManagerTests
{
    private static PortConfig LoopbackPort(int num = 1) => new()
    {
        PortNum = num,
        Id = "Internal",
        Type = "INTERNAL",
        Protocol = "KISS",
        Band = PortBand.NonRadio,
    };

    private static byte[] MakeFrame(string text = "port test")
    {
        var frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            Encoding.ASCII.GetBytes(text),
            Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);
        return frame.ToBytes();
    }

    /// <summary>
    /// A port must never report itself up before its transport is genuinely
    /// open. This is the honesty rule at the heart of the port layer.
    /// </summary>
    [Fact]
    public async Task OpenPort_MarksThePortActive()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime);

        Assert.False(runtime.FindPort(1)!.IsActive);

        await manager.OpenPortAsync(LoopbackPort());

        Assert.True(runtime.FindPort(1)!.IsActive);
        Assert.True(manager.IsPortRunning(1));
        Assert.Null(runtime.FindPort(1)!.StatusMessage);
    }

    [Fact]
    public async Task ClosePort_MarksThePortInactiveWithAReason()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime);
        await manager.OpenPortAsync(LoopbackPort());
        await manager.ClosePortAsync(1);

        var port = runtime.FindPort(1)!;
        Assert.False(port.IsActive);
        Assert.Equal("Closed by operator", port.StatusMessage);
    }

    /// <summary>
    /// A port whose hardware is missing must report down with a reason, and the
    /// other ports must still come up. One bad TNC should not stop the node.
    /// </summary>
    [Fact]
    public async Task OpenAll_OneFailingPortDoesNotStopTheOthers()
    {
        var runtime = new NodeRuntime();
        var configs = new List<PortConfig>
        {
            new()
            {
                PortNum = 1,
                Id = "Broken",
                Type = "ASYNC",
                // No COMPORT and no TCPPORT: the factory will refuse this.
            },
            LoopbackPort(2),
        };
        runtime.ApplyPortConfig(configs);

        await using var manager = new PortManager(runtime);
        await manager.OpenAllAsync(configs);

        Assert.False(runtime.FindPort(1)!.IsActive);
        Assert.NotNull(runtime.FindPort(1)!.StatusMessage);
        Assert.True(runtime.FindPort(2)!.IsActive);
    }

    /// <summary>
    /// A missing serial port must produce a message a sysop can act on, not a
    /// bare exception type.
    /// </summary>
    [Fact]
    public async Task OpenPort_WithAnImpossibleSerialPort_ExplainsTheProblem()
    {
        var runtime = new NodeRuntime();
        var config = new PortConfig
        {
            PortNum = 1,
            Id = "Missing TNC",
            Type = "ASYNC",
            ComPort = "COM9999",
            BaudRate = 9600,
        };
        runtime.ApplyPortConfig([config]);

        await using var manager = new PortManager(runtime);

        var ex = await Assert.ThrowsAnyAsync<Exception>(() => manager.OpenPortAsync(config));

        Assert.Contains("COM9999", ex.Message);
        Assert.False(runtime.FindPort(1)!.IsActive);
        Assert.NotNull(runtime.FindPort(1)!.StatusMessage);
    }

    [Fact]
    public async Task OpenPort_WithNoTransportConfigured_ReportsAClearReason()
    {
        var runtime = new NodeRuntime();
        var config = new PortConfig { PortNum = 1, Id = "Empty", Type = "ASYNC" };
        runtime.ApplyPortConfig([config]);

        await using var manager = new PortManager(runtime);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.OpenPortAsync(config));

        Assert.Contains("no COMPORT, TCPPORT or TYPE=INTERNAL", ex.Message);
        Assert.False(runtime.FindPort(1)!.IsActive);
    }

    [Fact]
    public async Task FramesReceivedOnAPort_AreRaisedAndCounted()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime);

        var received = new List<PortFrameEventArgs>();
        manager.FrameReceived += (_, e) => received.Add(e);

        await manager.OpenPortAsync(LoopbackPort());

        byte[] frame = MakeFrame();
        await manager.SendAsync(1, frame);

        // Give the receive loop a moment to deliver.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (received.Count == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Single(received);
        Assert.Equal(1, received[0].PortNum);
        Assert.Equal(frame, received[0].Frame);

        var port = runtime.FindPort(1)!;
        Assert.Equal(1, port.FramesTx);
        Assert.Equal(1, port.FramesRx);
    }

    [Fact]
    public async Task FramesSentOnAPort_AreRaisedSoAMonitorSeesThem()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime);

        var sent = new List<PortFrameEventArgs>();
        manager.FrameSent += (_, e) => sent.Add(e);

        await manager.OpenPortAsync(LoopbackPort());

        byte[] frame = MakeFrame();
        await manager.SendAsync(1, frame);

        Assert.Single(sent);
        Assert.Equal(1, sent[0].PortNum);
        Assert.Equal(frame, sent[0].Frame);
    }

    [Fact]
    public async Task ManagedTransport_FansEachInboundFrameToIndependentSubscribersAndMonitor()
    {
        var config = LoopbackPort();
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([config]);
        await using var manager = new PortManager(runtime);
        var monitored = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        manager.FrameReceived += (_, e) => monitored.Enqueue(e.Frame);
        await manager.OpenPortAsync(config);

        await using var first = manager.GetTransport(1)!;
        await using var second = manager.GetTransport(1)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var reader1 = first.AsAx25Transport();
        await using var frames1 = reader1.ReceiveAsync(timeout.Token).GetAsyncEnumerator();
        await using var frames2 = second.ReceiveAsync(timeout.Token).GetAsyncEnumerator();

        var next1 = frames1.MoveNextAsync().AsTask();
        var next2 = frames2.MoveNextAsync().AsTask();
        byte[] sent = MakeFrame();
        await manager.SendAsync(1, sent, timeout.Token);
        Assert.True(await next1);
        Assert.True(await next2);
        Assert.Equal(sent, frames1.Current.Ax25.ToArray());
        Assert.Equal(sent, frames2.Current);
        while (monitored.IsEmpty) await Task.Delay(10, timeout.Token);
        Assert.Single(monitored);
        Assert.Equal(sent, monitored.Single());
        Assert.Equal(1, runtime.FindPort(1)!.FramesRx);

        // The listener adapter owns only its subscription, not the modem.
        await reader1.DisposeAsync();
        Assert.True(manager.IsPortRunning(1));
        var nextAfterDetach = frames2.MoveNextAsync().AsTask();
        byte[] another = MakeFrame("after detach");
        await manager.SendAsync(1, another, timeout.Token);
        Assert.True(await nextAfterDetach);
        Assert.Equal(another, frames2.Current);
    }

    [Fact]
    public async Task ManagedTransport_CloseCompletesSubscriberReceive()
    {
        var config = LoopbackPort();
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([config]);
        await using var manager = new PortManager(runtime);
        await manager.OpenPortAsync(config);
        await using var subscription = manager.GetTransport(1)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var frames = subscription.ReceiveAsync(timeout.Token).GetAsyncEnumerator();
        var next = frames.MoveNextAsync().AsTask();
        await manager.ClosePortAsync(1);
        Assert.False(await next);
        Assert.False(subscription.IsOpen);
    }

    [Fact]
    public async Task SendOnAClosedPort_Throws()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.SendAsync(1, MakeFrame()));
    }

    [Fact]
    public async Task BadFrames_AreCounted()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        // A transport that corrupts everything it sends.
        await using var manager = new PortManager(runtime, _ =>
            new LoopbackTransport(corruptionRate: 1.0, seed: 99));

        await manager.OpenPortAsync(LoopbackPort());
        await manager.SendAsync(1, MakeFrame());

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (manager.BadFrameCount(1) == 0 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.True(manager.BadFrameCount(1) > 0, "a corrupt frame should have been counted");
        Assert.Equal(1, runtime.FindPort(1)!.FramesBad);
    }

    [Fact]
    public async Task CloseAll_ClosesEveryPort()
    {
        var runtime = new NodeRuntime();
        var configs = new List<PortConfig> { LoopbackPort(1), LoopbackPort(2) };
        runtime.ApplyPortConfig(configs);

        await using var manager = new PortManager(runtime);
        await manager.OpenAllAsync(configs);

        Assert.True(manager.IsPortRunning(1));
        Assert.True(manager.IsPortRunning(2));

        await manager.CloseAllAsync();

        Assert.False(manager.IsPortRunning(1));
        Assert.False(manager.IsPortRunning(2));
    }

    [Fact]
    public async Task PortStateChanged_FiresOnOpenAndClose()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime);

        var events = new List<PortStateChangedEventArgs>();
        manager.PortStateChanged += (_, e) => events.Add(e);

        await manager.OpenPortAsync(LoopbackPort());
        await manager.ClosePortAsync(1);

        Assert.Equal(2, events.Count);
        Assert.True(events[0].IsActive);
        Assert.False(events[1].IsActive);
        Assert.NotNull(events[1].Message);
    }
}

/// <summary>
/// The TCP transport against a real socket. This is the path QSPacket uses to
/// reach Dire Wolf, so it is worth testing against an actual listener rather
/// than a fake.
/// </summary>
public class KissTcpTransportTests
{
    private static byte[] MakeFrame(string text = "tcp test")
    {
        var frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            Encoding.ASCII.GetBytes(text),
            Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);
        return frame.ToBytes();
    }

    /// <summary>Runs a minimal echo TNC on a loopback port.</summary>
    private static (TcpListener Listener, int Port, Task Server) StartEchoTnc()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        var server = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            byte[] buffer = new byte[8192];
            try
            {
                while (true)
                {
                    int n = await stream.ReadAsync(buffer);
                    if (n <= 0) break;
                    await stream.WriteAsync(buffer.AsMemory(0, n));
                    await stream.FlushAsync();
                }
            }
            catch { /* client closed */ }
        });

        return (listener, port, server);
    }

    [Fact]
    public async Task TcpTransport_RoundTripsAFrameThroughARealSocket()
    {
        var (listener, port, _) = StartEchoTnc();
        try
        {
            await using var transport = new KissTcpTransport("127.0.0.1", port);
            await transport.OpenAsync();

            Assert.True(transport.IsOpen);

            byte[] sent = MakeFrame();
            await transport.SendAsync(sent);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await foreach (var received in transport.ReceiveAsync(cts.Token))
            {
                Assert.Equal(sent, received);
                break;
            }
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task TcpTransport_ReportsAClearErrorWhenNothingIsListening()
    {
        // Bind and immediately release a port so nothing is listening on it.
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int deadPort = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();

        await using var transport = new KissTcpTransport("127.0.0.1", deadPort);

        var ex = await Assert.ThrowsAsync<IOException>(() => transport.OpenAsync());

        Assert.Contains(deadPort.ToString(), ex.Message);
        Assert.Contains("Could not connect", ex.Message);
    }

    [Fact]
    public void TcpTransport_RejectsAnInvalidPortNumber()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new KissTcpTransport("127.0.0.1", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new KissTcpTransport("127.0.0.1", 70000));
    }

    [Fact]
    public void TcpTransport_RejectsAnEmptyHost()
    {
        Assert.Throws<ArgumentException>(() => new KissTcpTransport("", 8000));
    }

    [Fact]
    public async Task TcpTransport_DescriptionNamesTheEndpoint()
    {
        await using var transport = new KissTcpTransport("192.0.2.1", 8001);
        Assert.Contains("192.0.2.1:8001", transport.Description);
    }

    /// <summary>
    /// A corrupt frame must be reported, not delivered. The TNC in this test
    /// damages the payload before echoing it back.
    /// </summary>
    [Fact]
    public async Task TcpTransport_ReportsACorruptFrameRatherThanDeliveringIt()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        _ = Task.Run(async () =>
        {
            using var client = await listener.AcceptTcpClientAsync();
            var stream = client.GetStream();
            byte[] buffer = new byte[8192];
            try
            {
                while (true)
                {
                    int n = await stream.ReadAsync(buffer);
                    if (n <= 0) break;

                    // Damage a payload byte inside the KISS frame, leaving the
                    // FCS intact so the check must catch it.
                    byte[] damaged = buffer[..n];
                    if (damaged.Length > 10) damaged[6] ^= 0x01;

                    await stream.WriteAsync(damaged.AsMemory(0, n));
                    await stream.FlushAsync();
                }
            }
            catch { }
        });

        try
        {
            await using var transport = new KissTcpTransport("127.0.0.1", port);
            await transport.OpenAsync();

            var errors = new List<FrameErrorEventArgs>();
            transport.FrameError += (_, e) => errors.Add(e);

            await transport.SendAsync(MakeFrame());

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var delivered = new List<byte[]>();
            try
            {
                await foreach (var frame in transport.ReceiveAsync(cts.Token))
                    delivered.Add(frame);
            }
            catch (OperationCanceledException) { }

            Assert.Empty(delivered);
            Assert.NotEmpty(errors);
            Assert.Contains("FCS", errors[0].Reason);
        }
        finally { listener.Stop(); }
    }
}
