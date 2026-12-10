using Packet.Fbb;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.Core.Tests;

public sealed class BbsForwardingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qspacket-forward-" + Guid.NewGuid().ToString("N"));
    public BbsForwardingTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private BbsStore Store(string call) => new(Path.Combine(_dir, call + ".json"), call);

    private static async Task Exchange(BbsForwardingService.BbsForwardSession caller,
        BbsForwardingService.BbsForwardSession answerer)
    {
        var queue = new Queue<(bool ToCaller, byte[] Bytes)>();
        foreach (var bytes in await answerer.StartAsync()) queue.Enqueue((true, bytes));
        foreach (var bytes in await caller.StartAsync()) queue.Enqueue((false, bytes));
        int steps = 0;
        while (queue.TryDequeue(out var item))
        {
            Assert.True(++steps < 1000, "FBB exchange did not converge");
            var target = item.ToCaller ? caller : answerer;
            foreach (var bytes in await target.ReceiveAsync(item.Bytes))
                queue.Enqueue((!item.ToCaller, bytes));
        }
        Assert.True(caller.IsComplete, $"caller: {caller.Phase} {string.Join(", ", caller.Events)}");
        Assert.True(answerer.IsComplete, $"answerer: {answerer.Phase} {string.Join(", ", answerer.Events)}");
    }

    /// <summary>
    /// The question the expiry preview asks, per peer: mail sent to the only
    /// peer is owed to nobody, and mail sent to the first of two is still owed
    /// to the second. The second half is what keeps a fixed count safe.
    /// </summary>
    [Fact]
    public async Task MailIsOwedOnlyUntilEveryPeerHasIt()
    {
        var a = Store("N0AAA");
        var message = await a.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Bulletin, From = "N0AAA", To = ["GENERAL"],
            Subject = "News", Body = "Hello\r",
        });

        var onePeer = new BbsForwardingService(a, "N0AAA", neighbours: () => ["N0BBB"]);
        var twoPeers = new BbsForwardingService(a, "N0AAA", neighbours: () => ["N0BBB", "N0CCC"]);

        Assert.True(onePeer.IsOwedToAnyPeer(message));

        await a.MarkForwardedAsync(message.Number, "N0BBB");

        Assert.False(onePeer.IsOwedToAnyPeer(message));
        Assert.True(twoPeers.IsOwedToAnyPeer(message));
    }

    /// <summary>
    /// With no peer configured there is nothing to compare against, so the old
    /// answer stands and the mail is spared rather than quietly expirable.
    /// </summary>
    [Fact]
    public async Task WithNoPeersAMessageIsStillSpared()
    {
        var a = Store("N0AAA");
        var message = await a.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Bulletin, From = "N0AAA", To = ["GENERAL"],
            Subject = "News", Body = "Hello\r",
        });

        Assert.True(new BbsForwardingService(a, "N0AAA", neighbours: () => []).IsOwedToAnyPeer(message));
    }

    [Fact]
    public async Task Bulletin_TransfersAndSurvivesReloadWithoutEcho()
    {
        var a = Store("N0AAA");
        var b = Store("N0BBB");
        var original = await a.StoreAsync(new BbsMessage { Type = B2MessageType.Bulletin, From = "N0AAA", To = ["GENERAL"], Subject = "News", Body = "Hello BBS\r" });
        var sa = new BbsForwardingService(a, "N0AAA");
        var sb = new BbsForwardingService(b, "N0BBB");
        await Exchange(sa.Begin("N0BBB", FbbRole.Caller), sb.Begin("N0AAA", FbbRole.Answerer));
        var reload = Store("N0BBB");
        await reload.LoadAsync();
        var copy = Assert.Single(reload.All);
        Assert.Equal(original.Mid, copy.Mid);
        Assert.Equal(original.Body, copy.Body);
        Assert.Equal(original.Subject, copy.Subject);
        Assert.Empty(reload.PendingForwardFor("N0AAA"));
    }

    [Fact]
    public async Task PersonalMail_IsNotOfferedWithoutExplicitRoute()
    {
        var a = Store("N0AAA");
        var b = Store("N0BBB");
        await a.StoreAsync(new BbsMessage { From = "N0AAA", To = ["N0XYZ"], Subject = "Private", Body = "secret\r" });
        await Exchange(new BbsForwardingService(a, "N0AAA").Begin("N0BBB", FbbRole.Caller),
            new BbsForwardingService(b, "N0BBB").Begin("N0AAA", FbbRole.Answerer));
        Assert.Empty(b.All);
    }

    [Fact]
    public async Task ExplicitRoute_AllowsPersonalMailToSelectedPeerOnly()
    {
        var a = Store("N0AAA");
        var b = Store("N0BBB");
        await a.StoreAsync(new BbsMessage { From = "N0AAA", To = ["N0XYZ"], Subject = "Private", Body = "secret\r" });
        var sender = new BbsForwardingService(a, "N0AAA", (_, peer) => peer == "N0BBB");
        await Exchange(sender.Begin("N0BBB", FbbRole.Caller),
            new BbsForwardingService(b, "N0BBB").Begin("N0AAA", FbbRole.Answerer));
        Assert.Equal("secret\r", Assert.Single(b.All).Body);
    }
}
