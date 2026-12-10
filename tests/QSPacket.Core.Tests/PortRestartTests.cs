using System.Runtime.CompilerServices;
using Packet.Ax25.Transport;
using Packet.Core;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A modem that hangs up must not leave the node deaf and silent. The port says
/// what happened, counts the restarts, and opens the modem again by itself.
/// </summary>
public class PortRestartTests
{
    private static PortConfig LoopbackPort() => new()
    {
        PortNum = 1, Id = "LOOP", Type = "INTERNAL", Band = PortBand.NonRadio,
    };

    /// <summary>
    /// Closing the KISS socket ends the receive stream with no exception. That
    /// used to be the end of it: the port sat quiet. It is now reported, with a
    /// restart number a sysop can see, and the port is opened again.
    /// </summary>
    [Fact]
    public async Task AClosedModemLinkIsReportedAndThePortIsReopened()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        int opened = 0;
        var states = new List<PortStateChangedEventArgs>();

        await using var manager = new PortManager(runtime, _ =>
            new HangingTransport(openNumber: Interlocked.Increment(ref opened)))
        {
            RestartDelay = TimeSpan.FromMilliseconds(50),
        };

        manager.PortStateChanged += (_, e) => { lock (states) states.Add(e); };

        await manager.OpenPortAsync(LoopbackPort());

        await WaitUntilAsync(() => manager.RestartCount(1) >= 1, "the port to report a restart");

        // The down message names the cause and the restart number, so the port
        // row and the console line say the same thing.
        Assert.Contains(states, e =>
            !e.IsActive &&
            e.Message is not null &&
            e.Message.Contains("modem link closed") &&
            e.Message.Contains("restart 1"));

        Assert.Equal(1, manager.RestartCount(1));

        // The port comes back up on its own, with no help from the sysop.
        await WaitUntilAsync(() => manager.IsPortRunning(1), "the port to come back up");

        Assert.True(runtime.FindPort(1)!.IsActive);
        Assert.True(Volatile.Read(ref opened) >= 2);
    }

    /// <summary>
    /// The sysop presses Restart while the node is already waiting to reopen a
    /// port after a fault. The two must not both open the port: the manual
    /// restart takes the waiting one's place, so the modem is opened once.
    /// </summary>
    [Fact]
    public async Task AManualRestartDuringAPendingFaultRestartOpensThePortOnce()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        int opened = 0;

        await using var manager = new PortManager(runtime, _ =>
            new FaultingTransport(openNumber: Interlocked.Increment(ref opened)))
        {
            RestartDelay = TimeSpan.FromMilliseconds(700),
        };

        await manager.OpenPortAsync(LoopbackPort());

        // The port faults, so a restart is now waiting out the delay.
        await WaitUntilAsync(() => manager.RestartCount(1) == 1, "the port to report the fault");

        await manager.RestartPortAsync(1, "Restarted by operator");

        Assert.True(manager.IsPortRunning(1));
        Assert.Equal(2, Volatile.Read(ref opened));

        // Long enough for the cancelled restart to have run, if it was not
        // cancelled. It must not open the port a second time.
        await Task.Delay(1500);

        Assert.Equal(2, Volatile.Read(ref opened));
        Assert.True(manager.IsPortRunning(1));
        Assert.Equal(1, manager.RestartCount(1));
    }

    /// <summary>
    /// A port that was closed on purpose is not a fault: it is not counted as a
    /// restart and it is not reopened behind the sysop's back.
    /// </summary>
    [Fact]
    public async Task AClosedPortIsNotCountedAsARestart()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([LoopbackPort()]);

        await using var manager = new PortManager(runtime, _ => new HangingTransport(openNumber: 2));

        await manager.OpenPortAsync(LoopbackPort());
        await manager.ClosePortAsync(1);

        await Task.Delay(100);

        Assert.Equal(0, manager.RestartCount(1));
        Assert.False(manager.IsPortRunning(1));
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string what)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);

        while (!condition())
        {
            if (DateTime.UtcNow >= deadline)
                throw new TimeoutException($"Timed out waiting for {what}.");

            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Faults once, on the first open, and stays up after that, so a test can
    /// watch one restart without a stream of them.
    /// </summary>
    private sealed class FaultingTransport(int openNumber) : IPortTransport
    {
        public string Description => "faulting modem";

        public bool IsOpen => true;

        public bool ModemStripsFcs => false;

        public Task OpenAsync(CancellationToken cancellationToken = default)
        {
            if (openNumber == 1)
            {
                _ = Task.Run(async () =>
                {
                    await Task.Delay(20);
                    Faulted?.Invoke(this, new TransportFaultedEventArgs
                    {
                        Reason = "modem link closed",
                        IsRetryable = true,
                    });
                });
            }

            return Task.CompletedTask;
        }

        public Task CloseAsync() => Task.CompletedTask;

        public async IAsyncEnumerable<byte[]> ReceiveAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);

            yield break;
        }

        public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

#pragma warning disable CS0067
        public event EventHandler<FrameErrorEventArgs>? FrameError;
#pragma warning restore CS0067

        public event EventHandler<TransportFaultedEventArgs>? Faulted;

        public IAx25Transport AsAx25Transport() => new Ax25TransportAdapter(this);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    /// <summary>
    /// A modem that hangs up the first time it is opened, as a crashed process
    /// does, and stays open after that. The second open is a real port again.
    /// </summary>
    private sealed class HangingTransport(int openNumber) : IPortTransport
    {
        public string Description => "hanging modem";

        public bool IsOpen => true;

        public bool ModemStripsFcs => false;

        public Task OpenAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task CloseAsync() => Task.CompletedTask;

        public async IAsyncEnumerable<byte[]> ReceiveAsync(
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            if (openNumber == 1)
            {
                // The socket closed: the stream ends with nothing to say.
                await Task.Yield();
                yield break;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);

            yield break;
        }

        public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

#pragma warning disable CS0067
        public event EventHandler<FrameErrorEventArgs>? FrameError;
        public event EventHandler<TransportFaultedEventArgs>? Faulted;
#pragma warning restore CS0067

        public IAx25Transport AsAx25Transport() => new Ax25TransportAdapter(this);

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
