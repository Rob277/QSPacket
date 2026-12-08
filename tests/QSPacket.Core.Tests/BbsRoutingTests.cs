using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Packet.Fbb;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Mail addressed through another BBS: the AT route it carries, how it reads,
/// and which peer a forward offers it to.
/// </summary>
public sealed class BbsRoutingTests
{
    private static (BbsService Bbs, BbsStore Store) Open(
        BbsUserStore? users = null,
        Func<IReadOnlyList<string>>? peers = null)
    {
        string path = Path.Combine(
            Path.GetTempPath(), "qspacket-bbsroute-" + Guid.NewGuid().ToString("N"), "bbs-messages.json");

        var store = new BbsStore(path, "GB7TST-1");
        store.LoadAsync().GetAwaiter().GetResult();

        return (new BbsService(store, "GB7TST-1", "BBS", users: users, neighbours: peers), store);
    }

    private static UserSession User(string call) => new()
    {
        Call = call,
        Port = 0,
        PortId = "test",
        Mode = "BBS",
    };

    [Fact]
    public async Task AMessageAddressedThroughAnotherBbsKeepsTheRoute()
    {
        var (bbs, store) = Open();

        var reply = bbs.Handle("S M0ABC @ GB7XYZ morning", User("GB7TST"));
        Assert.NotNull(reply.Compose);
        Assert.Equal("GB7XYZ", reply.Compose!.AtBbs);
        Assert.Equal("morning", reply.Compose.Subject);

        await bbs.CompleteMessageAsync(reply.Compose, "GB7TST", "morning", "body");

        var message = Assert.Single(store.VisibleTo("GB7TST"));
        Assert.Equal("GB7XYZ", message.AtBbs);
        Assert.Equal("M0ABC", message.To[0]);
    }

    [Fact]
    public async Task TheProposalCarriesTheMessagesOwnRoute_OrOurBoardCall()
    {
        var (_, store) = Open();

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            AtBbs = "GB7XYZ",
            Subject = "routed",
            Body = "body\r",
        });

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["GB7TST"],
            Subject = "local",
            Body = "body\r",
        });

        var forwarding = new BbsForwardingService(store, "GB7TST-1", (_, _) => true);
        var outbound = forwarding.OutboundFor("GB7XYZ");

        // FBB's FA proposal names the recipient's BBS. A message routed through
        // another board must carry that board, or the peer delivers it locally.
        Assert.Equal("GB7XYZ",
            Assert.Single(outbound, m => m.Title == "routed").AtBbs);

        // Mail for this board names this board, which is where the recipient is.
        Assert.Equal("GB7TST-1",
            Assert.Single(outbound, m => m.Title == "local").AtBbs);
    }

    private static BbsUserStore Users(params (string Call, string HomeBbs)[] homeBoards)
    {
        var users = new BbsUserStore(Path.Combine(
            Path.GetTempPath(), "qspacket-bbsroute-" + Guid.NewGuid().ToString("N"), "bbs-users.json"));

        users.LoadAsync().GetAwaiter().GetResult();

        foreach (var (call, homeBbs) in homeBoards)
        {
            var record = users.Touch(call);
            record.Name = "Operator";
            record.HomeBbs = homeBbs;
        }

        users.Save();
        return users;
    }

    [Fact]
    public async Task MailToAUserWithAHomeBbsIsOfferedToThatBoard()
    {
        var (_, store) = Open();
        var users = Users(("M0ABC", "GB7XYZ"));

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "for rob",
            Body = "body\r",
        });

        var forwarding = new BbsForwardingService(store, "GB7TST-1", (_, _) => true, users);

        // The sender wrote a callsign and nothing else; the board's user record
        // supplies the route, so the message must not linger here.
        Assert.Equal(1, forwarding.QueueLength("GB7XYZ"));
        Assert.Equal(0, forwarding.QueueLength("GB7AAA"));

        var outbound = Assert.Single(forwarding.OutboundFor("GB7XYZ"));
        Assert.Equal("for rob", outbound.Title);
        Assert.Equal("GB7XYZ", outbound.AtBbs);
    }

    [Fact]
    public async Task AHomeBbsNamingThisBoardLeavesTheMailHere()
    {
        var (_, store) = Open();
        // The board is GB7TST-1; the user recorded the base call, which is the
        // same mailbox to anyone typing it.
        var users = Users(("M0ABC", "GB7TST"));

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "local by home bbs",
            Body = "body\r",
        });

        // Local mail is governed by the ordinary policy, not by the home BBS:
        // with no peer asking for personal mail it waits here for collection.
        var forwarding = new BbsForwardingService(store, "GB7TST-1", (_, _) => false, users);

        Assert.Equal(0, forwarding.QueueLength("GB7XYZ"));
        Assert.Equal(0, forwarding.QueueLength("GB7AAA"));
    }

    [Fact]
    public async Task AnExplicitRouteBeatsTheHomeBbs()
    {
        var (_, store) = Open();
        var users = Users(("M0ABC", "GB7XYZ"));

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            AtBbs = "GB7AAA",
            Subject = "via aaa",
            Body = "body\r",
        });

        var forwarding = new BbsForwardingService(store, "GB7TST-1", (_, _) => true, users);

        // The sender named a board: that is where it goes, whatever the user's
        // record says today.
        Assert.Equal(1, forwarding.QueueLength("GB7AAA"));
        Assert.Equal(0, forwarding.QueueLength("GB7XYZ"));
    }

    [Fact]
    public async Task AHomeBbsOnADifferentSsidReachesTheConfiguredPeer()
    {
        var (_, store) = Open();
        var users = Users(("M0ABC", "GB7XYZ-1"));

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "ssid differs",
            Body = "body\r",
        });

        var forwarding = new BbsForwardingService(
            store, "GB7TST-1", (_, _) => true, users, () => ["GB7XYZ"]);

        // The user wrote GB7XYZ-1; the neighbour is GB7XYZ. One neighbour on
        // that base call means that is unambiguously the board to use.
        Assert.Equal(1, forwarding.QueueLength("GB7XYZ"));
        Assert.Equal("GB7XYZ", Assert.Single(forwarding.OutboundFor("GB7XYZ")).AtBbs);
    }

    [Fact]
    public async Task TwoNeighboursOnTheSameBaseCallAreNotGuessedBetween()
    {
        var (_, store) = Open();
        var users = Users(("M0ABC", "GB7XYZ-3"));

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "ambiguous",
            Body = "body\r",
        });

        var forwarding = new BbsForwardingService(
            store, "GB7TST-1", (_, _) => true, users, () => ["GB7XYZ-1", "GB7XYZ-2"]);

        // Two boards share the base call: sending to either would be a guess.
        Assert.Equal(0, forwarding.QueueLength("GB7XYZ-1"));
        Assert.Equal(0, forwarding.QueueLength("GB7XYZ-2"));
    }

    [Fact]
    public async Task AListingShowsTheMatchedPeer_NotTheSsidTheUserWrote()
    {
        var users = Users(("M0ABC", "GB7XYZ-1"));
        var (bbs, store) = Open(users, () => ["GB7XYZ"]);

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "ssid differs",
            Body = "body\r",
        });

        var listing = bbs.Handle("L", User("GB7TST"));

        Assert.Contains(listing.Lines, line => line.Contains("M0ABC@GB7XYZ "));
        Assert.DoesNotContain(listing.Lines, line => line.Contains("M0ABC@GB7XYZ-1"));
    }

    [Fact]
    public async Task LocalMailIsNotRenamedByANeighbourOnTheSameBaseCall()
    {
        var (_, store) = Open();
        var users = Users(("M0ABC", "GB7TST-1"));

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "local",
            Body = "body\r",
        });

        // A neighbour configured with the bare node call shares this board's
        // base call. Mail already here must not be given its call.
        var forwarding = new BbsForwardingService(
            store, "GB7TST-1", (_, _) => true, users, () => ["GB7TST"]);

        var outbound = Assert.Single(forwarding.OutboundFor("GB7TST"));

        Assert.Equal("GB7TST-1", outbound.AtBbs);
    }

    [Fact]
    public async Task AnExplicitRouteOnADifferentSsidShowsTheMatchedPeer()
    {
        var (bbs, store) = Open(peers: () => ["GB7XYZ"]);

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            AtBbs = "GB7XYZ-1",
            Subject = "explicit ssid",
            Body = "body\r",
        });

        var listing = bbs.Handle("L", User("GB7TST"));
        Assert.Contains(listing.Lines, line => line.Contains("M0ABC@GB7XYZ"));
        Assert.DoesNotContain(listing.Lines, line => line.Contains("GB7XYZ-1"));

        var read = bbs.Handle("R 1", User("GB7TST"));
        Assert.Contains(read.Lines, line => line.Contains("@ GB7XYZ"));

        // Shown as the peer it travels on; still stored as the sender wrote it.
        Assert.Equal("GB7XYZ-1", Assert.Single(store.VisibleTo("GB7TST")).AtBbs);
    }

    [Fact]
    public async Task AHomeRoutedMessageShowsTheBoardItTravelsThrough_WithoutChangingItsAddress()
    {
        var users = Users(("M0ABC", "GB7XYZ"));
        var (bbs, store) = Open(users);

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "for rob",
            Body = "body\r",
        });

        var listing = bbs.Handle("L", User("GB7TST"));
        Assert.Contains(listing.Lines, line => line.Contains("M0ABC@GB7XYZ"));

        var read = bbs.Handle("R 1", User("GB7TST"));
        Assert.Contains(read.Lines, line => line.Contains("@ GB7XYZ"));

        // Shown, not stored: the message is still addressed to M0ABC alone.
        var message = Assert.Single(store.VisibleTo("GB7TST"));
        Assert.Equal("", message.AtBbs);
        Assert.Equal("M0ABC", message.To[0]);
    }

    [Fact]
    public async Task AMessageForAUserAtThisBoardShowsNoRoute()
    {
        var users = Users(("M0ABC", "GB7TST"));
        var (bbs, store) = Open(users);

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            Subject = "local",
            Body = "body\r",
        });

        var listing = bbs.Handle("L", User("GB7TST"));

        Assert.DoesNotContain(listing.Lines, line => line.Contains("M0ABC@"));
    }

    [Fact]
    public async Task TheRouteIsShownWhenTheMessageIsRead()
    {
        var (bbs, _) = Open();

        var reply = bbs.Handle("S GB7TST @ GB7XYZ hi", User("GB7TST"));
        await bbs.CompleteMessageAsync(reply.Compose!, "GB7TST", "hi", "body");

        var read = bbs.Handle("R 1", User("GB7TST"));

        Assert.Contains(read.Lines, line => line.Contains("@ GB7XYZ"));
    }

    [Fact]
    public async Task TheRouteTravelsInTheFbbAddressee()
    {
        var (bbs, store) = Open();

        var reply = bbs.Handle("S M0ABC @ GB7XYZ hello", User("GB7TST"));
        await bbs.CompleteMessageAsync(reply.Compose!, "GB7TST", "hello", "body");

        var message = Assert.Single(store.VisibleTo("GB7TST"));
        var wire = message.ToB2();

        // CALL@BBS is how FBB carries the hierarchy, so a BPQ board can read it.
        Assert.Equal("M0ABC@GB7XYZ", wire.To[0]);

        var received = BbsMessage.FromB2(wire, 99);
        Assert.Equal("GB7XYZ", received.AtBbs);
        Assert.Equal("M0ABC", received.To[0]);
    }

    [Fact]
    public async Task ReplyingGoesBackToTheSenderWithTheSameRoute()
    {
        var (bbs, _) = Open();

        var send = bbs.Handle("S GB7TST @ GB7XYZ question", User("M0ABC"));
        await bbs.CompleteMessageAsync(send.Compose!, "M0ABC", "question", "body");

        var reply = bbs.Handle("SR 1", User("GB7TST"));

        Assert.NotNull(reply.Compose);
        Assert.Equal("M0ABC", reply.Compose!.To);
        Assert.Equal("GB7XYZ", reply.Compose.AtBbs);
        Assert.StartsWith("RE: ", reply.Compose.Subject);
    }

    [Fact]
    public async Task InfoDescribesTheMailbox()
    {
        var (bbs, _) = Open();

        var reply = bbs.Handle("I", User("M0ABC"));

        Assert.Contains(reply.Lines, line => line.Contains("GB7TST-1"));
        Assert.Contains(reply.Lines, line => line.Contains("held"));
        Assert.Contains(reply.Lines, line => line.Contains("@ <bbs>"));
    }

    [Fact]
    public void HelpListsTheCommandsABpqUserExpects()
    {
        var (bbs, _) = Open();

        var help = string.Join("\n", bbs.Handle("H", User("M0ABC")).Lines);

        foreach (string command in new[] { "SP", "SR", "N ", "I ", "@ <bbs>" })
            Assert.Contains(command, help);
    }

    [Fact]
    public async Task AMessageForAnotherBbsIsQueuedOnlyForThatBbs()
    {
        var (_, store) = Open();

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private,
            From = "GB7TST",
            To = ["M0ABC"],
            AtBbs = "GB7XYZ",
            Subject = "for the other board",
            Body = "body\r",
        });

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Bulletin,
            From = "GB7TST",
            To = ["GENERAL"],
            Subject = "for everyone",
            Body = "body\r",
        });

        var forwarding = new BbsForwardingService(store, "GB7TST-1");

        // The bulletin is offered to any peer; the addressed message only to
        // the board it names, and it waits here until that peer exists.
        Assert.Equal(2, forwarding.QueueLength("GB7XYZ"));
        Assert.Equal(1, forwarding.QueueLength("GB1AAA"));
    }
}
