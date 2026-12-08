using QSPacket.App.ViewModels;
using QSPacket.Core.Yapp;
using Xunit;

namespace QSPacket.App.Tests;

public class YappTransferTests
{
    private sealed class TempFolder : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(
            System.IO.Path.GetTempPath(), "qspacket-yapp-ui-" + Guid.NewGuid().ToString("N"));

        public TempFolder() => Directory.CreateDirectory(Path);

        public string File(string name) => System.IO.Path.Combine(Path, name);

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }

    private static byte[] Payload(int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)(i % 256);
        return data;
    }

    [Fact]
    public void Sending_a_file_puts_frames_on_the_link_and_the_far_end_gets_it()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = Payload(2000);
        System.IO.File.WriteAllBytes(source.File("send.bin"), payload);

        var frames = new List<byte[]>();
        var transfer = new YappTransferViewModel(
            (_, _, frame) => { frames.Add(frame); return true; },
            new YappOptions { ReceiveDirectory = source.Path });

        var receiver = new YappSession(new YappOptions { ReceiveDirectory = target.Path });
        receiver.StartReceive();

        transfer.SendFile(source.File("send.bin"), 1, "W1ABC-7");
        Assert.True(transfer.IsActive);
        Assert.True(transfer.IsSending);
        Assert.NotEmpty(frames);

        for (int i = 0; i < 20_000 && (transfer.IsActive || !receiver.IsFinished); i++)
        {
            foreach (byte[] frame in frames) receiver.Feed(frame);
            frames.Clear();

            while (receiver.TryTakeFrame(out byte[] reply)) transfer.Feed(1, "W1ABC-7", reply);
        }

        Assert.False(transfer.IsActive);
        Assert.True(receiver.Succeeded, receiver.Message);
        Assert.Equal(payload, System.IO.File.ReadAllBytes(Assert.Single(Directory.GetFiles(target.Path))));
        Assert.Contains("Sent send.bin", transfer.Status);

        // With the transfer over, this session's bytes belong to the console again.
        Assert.False(transfer.Handles(1, "W1ABC-7"));
    }

    [Fact]
    public void A_file_the_far_end_sends_is_written_to_the_receive_folder()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = Payload(900);
        System.IO.File.WriteAllBytes(source.File("incoming.bin"), payload);

        var sender = new YappSession(new YappOptions { ReceiveDirectory = source.Path });
        var frames = new List<byte[]>();

        var transfer = new YappTransferViewModel(
            (_, _, frame) => { frames.Add(frame); return true; },
            new YappOptions { ReceiveDirectory = target.Path });

        transfer.ArmReceive(1, "W1ABC-7");
        Assert.True(transfer.IsReceiving);
        Assert.True(transfer.Handles(1, "w1abc-7"));   // callsigns compare case-blind

        sender.StartSend(source.File("incoming.bin"));

        for (int i = 0; i < 20_000 && (!sender.IsFinished || transfer.IsActive); i++)
        {
            while (sender.TryTakeFrame(out byte[] frame)) transfer.Feed(1, "W1ABC-7", frame);

            foreach (byte[] frame in frames) sender.Feed(frame);
            frames.Clear();
        }

        Assert.False(transfer.IsActive);
        Assert.True(sender.Succeeded, sender.Message);
        Assert.Equal(payload, System.IO.File.ReadAllBytes(Assert.Single(Directory.GetFiles(target.Path))));
    }

    [Fact]
    public void Another_station_s_bytes_do_not_disturb_the_transfer()
    {
        using var target = new TempFolder();

        var transfer = new YappTransferViewModel(
            (_, _, _) => true,
            new YappOptions { ReceiveDirectory = target.Path });

        transfer.ArmReceive(1, "W1ABC-7");
        transfer.Feed(1, "G4XYZ-2", [0x05, 0x01]);

        Assert.True(transfer.IsActive);
        Assert.Equal("Waiting for a file", transfer.Status);
        Assert.False(transfer.Handles(1, "G4XYZ-2"));
        Assert.False(transfer.Handles(2, "W1ABC-7"));   // wrong port, too
    }

    [Fact]
    public void Cancelling_stops_the_transfer_and_says_why()
    {
        using var target = new TempFolder();
        var frames = new List<byte[]>();

        var transfer = new YappTransferViewModel(
            (_, _, frame) => { frames.Add(frame); return true; },
            new YappOptions { ReceiveDirectory = target.Path });

        transfer.ArmReceive(1, "W1ABC-7");
        transfer.Cancel("Operator stopped it");

        Assert.False(transfer.IsActive);
        Assert.Contains("Operator stopped it", transfer.Status);

        // The far end is told, rather than being left to time out.
        Assert.Contains(frames, f => f[0] == 0x18);
    }

    [Fact]
    public void Session_bytes_are_matched_on_the_full_callsign()
    {
        using var target = new TempFolder();

        var transfer = new YappTransferViewModel(
            (_, _, _) => true,
            new YappOptions { ReceiveDirectory = target.Path });

        transfer.ArmReceive(1, "GB7TST-7");

        Assert.True(transfer.Handles(1, "GB7TST-7"));
        Assert.True(transfer.Handles(1, "gb7tst-7"));

        // A different SSID is a different session, not this transfer.
        Assert.False(transfer.Handles(1, "GB7TST-8"));
        Assert.False(transfer.Handles(1, "GB7TST"));
    }

    [Fact]
    public void A_large_file_goes_out_in_capped_bursts_and_still_completes()
    {
        using var source = new TempFolder();
        using var target = new TempFolder();

        byte[] payload = Payload(40_000);
        System.IO.File.WriteAllBytes(source.File("big.bin"), payload);

        var frames = new List<byte[]>();
        var transfer = new YappTransferViewModel(
            (_, _, frame) => { frames.Add(frame); return true; },
            new YappOptions { ReceiveDirectory = target.Path });

        var receiver = new YappSession(new YappOptions { ReceiveDirectory = target.Path + "-rx" });
        Directory.CreateDirectory(target.Path + "-rx");
        receiver.StartReceive();

        transfer.SendFile(source.File("big.bin"), 1, "W1ABC-7");

        int fed = 0;
        int largestBurst = frames.Count;

        // 40 kB at 200 bytes a block is ~200 frames. One pump must never send
        // them all and freeze the window, and the transfer still has to finish.
        for (int i = 0; i < 50_000 && (transfer.IsActive || !receiver.IsFinished); i++)
        {
            while (fed < frames.Count) receiver.Feed(frames[fed++]);

            // Measured per call: the cap is on one pump, not on a whole loop.
            int before = frames.Count;
            while (receiver.TryTakeFrame(out byte[] reply))
            {
                transfer.Feed(1, "W1ABC-7", reply);
                largestBurst = Math.Max(largestBurst, frames.Count - before);
                before = frames.Count;
            }

            transfer.Tick(TimeSpan.FromSeconds(1));
            largestBurst = Math.Max(largestBurst, frames.Count - before);
        }

        Assert.True(largestBurst <= 64, $"one pump produced {largestBurst} frames");
        Assert.True(receiver.Succeeded, receiver.Message);
        Assert.Equal(payload, System.IO.File.ReadAllBytes(Assert.Single(Directory.GetFiles(target.Path + "-rx"))));
    }

    [Fact]
    public void A_fresh_view_model_owns_no_session_so_the_console_is_untouched()
    {
        using var target = new TempFolder();

        var transfer = new YappTransferViewModel(
            (_, _, _) => true,
            new YappOptions { ReceiveDirectory = target.Path });

        Assert.False(transfer.IsActive);
        Assert.False(transfer.Handles(1, "W1ABC-7"));
    }
}
