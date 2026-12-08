using System.Threading.Channels;
using Packet.Ax25.Session;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Sessions;
using QSPacket.Core.Yapp;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A YAPP transfer carried by the real SessionManager and the real AX.25
/// session layer: two ports joined by an in-memory link, standing in for two
/// radios. Everything above the wire is the shipping code path.
/// </summary>
public class YappOverSessionTests
{
    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "qspacket-yapp-link-" + Guid.NewGuid().ToString("N"));

        public TempFolder() => Directory.CreateDirectory(Path);

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }

    /// <summary>
    /// A transport whose frames turn up on another one, the way two radios on
    /// the same channel hear each other.
    /// </summary>
    private sealed class PipeTransport : IPortTransport
    {
        private readonly Channel<byte[]> _inbound = Channel.CreateUnbounded<byte[]>();

        public PipeTransport? Peer { get; set; }

        public string Description => "In-memory pipe";
        public bool IsOpen { get; private set; }
        public bool ModemStripsFcs => true;

#pragma warning disable CS0067 // An ideal link cannot corrupt or fault a frame.
        public event EventHandler<FrameErrorEventArgs>? FrameError;
        public event EventHandler<TransportFaultedEventArgs>? Faulted;
#pragma warning restore CS0067

        public Task OpenAsync(CancellationToken cancellationToken = default)
        {
            IsOpen = true;
            return Task.CompletedTask;
        }

        public Task CloseAsync()
        {
            IsOpen = false;
            _inbound.Writer.TryComplete();
            return Task.CompletedTask;
        }

        public Task SendAsync(ReadOnlyMemory<byte> frame, CancellationToken cancellationToken = default)
        {
            Peer?._inbound.Writer.TryWrite(frame.ToArray());
            return Task.CompletedTask;
        }

        public async IAsyncEnumerable<byte[]> ReceiveAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await foreach (byte[] frame in _inbound.Reader.ReadAllAsync(cancellationToken))
                yield return frame;
        }

        public Packet.Ax25.Transport.IAx25Transport AsAx25Transport() => new Ax25TransportAdapter(this);

        public ValueTask DisposeAsync()
        {
            IsOpen = false;
            _inbound.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task A_yapp_file_crosses_a_real_session_between_two_ports()
    {
        var left = new PipeTransport();
        var right = new PipeTransport();
        left.Peer = right;
        right.Peer = left;

        var ports = new Dictionary<int, PortConfig>
        {
            [1] = new PortConfig { PortNum = 1, Id = "LEFT", Type = "INTERNAL" },
            [2] = new PortConfig { PortNum = 2, Id = "RIGHT", Type = "INTERNAL" },
        };

        await using var sessions = new SessionManager(
            new NodeRuntime(), policy: null, portLookup: num => ports.GetValueOrDefault(num));

        await sessions.AttachAsync(1, left, "GB7TST");
        await sessions.AttachAsync(2, right, "W1ABC");

        Ax25Session link = await sessions.ConnectAsync(1, "W1ABC").WaitAsync(TimeSpan.FromSeconds(20));

        using var source = new TempFolder();
        using var target = new TempFolder();

        var payload = new byte[1500];
        for (int i = 0; i < payload.Length; i++) payload[i] = (byte)(i % 256);
        File.WriteAllBytes(source.File("over.bin"), payload);

        // The far end: a YAPP receiver answering on the session the manager
        // accepted on port 2.
        var receiver = new YappSession(new YappOptions { ReceiveDirectory = target.Path });
        receiver.StartReceive();

        sessions.Layer3DataReceived += (_, e) =>
        {
            if (e.Pid != YappSession.Pid || e.PortNum != 2) return;

            receiver.Feed(e.Info.Span);

            while (receiver.TryTakeFrame(out byte[] reply))
                sessions.SendLayer3(2, e.Session, reply, YappSession.Pid);
        };

        // The near end: the sender on the session the manager dialled out.
        var sender = new YappSession(new YappOptions { ReceiveDirectory = source.Path });
        var gate = new object();
        bool sendFailed = false;

        void Pump()
        {
            lock (gate)
            {
                while (sender.TryTakeFrame(out byte[] frame))
                    if (!sessions.SendLayer3(1, link, frame, YappSession.Pid)) sendFailed = true;
            }
        }

        sessions.Layer3DataReceived += (_, e) =>
        {
            if (e.Pid != YappSession.Pid || e.PortNum != 1) return;

            lock (gate) sender.Feed(e.Info.Span);
            Pump();
        };

        sender.StartSend(source.File("over.bin"));
        Pump();

        DateTime deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline && !(sender.IsFinished && receiver.IsFinished))
        {
            Pump();
            await Task.Delay(20);
        }

        Assert.False(sendFailed, "the link refused a YAPP frame");
        Assert.True(receiver.Succeeded, receiver.Message);
        Assert.True(sender.Succeeded, sender.Message);
        Assert.Equal(payload, File.ReadAllBytes(Assert.Single(Directory.GetFiles(target.Path))));
    }
}
