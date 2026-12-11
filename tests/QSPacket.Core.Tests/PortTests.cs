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
    public void RecentConnectFailures_KeepsTheLastTwentyOnly()
    {
        var runtime = new NodeRuntime();

        for (int i = 0; i < 25; i++) runtime.NoteConnectFailure();

        var failures = runtime.RecentConnectFailures;

        Assert.Equal(NodeRuntime.ConnectFailureMemory, failures.Count);

        for (int i = 1; i < failures.Count; i++)
            Assert.True(failures[i] >= failures[i - 1], "the list is oldest first");
    }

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

        // The port card points at the COM port, not at the config: that is the
        // link the open attempt failed on.
        Assert.Equal(PortFailureStage.Device, runtime.FindPort(1)!.FailedStage);
    }

    [Fact]
    public async Task OpenPort_WithAClosedTcpPort_RecordsTheLinkAsTheFailure()
    {
        var runtime = new NodeRuntime();
        var config = new PortConfig
        {
            PortNum = 1,
            Id = "hf",
            Type = "ASYNC",
            IpAddr = "127.0.0.1",
            TcpPort = 1,
        };
        runtime.ApplyPortConfig([config]);

        await using var manager = new PortManager(runtime);

        await Assert.ThrowsAnyAsync<Exception>(() => manager.OpenPortAsync(config));

        Assert.Equal(PortFailureStage.Transport, runtime.FindPort(1)!.FailedStage);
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

        Assert.Contains("no COMPORT, TCPPORT, UDPPORT or TYPE=INTERNAL", ex.Message);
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

/// <summary>
/// The Dire Wolf configuration QSPacket writes for a soundcard port. These
/// settings used to be generated and then never written, so the port silently
/// ran the defaults; the text itself is what the process consumes.
/// </summary>
public class DireWolfConfigTests
{
    [Fact]
    public void GenerateConfig_WritesThePortsSettings()
    {
        string text = DireWolfProcess.GenerateConfig(
            "1.2.3.4", 9600, 8002, "RTS", 0, "COM4", fx25Tx: 32);

        Assert.Contains("ADEVICE 1.2.3.4", text);
        Assert.Contains("MODEM 9600", text);
        Assert.Contains("KISSPORT 8002", text);
        // Dire Wolf's serial PTT form is `PTT device RTS`.
        Assert.Contains("PTT COM4 RTS", text);
        Assert.Contains("FX25TX 32", text);
    }

    [Fact]
    public void GenerateConfig_DefaultsAnEmptyAudioDevice()
    {
        string text = DireWolfProcess.GenerateConfig("", 1200, 8001);

        Assert.Contains("ADEVICE 0.0.0.0", text);
    }

    [Fact]
    public void GenerateConfig_OmitsASerialPttWithNoDevice()
    {
        string text = DireWolfProcess.GenerateConfig("0.0.0.0", 1200, 8001, "RTS");

        // No PTT directive line (the managed block's comment mentions PTT).
        Assert.DoesNotContain("\nPTT ", text);
    }

    [Fact]
    public void GenerateConfig_OmitsFx25WhenOff()
    {
        string text = DireWolfProcess.GenerateConfig("0.0.0.0", 1200, 8001);

        Assert.DoesNotContain("FX25TX", text);
    }

    /// <summary>
    /// 300 baud is the HF packet modem. Dire Wolf needs the tones and the long
    /// bit recovery spelled out, or it uses the VHF defaults and copies an HF
    /// signal badly.
    /// </summary>
    [Fact]
    public void GenerateConfig_At300Baud_WritesTheHfPacketModem()
    {
        string text = DireWolfProcess.GenerateConfig("0.0.0.0", 300, 8001);

        Assert.Contains("MODEM 300 1600:1800 7@30 /4 D", text);
    }

    [Theory]
    [InlineData(1, "IL2PTX 1")]
    [InlineData(2, "IL2PTX 0")]
    public void GenerateConfig_WritesIl2pInDireWolfsForm(int il2pTx, string expected)
    {
        string text = DireWolfProcess.GenerateConfig("0.0.0.0", 1200, 8001, il2pTx: il2pTx);

        Assert.Contains(expected, text);
    }

    [Fact]
    public void GenerateConfig_OmitsIl2pWhenOff()
    {
        Assert.DoesNotContain("IL2PTX", DireWolfProcess.GenerateConfig("0.0.0.0", 1200, 8001));
    }

    /// <summary>Dire Wolf sends IL2P before FX.25, so the file reads in that order.</summary>
    [Fact]
    public void GenerateConfig_WritesIl2pAfterFx25()
    {
        string text = DireWolfProcess.GenerateConfig(
            "0.0.0.0", 1200, 8001, fx25Tx: 16, il2pTx: 1);

        Assert.True(text.IndexOf("FX25TX 16", StringComparison.Ordinal) <
                    text.IndexOf("IL2PTX 1", StringComparison.Ordinal));
    }

    /// <summary>Turning IL2P back off must remove the line on the next write.</summary>
    [Fact]
    public void MergeConfig_RemovesIl2pWhenItIsTurnedOff()
    {
        // A managed block whose IL2PTX line has the "off" form differs from one
        // without the line; replacing the block wholesale is what matters.
        string first = ManagedA(il2pTx: 1);
        string second = ManagedA();

        string merged = DireWolfProcess.MergeConfig(first, second);

        Assert.DoesNotContain("IL2PTX", merged);
        Assert.Equal(1, CountOccurrences(merged, DireWolfProcess.ManagedBlockStart));
    }

    private static string ManagedA(int fx25Tx = 0, int il2pTx = 0) =>
        DireWolfProcess.GenerateConfig("1.2.3.4", 9600, 8002, "RTS", 0, "COM4", fx25Tx, il2pTx);

    private static int CountOccurrences(string text, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    /// <summary>
    /// A sysop's hand additions must survive a restart. Only the block QSPacket
    /// owns is rewritten; comments and tuning stay exactly where they were.
    /// </summary>
    [Fact]
    public void MergeConfig_OnALegacyFile_KeepsHandEditsAndUpdatesManagedValues()
    {
        string existing = """
            # My station tuning
            ADEVICE 0.0.0.0
            CHANNEL 0
            MODEM 1200
            MYCALL N0CALL
            KISSPORT 8001
            DWAIT 30
            # end of my notes
            """;

        string merged = DireWolfProcess.MergeConfig(existing, ManagedA(fx25Tx: 32));

        Assert.Contains("# My station tuning", merged);
        Assert.Contains("DWAIT 30", merged);
        Assert.Contains("# end of my notes", merged);
        Assert.Contains("ADEVICE 1.2.3.4", merged);
        Assert.Contains("MODEM 9600", merged);
        Assert.Contains("KISSPORT 8002", merged);
        Assert.Contains("FX25TX 32", merged);
        Assert.Equal(1, CountOccurrences(merged, "ADEVICE"));
        Assert.Equal(1, CountOccurrences(merged, DireWolfProcess.ManagedBlockStart));
    }

    /// <summary>
    /// A channel the sysop added by hand keeps its own CHANNEL/MODEM lines: only
    /// the first occurrence of each managed directive is ours to replace.
    /// </summary>
    [Fact]
    public void MergeConfig_OnALegacyFile_KeepsASecondChannelIntact()
    {
        string existing = """
            ADEVICE 0.0.0.0
            CHANNEL 0
            MODEM 1200
            KISSPORT 8001
            CHANNEL 1
            MODEM 9600
            DWAIT 10
            """;

        string merged = DireWolfProcess.MergeConfig(existing, ManagedA());

        Assert.Contains("CHANNEL 1", merged);
        Assert.Contains("DWAIT 10", merged);
        Assert.Equal(2, CountOccurrences(merged, "CHANNEL "));
        Assert.Equal(2, CountOccurrences(merged, "MODEM "));
    }

    [Fact]
    public void MergeConfig_ReplacesOnlyTheManagedBlock()
    {
        string first = ManagedA(fx25Tx: 16) + "\n# after the block\nDWAIT 20\n";

        string merged = DireWolfProcess.MergeConfig(first, ManagedA(fx25Tx: 64));

        Assert.Contains("FX25TX 64", merged);
        Assert.DoesNotContain("FX25TX 16", merged);
        Assert.Contains("# after the block", merged);
        Assert.Contains("DWAIT 20", merged);
        Assert.Equal(1, CountOccurrences(merged, DireWolfProcess.ManagedBlockStart));
        Assert.Equal(1, CountOccurrences(merged, DireWolfProcess.ManagedBlockEnd));
    }

    [Fact]
    public void MergeConfig_IsIdempotent()
    {
        string existing = "# comment\nADEVICE 0.0.0.0\nDWAIT 5\n";
        string once = DireWolfProcess.MergeConfig(existing, ManagedA());
        string twice = DireWolfProcess.MergeConfig(once, ManagedA());

        Assert.Equal(once, twice);
    }

    [Fact]
    public void MergeConfig_KeepsWindowsLineEndings()
    {
        string existing = "# comment\r\nADEVICE 0.0.0.0\r\n";

        string merged = DireWolfProcess.MergeConfig(existing, ManagedA());

        Assert.Contains("\r\n", merged);
        Assert.DoesNotContain("\n", merged.Replace("\r\n", "", StringComparison.Ordinal));
    }

    /// <summary>
    /// An interrupted write can leave the start marker without its end marker.
    /// The rest of the file must still survive.
    /// </summary>
    [Fact]
    public void MergeConfig_WithAnOrphanedStartMarker_KeepsUnownedLines()
    {
        string existing = $"""
            {DireWolfProcess.ManagedBlockStart}
            ADEVICE 0.0.0.0
            MODEM 1200
            DWAIT 10
            # keep me
            """;

        string merged = DireWolfProcess.MergeConfig(existing, ManagedA());

        Assert.Contains("DWAIT 10", merged);
        Assert.Contains("# keep me", merged);
        Assert.Contains("ADEVICE 1.2.3.4", merged);
        Assert.Equal(1, CountOccurrences(merged, DireWolfProcess.ManagedBlockStart));
    }

    [Fact]
    public void MergeConfig_WithNoExistingFile_ReturnsTheManagedBlock()
    {
        string merged = DireWolfProcess.MergeConfig("", ManagedA());

        Assert.Equal(ManagedA(), merged);
        Assert.Contains(DireWolfProcess.ManagedBlockStart, merged);
        Assert.Contains(DireWolfProcess.ManagedBlockEnd, merged);
    }
}

/// <summary>
/// AXUDP against real UDP sockets. Two transports are paired on loopback, which
/// exercises the same wire form a linbpq peer would see.
/// </summary>
public class AxudpTransportTests
{
    private static byte[] MakeFrame(string text = "axudp test")
    {
        var frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            Encoding.ASCII.GetBytes(text),
            Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);
        return frame.ToBytes();
    }

    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    [Fact]
    public async Task Axudp_RoundTripsAFrameBetweenTwoPeers()
    {
        int portA = FreeUdpPort();
        int portB = FreeUdpPort();

        await using var a = new AxudpTransport("127.0.0.1", portB, localPort: portA);
        await using var b = new AxudpTransport("127.0.0.1", portA, localPort: portB);

        await a.OpenAsync();
        await b.OpenAsync();

        byte[] sent = MakeFrame();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        await a.SendAsync(sent, cts.Token);

        await foreach (var received in b.ReceiveAsync(cts.Token))
        {
            Assert.Equal(sent, received);
            break;
        }
    }

    /// <summary>
    /// An internet-facing UDP port must not accept frames from anyone but the
    /// configured peer. The datagram is reported, not delivered.
    /// </summary>
    [Fact]
    public async Task Axudp_RejectsDatagramsFromAnUnmappedSender()
    {
        int local = FreeUdpPort();

        // The port is linked to 127.0.0.2, but the datagram arrives from 127.0.0.1.
        await using var transport = new AxudpTransport("127.0.0.2", local, localPort: local);
        await transport.OpenAsync();

        var errors = new List<FrameErrorEventArgs>();
        transport.FrameError += (_, e) => errors.Add(e);

        using var peer = new Packet.Axudp.AxudpMultipointSocket(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await peer.SendAsync(new IPEndPoint(IPAddress.Loopback, local), MakeFrame(), cts.Token);

        using var receiveTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var delivered = new List<byte[]>();
        try
        {
            await foreach (var frame in transport.ReceiveAsync(receiveTimeout.Token))
                delivered.Add(frame);
        }
        catch (OperationCanceledException) { /* expected: nothing is accepted */ }

        Assert.Empty(delivered);
        Assert.Single(errors);
        Assert.Contains("unmapped", errors[0].Reason);
    }

    [Fact]
    public async Task Axudp_IsOpenOnlyOnceOpened()
    {
        int port = FreeUdpPort();
        await using var transport = new AxudpTransport("127.0.0.1", port);

        Assert.False(transport.IsOpen);
        Assert.True(transport.ModemStripsFcs);

        await transport.OpenAsync();
        Assert.True(transport.IsOpen);

        await transport.CloseAsync();
        Assert.False(transport.IsOpen);
    }

    [Fact]
    public void Axudp_RejectsAnInvalidConfiguration()
    {
        Assert.Throws<ArgumentException>(() => new AxudpTransport("", 10093));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AxudpTransport("127.0.0.1", 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new AxudpTransport("127.0.0.1", 10093, localPort: 70000));
    }

    [Fact]
    public async Task Axudp_SendBeforeOpen_Throws()
    {
        await using var transport = new AxudpTransport("127.0.0.1", FreeUdpPort());
        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SendAsync(MakeFrame()));
    }
}

public class AxudpPortTests
{
    [Fact]
    public async Task OpenPort_AxudpWithoutAPeerAddress_ReportsAClearReason()
    {
        var runtime = new NodeRuntime();
        var config = new PortConfig
        {
            PortNum = 1,
            Id = "IP link",
            Type = "AXUDP",
            UdpPort = 10093,
        };
        runtime.ApplyPortConfig([config]);

        await using var manager = new PortManager(runtime);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.OpenPortAsync(config));

        Assert.Contains("IPADDR", ex.Message);
        Assert.False(runtime.FindPort(1)!.IsActive);
    }

    [Fact]
    public async Task OpenPort_AxudpWithoutAUdpPort_ReportsAClearReason()
    {
        var runtime = new NodeRuntime();
        var config = new PortConfig
        {
            PortNum = 1,
            Id = "IP link",
            Type = "AXUDP",
            IpAddr = "127.0.0.1",
        };
        runtime.ApplyPortConfig([config]);

        await using var manager = new PortManager(runtime);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(
            () => manager.OpenPortAsync(config));

        Assert.Contains("UDPPORT", ex.Message);
    }

    /// <summary>
    /// The whole point of the port: a real AXUDP port opens, reports active, and
    /// closes cleanly, which the dead AXIP checkbox never did.
    /// </summary>
    [Fact]
    public async Task OpenPort_AxudpPortOpensAndCarriesTraffic()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
        probe.Dispose();

        var runtime = new NodeRuntime();
        var config = new PortConfig
        {
            PortNum = 1,
            Id = "IP link",
            Type = "AXUDP",
            IpAddr = "127.0.0.1",
            UdpPort = port,
            Band = PortBand.NonRadio,
        };
        runtime.ApplyPortConfig([config]);

        await using var manager = new PortManager(runtime);

        var received = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        manager.FrameReceived += (_, e) => received.Enqueue(e.Frame);

        await manager.OpenPortAsync(config);
        Assert.True(runtime.FindPort(1)!.IsActive);
        Assert.True(manager.IsPortRunning(1));

        using var peer = new Packet.Axudp.AxudpMultipointSocket(0);
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        byte[] frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            Encoding.ASCII.GetBytes("axudp port"), Ax25Pid.NoLayer3,
            isCommand: true, pollFinal: false, digipeaters: []).ToBytes();

        await peer.SendAsync(new IPEndPoint(IPAddress.Loopback, port), frame, cts.Token);

        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (received.IsEmpty && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Single(received);
        Assert.Equal(frame, received.Single());
        Assert.Equal(1, runtime.FindPort(1)!.FramesRx);

        await manager.ClosePortAsync(1);
        Assert.False(runtime.FindPort(1)!.IsActive);
    }
}
