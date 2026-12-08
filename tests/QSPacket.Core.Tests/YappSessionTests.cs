using System.Text;
using QSPacket.Core.Yapp;
using Xunit;

namespace QSPacket.Core.Tests;

public class YappSessionTests
{
    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "qspacket-yapp-" + Guid.NewGuid().ToString("N"));

        public TempFolder() => Directory.CreateDirectory(Path);

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }

    private static byte[] BinaryPayload(int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)(i % 256);
        return data;
    }

    /// <summary>Carries frames between two sessions until both are finished.</summary>
    private static void Pump(YappSession sender, YappSession receiver, int chunk = 0, int limit = 200_000)
    {
        for (int i = 0; i < limit; i++)
        {
            if (sender.IsFinished && receiver.IsFinished) return;

            while (sender.TryTakeFrame(out byte[] outbound)) Deliver(receiver, outbound, chunk);
            while (receiver.TryTakeFrame(out byte[] reply)) Deliver(sender, reply, chunk);
        }
    }

    private static void Deliver(YappSession target, byte[] frame, int chunk)
    {
        if (chunk <= 0)
        {
            target.Feed(frame);
            return;
        }

        for (int offset = 0; offset < frame.Length; offset += chunk)
        {
            int length = Math.Min(chunk, frame.Length - offset);
            target.Feed(frame.AsSpan(offset, length));
        }
    }

    private static (YappSession Sender, YappSession Receiver) Pair(
        TempFolder source, TempFolder target, bool checksum = false, bool resume = false)
    {
        var sender = new YappSession(new YappOptions { ReceiveDirectory = source.Path });
        var receiver = new YappSession(new YappOptions
        {
            ReceiveDirectory = target.Path,
            PreferChecksum = checksum,
            AllowResume = resume,
        });

        receiver.StartReceive();
        return (sender, receiver);
    }

    [Fact]
    public void A_binary_file_round_trips_byte_for_byte()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = BinaryPayload(5000);
        File.WriteAllBytes(source.File("payload.bin"), payload);

        var (sender, receiver) = Pair(source, target);
        sender.StartSend(source.File("payload.bin"));
        Pump(sender, receiver);

        Assert.True(sender.Succeeded, sender.Message);
        Assert.True(receiver.Succeeded, receiver.Message);

        string received = Assert.Single(Directory.GetFiles(target.Path));
        Assert.Equal("payload.bin", Path.GetFileName(received));
        Assert.Equal(payload, File.ReadAllBytes(received));
    }

    [Fact]
    public void Blocks_reassemble_when_the_link_delivers_one_byte_at_a_time()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = BinaryPayload(700);
        File.WriteAllBytes(source.File("frag.bin"), payload);

        var (sender, receiver) = Pair(source, target);
        sender.StartSend(source.File("frag.bin"));
        Pump(sender, receiver, chunk: 1);

        Assert.True(receiver.Succeeded, receiver.Message);
        Assert.Equal(payload, File.ReadAllBytes(Assert.Single(Directory.GetFiles(target.Path))));
    }

    [Fact]
    public void A_checksummed_transfer_is_requested_with_ack_ack_and_verified()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = BinaryPayload(1200);
        File.WriteAllBytes(source.File("csum.bin"), payload);

        var (sender, receiver) = Pair(source, target, checksum: true);
        sender.StartSend(source.File("csum.bin"));
        Pump(sender, receiver);

        Assert.True(receiver.Succeeded, receiver.Message);
        Assert.True(sender.UseChecksum);
        Assert.Equal(payload, File.ReadAllBytes(Assert.Single(Directory.GetFiles(target.Path))));
    }

    [Fact]
    public void A_bad_checksum_cancels_the_transfer()
    {
        using var target = new TempFolder();
        var receiver = new YappSession(new YappOptions
        {
            ReceiveDirectory = target.Path,
            PreferChecksum = true,
        });

        receiver.StartReceive();
        receiver.Feed([0x05, 0x01]);
        Assert.True(receiver.TryTakeFrame(out byte[] rr));
        Assert.Equal([0x06, 0x01], rr);

        byte[] header = Encoding.ASCII.GetBytes("bad.bin\0" + 4 + "\0");
        receiver.Feed([0x01, (byte)header.Length, .. header]);
        Assert.True(receiver.TryTakeFrame(out byte[] accept));
        Assert.Equal([0x06, 0x06], accept);   // RT: checksums please

        receiver.Feed([0x02, 0x04, (byte)'a', (byte)'b', (byte)'c', (byte)'d', 0x00]);

        Assert.True(receiver.IsFinished);
        Assert.False(receiver.Succeeded);
        Assert.Contains("Checksum", receiver.Message);

        Assert.True(receiver.TryTakeFrame(out byte[] cancel));
        Assert.Equal(0x18, cancel[0]);
    }

    [Fact]
    public void An_interrupted_transfer_resumes_from_the_partial_file()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = BinaryPayload(3000);
        File.WriteAllBytes(source.File("resume.bin"), payload);

        // What a transfer cut short half way leaves behind.
        File.WriteAllBytes(target.File("resume.bin"), payload[..1200]);

        var (sender, receiver) = Pair(source, target, resume: true);
        sender.StartSend(source.File("resume.bin"));
        Pump(sender, receiver);

        Assert.True(receiver.Succeeded, receiver.Message);
        Assert.True(sender.UseChecksum, $"receiver: {receiver.Message} / sender: {sender.Message} / files: {string.Join(", ", Directory.GetFiles(target.Path).Select(Path.GetFileName))}");
        Assert.Equal(payload, File.ReadAllBytes(target.File("resume.bin")));
    }

    [Fact]
    public void A_block_length_byte_of_zero_means_256_bytes()
    {
        using var target = new TempFolder();
        var receiver = new YappSession(new YappOptions { ReceiveDirectory = target.Path });

        receiver.StartReceive();
        receiver.Feed([0x05, 0x01]);
        Assert.True(receiver.TryTakeFrame(out _));

        byte[] header = Encoding.ASCII.GetBytes("big.bin\0" + 256 + "\0");
        receiver.Feed([0x01, (byte)header.Length, .. header]);
        Assert.True(receiver.TryTakeFrame(out byte[] accept));
        Assert.Equal([0x06, 0x02], accept);   // RF: plain blocks

        byte[] data = BinaryPayload(256);
        receiver.Feed([0x02, 0x00, .. data]);
        receiver.Feed([0x03, 0x01]);
        Assert.True(receiver.TryTakeFrame(out byte[] ack));
        Assert.Equal([0x06, 0x03], ack);      // AF

        Assert.Equal(data, File.ReadAllBytes(target.File("big.bin")));
    }

    [Fact]
    public void Cancelling_sends_a_cancel_and_releases_the_session()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        File.WriteAllBytes(source.File("stop.bin"), BinaryPayload(400));

        var (sender, receiver) = Pair(source, target);
        sender.StartSend(source.File("stop.bin"));

        // The SI is already queued, so the cancel follows it.
        Assert.True(sender.TryTakeFrame(out byte[] si));
        Assert.Equal(0x05, si[0]);

        sender.Cancel("Operator stopped it");

        Assert.True(sender.TryTakeFrame(out byte[] cancel));
        Assert.Equal(0x18, cancel[0]);

        receiver.Feed(cancel);
        Assert.True(receiver.IsFinished);
        Assert.False(receiver.Succeeded);
        Assert.Contains("Operator stopped it", receiver.Message);

        Assert.True(receiver.TryTakeFrame(out byte[] ack));
        Assert.Equal(0x06, ack[0]);
        Assert.Equal(0x05, ack[1]);           // CA: cancel acknowledged

        sender.Reset();
        Assert.Equal(YappState.Idle, sender.State);
    }

    [Fact]
    public void A_received_file_never_overwrites_one_already_there()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = BinaryPayload(300);
        File.WriteAllBytes(source.File("dup.bin"), payload);

        // A completely different file already sitting under the same name.
        File.WriteAllBytes(target.File("dup.bin"), [1, 2, 3]);

        var (sender, receiver) = Pair(source, target);
        sender.StartSend(source.File("dup.bin"));
        Pump(sender, receiver);

        Assert.True(receiver.Succeeded, receiver.Message);

        string[] files = Directory.GetFiles(target.Path);
        Assert.Equal(2, files.Length);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(target.File("dup.bin")));
        Assert.Equal(payload, File.ReadAllBytes(target.File("dup_1.bin")));
    }

    [Fact]
    public void An_unanswered_SI_is_retried_then_times_out()
    {
        using var source = new TempFolder();
        File.WriteAllBytes(source.File("lost.bin"), BinaryPayload(10));

        var sender = new YappSession(new YappOptions { ReceiveDirectory = source.Path });
        sender.StartSend(source.File("lost.bin"));

        for (int i = 0; i < 6; i++) sender.Tick(TimeSpan.FromSeconds(21));

        Assert.True(sender.IsFinished);
        Assert.False(sender.Succeeded);
        Assert.Contains("Timeout", sender.Message);
    }
}
