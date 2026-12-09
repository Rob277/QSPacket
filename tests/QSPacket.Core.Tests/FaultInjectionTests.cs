using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using QSPacket.Core.Yapp;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// What the node does when something breaks rather than when everything works.
/// <para>
/// The link drops in the middle of a YAPP transfer, a route goes stale while
/// nobody re-announces it, and a forwarding peer refuses two attempts before it
/// answers. Each test uses the real engine, a temporary folder and no radio, so
/// a failure here points at the code and not at a machine.
/// </para>
/// </summary>
public sealed class FaultInjectionTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 0, 0, TimeSpan.Zero);
    private const string Peer = "GB7ABC";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-fault-" + Guid.NewGuid().ToString("N"));

    public FaultInjectionTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private string Dir(string name)
    {
        string path = Path.Combine(_dir, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static byte[] Payload(int length)
    {
        var data = new byte[length];
        for (int i = 0; i < length; i++) data[i] = (byte)(i % 256);
        return data;
    }

    /// <summary>
    /// Carries frames until <paramref name="stop"/> says the link is gone, then
    /// stops delivering anything in either direction. This is a link drop, not
    /// a slow link: nothing queued is delivered afterwards.
    /// </summary>
    private static void PumpUntilDropped(YappSession sender, YappSession receiver, Func<bool> stop)
    {
        for (int i = 0; i < 100_000; i++)
        {
            if (stop()) return;

            if (sender.TryTakeFrame(out byte[] outbound))
            {
                receiver.Feed(outbound);
                continue;
            }

            if (receiver.TryTakeFrame(out byte[] reply))
            {
                sender.Feed(reply);
                continue;
            }

            return;
        }
    }

    private static void PumpToEnd(YappSession sender, YappSession receiver)
    {
        for (int i = 0; i < 100_000; i++)
        {
            if (sender.IsFinished && receiver.IsFinished) return;

            if (sender.TryTakeFrame(out byte[] outbound)) { receiver.Feed(outbound); continue; }
            if (receiver.TryTakeFrame(out byte[] reply)) { sender.Feed(reply); continue; }
        }
    }

    // ------------------------------------------------------------------- YAPP

    [Fact]
    public void A_dropped_YAPP_link_leaves_the_receiver_short_and_the_sender_awake()
    {
        string source = Dir("source");
        string target = Dir("target");

        byte[] payload = Payload(5_000);
        File.WriteAllBytes(Path.Combine(source, "payload.bin"), payload);

        var sender = new YappSession(new YappOptions { ReceiveDirectory = source });
        var receiver = new YappSession(new YappOptions { ReceiveDirectory = target });
        receiver.StartReceive();
        sender.StartSend(Path.Combine(source, "payload.bin"));

        // The link dies once the receiver has written some blocks of real data.
        PumpUntilDropped(sender, receiver, () => receiver.BytesTransferred >= 600);

        Assert.True(receiver.BytesTransferred > 0, "the drop must come after real data");
        Assert.True(receiver.BytesTransferred < payload.Length);

        // A YAPP sender pushing data has no data-phase timeout, so it sits in
        // Sending rather than failing by itself. That is the protocol: the
        // operator or the AX.25 layer decides the link is gone.
        Assert.Equal(YappState.Sending, sender.State);
        Assert.True(sender.IsActive);
        Assert.Equal(YappState.Receiving, receiver.State);

        // The operator gives up on it, and the transfer ends with a reason.
        sender.Cancel("Link dropped");
        Assert.Equal(YappState.Failed, sender.State);
        Assert.Contains("Link dropped", sender.Message ?? "");

        // The receiver never heard an end of file, so it is not told the file
        // arrived: a short file is never announced as a complete one.
        Assert.Equal(YappState.Receiving, receiver.State);

        // Closing the receiver flushes what it wrote. The partial file is real
        // and short, and the count of bytes moved is what it holds.
        long moved = receiver.BytesTransferred;
        receiver.Reset();

        string partial = Path.Combine(target, "payload.bin");
        Assert.True(File.Exists(partial));
        Assert.Equal(moved, new FileInfo(partial).Length);
    }

    [Fact]
    public void The_next_attempt_after_a_drop_starts_clean_and_keeps_the_partial_file()
    {
        string source = Dir("source2");
        string target = Dir("target2");

        byte[] payload = Payload(3_000);
        File.WriteAllBytes(Path.Combine(source, "payload.bin"), payload);

        var first = new YappSession(new YappOptions { ReceiveDirectory = source });
        var receiver = new YappSession(new YappOptions { ReceiveDirectory = target });
        receiver.StartReceive();
        first.StartSend(Path.Combine(source, "payload.bin"));

        PumpUntilDropped(first, receiver, () => receiver.BytesTransferred >= 400);
        first.Cancel("Link dropped");

        // A second attempt with resume off writes a new name: the half file on
        // the sysop's disk is never overwritten or appended to by accident.
        receiver.Reset();
        long partialLength = new FileInfo(Path.Combine(target, "payload.bin")).Length;
        Assert.InRange(partialLength, 1, payload.Length - 1);
        receiver.StartReceive();

        var second = new YappSession(new YappOptions { ReceiveDirectory = source });
        second.StartSend(Path.Combine(source, "payload.bin"));
        PumpToEnd(second, receiver);

        Assert.Equal(YappState.Done, second.State);
        Assert.Equal(YappState.Done, receiver.State);

        Assert.Equal(partialLength, new FileInfo(Path.Combine(target, "payload.bin")).Length);
        string complete = Path.Combine(target, "payload_1.bin");
        Assert.True(File.Exists(complete), "the second file needs its own name");
        Assert.Equal(payload, File.ReadAllBytes(complete));
    }

    [Fact]
    public void A_resumed_attempt_continues_the_partial_file_instead_of_starting_again()
    {
        string source = Dir("source3");
        string target = Dir("target3");

        byte[] payload = Payload(2_400);
        File.WriteAllBytes(Path.Combine(source, "payload.bin"), payload);

        var first = new YappSession(new YappOptions { ReceiveDirectory = source });
        var receiver = new YappSession(new YappOptions
        {
            ReceiveDirectory = target,
            AllowResume = true,
        });
        receiver.StartReceive();
        first.StartSend(Path.Combine(source, "payload.bin"));

        PumpUntilDropped(first, receiver, () => receiver.BytesTransferred >= 400);
        first.Cancel("Link dropped");

        receiver.Reset();
        long partialLength = new FileInfo(Path.Combine(target, "payload.bin")).Length;
        Assert.InRange(partialLength, 1, payload.Length - 1);

        receiver.StartReceive();

        var second = new YappSession(new YappOptions { ReceiveDirectory = source });
        second.StartSend(Path.Combine(source, "payload.bin"));
        PumpToEnd(second, receiver);

        Assert.Equal(YappState.Done, second.State);

        // One file, whole, and the resume started from where the drop left it
        // rather than from zero.
        string[] files = Directory.GetFiles(target);
        Assert.Single(files);
        Assert.Equal(payload, File.ReadAllBytes(files[0]));
        Assert.Equal(payload.Length, second.BytesTransferred);
    }

    // ------------------------------------------------------------- route aging

    private static RouteEntry Route(string destination, string neighbour, bool isFixed = false) => new()
    {
        DestinationCall = destination,
        DestinationAlias = destination.Length > 3 ? destination[..3] : destination,
        NeighbourCall = neighbour,
        Quality = 200,
        Port = 1,
        PortId = "VHF",
        IsFixed = isFixed,
        LastHeard = Now,
    };

    [Fact]
    public void A_route_is_dropped_only_after_it_passes_the_obsolescence_limit()
    {
        var table = new RoutingTable();
        Assert.True(table.AddOrUpdateRoute(Route("GB7TST", "M0AAA")));

        const int limit = 3;

        for (int age = 1; age <= limit; age++)
        {
            Assert.Equal(0, table.AgeRoutes(limit));
            Assert.Single(table.AllRoutes);
            Assert.Equal(age, table.AllRoutes.First().ObsolescenceCount);
        }

        // The count equal to the limit is still a usable route; one more
        // interval without hearing it is what removes it.
        Assert.Equal(1, table.AgeRoutes(limit));
        Assert.Empty(table.AllRoutes);
        Assert.Equal(0, table.NodeCount);
    }

    [Fact]
    public void Hearing_a_route_again_resets_its_age()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(Route("GB7TST", "M0AAA"));

        table.AgeRoutes(3);
        table.AgeRoutes(3);
        Assert.Equal(2, table.AllRoutes.First().ObsolescenceCount);

        // The same path, announced again: the route is fresh, not dying.
        table.AddOrUpdateRoute(Route("GB7TST", "M0AAA"));
        Assert.Equal(0, table.AllRoutes.First().ObsolescenceCount);

        Assert.Equal(0, table.AgeRoutes(3));
        Assert.Equal(0, table.AgeRoutes(3));
        Assert.Equal(2, table.AllRoutes.First().ObsolescenceCount);
    }

    [Fact]
    public void A_fixed_route_never_ages_out()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(Route("GB7TST", "M0AAA", isFixed: true));

        for (int i = 0; i < 50; i++) Assert.Equal(0, table.AgeRoutes(3));

        Assert.Single(table.AllRoutes);
        Assert.True(table.AllRoutes.First().IsFixed);
    }

    // --------------------------------------------------- forwarding under loss

    [Fact]
    public async Task A_peer_that_refuses_twice_still_loses_nothing_and_catches_up_in_order()
    {
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), "GB7TST");
        await store.LoadAsync();

        for (int i = 1; i <= 3; i++)
        {
            await store.StoreAsync(new BbsMessage
            {
                From = "M0AAA",
                To = [Peer],
                Subject = $"note {i}",
                Body = "body",
            });
        }

        var forward = ForwardStateStore.Load(Path.Combine(_dir, "forward-state.json"));
        var policy = new ForwardPolicy(IntervalMinutes: 15, WindowStartHour: 0, WindowEndHour: 0);

        Assert.Equal(3, store.PendingForwardFor(Peer).Count);

        // First try: allowed, then it fails. Nothing leaves the queue.
        Assert.True(ForwardDecisions.For(forward.For(Peer), policy, hasMail: true, sessionOpen: false, Now).Allowed);
        forward.RecordFailure(Peer, Now, "no circuit");

        Assert.Equal(3, store.PendingForwardFor(Peer).Count);
        Assert.All(store.All, message => Assert.Empty(message.ForwardedTo));

        // One minute later the peer is still backing off, and the reason says
        // so rather than being silent about it.
        var backingOff = ForwardDecisions.For(
            forward.For(Peer), policy, hasMail: true, sessionOpen: false, Now.AddMinutes(1));
        Assert.False(backingOff.Allowed);
        Assert.Contains("Backing off", backingOff.Reason);

        // After the wait a second try is allowed, and it fails too.
        var due = Now.AddMinutes(2);
        Assert.True(ForwardDecisions.For(forward.For(Peer), policy, true, false, due).Allowed);
        forward.RecordFailure(Peer, due, "no circuit");
        Assert.Equal(3, store.PendingForwardFor(Peer).Count);

        // The third try gets through. The queue is taken in order, each message
        // marked for this peer exactly once, and then the peer is recorded well.
        int[] order = store.PendingForwardFor(Peer).Select(m => m.Number).ToArray();
        Assert.Equal(3, order.Length);
        Assert.Equal(order.OrderBy(n => n), order);

        foreach (int number in order) Assert.True(await store.MarkForwardedAsync(number, Peer));
        forward.RecordSuccess(Peer, Now.AddMinutes(6));

        Assert.Empty(store.PendingForwardFor(Peer));
        Assert.All(store.All, message => Assert.Single(message.ForwardedTo));
        Assert.Equal(order.Distinct().Count(), order.Length);
        Assert.Equal(0, forward.For(Peer).Failures);

        // A settled peer is due again on its own interval, not at once.
        var fresh = ForwardDecisions.For(forward.For(Peer), policy, false, false, Now.AddMinutes(7));
        Assert.False(fresh.Allowed);
        Assert.Equal(ForwardDecisions.NoMailReason, fresh.Reason);
    }

    [Fact]
    public void A_peer_at_the_retry_limit_is_stuck_and_says_why()
    {
        var forward = ForwardStateStore.Load(Path.Combine(_dir, "forward-state.json"));
        var policy = new ForwardPolicy(IntervalMinutes: 15, RetryLimit: 3);
        var time = Now;

        for (int i = 0; i < 3; i++)
        {
            Assert.True(ForwardDecisions.For(forward.For(Peer), policy, true, false, time).Allowed);
            forward.RecordFailure(Peer, time, "no circuit");
            time = time.AddMinutes(40);
        }

        var stuck = ForwardDecisions.For(forward.For(Peer), policy, true, false, time);
        Assert.False(stuck.Allowed);
        Assert.True(stuck.Stuck);
        Assert.Contains("retry limit", stuck.Reason);

        // Nothing a clock can do clears it; only Retry does.
        Assert.False(ForwardDecisions.For(forward.For(Peer), policy, true, false, time.AddDays(7)).Allowed);

        forward.Retry(Peer);
        Assert.True(ForwardDecisions.For(forward.For(Peer), policy, true, false, time.AddDays(7)).Allowed);
    }
}
