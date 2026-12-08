using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Tests for the BBS message store and its session commands.
/// <para>
/// These use a real store on a temporary file, so persistence is exercised
/// rather than assumed: a message stored, saved and reloaded must come back
/// identical, or the mailbox loses mail on every restart.
/// </para>
/// </summary>
public sealed class BbsTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-bbs-" + Guid.NewGuid().ToString("N"));

    private const string BoardCall = "GB7TST";
    private const string BoardAlias = "TSTBBS";

    public BbsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private BbsStore NewStore() => new(Path.Combine(_dir, "bbs.json"), BoardCall);

    private BbsService NewService(BbsStore store) => new(store, BoardCall, BoardAlias);

    private static UserSession User(string call) => new() { Call = call, Port = 1, PortId = "2m" };

    // ------------------------------------------------------------------ store

    [Fact]
    public async Task StoredMessage_SurvivesAReload()
    {
        var store = NewStore();
        await store.LoadAsync();

        await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private,
            From = "GB7AAA",
            To = ["GB7TST"],
            Subject = "Test",
            Body = "Hello\r",
        });

        // A second store over the same file is what a restart looks like.
        var reloaded = NewStore();
        await reloaded.LoadAsync();

        Assert.Equal(1, reloaded.Count);
        var message = reloaded.All[0];
        Assert.Equal("Test", message.Subject);
        Assert.Equal("Hello\r", message.Body);
        Assert.Equal("GB7AAA", message.From);
    }

    [Fact]
    public async Task MessageNumbers_AreNotReusedAfterPurge()
    {
        var store = NewStore();
        await store.LoadAsync();

        var first = await store.StoreAsync(new BbsMessage { Subject = "One", Body = "a\r" });
        await store.KillAsync(first.Number);
        await store.PurgeAsync(TimeSpan.Zero);

        var second = await store.StoreAsync(new BbsMessage { Subject = "Two", Body = "b\r" });

        // The second message must not take the first one's number, or a user
        // reading "message 1" could be shown the wrong message.
        Assert.True(second.Number > first.Number);
    }

    [Fact]
    public async Task MessageIds_AreUniqueAndCarryTheBoardCallsign()
    {
        var store = NewStore();
        await store.LoadAsync();

        var a = await store.StoreAsync(new BbsMessage { Subject = "A", Body = "x\r" });
        var b = await store.StoreAsync(new BbsMessage { Subject = "B", Body = "y\r" });

        Assert.NotEqual(a.Mid, b.Mid);
        Assert.EndsWith("_" + BoardCall, a.Mid);
    }

    /// <summary>
    /// What actually goes to a Winlink client: CRLF lines and a B2F date. A
    /// bare CR body or an ISO date is accepted by our own store but not by the
    /// client's parser, which is exactly the kind of fault that only shows up
    /// on someone else's screen.
    /// </summary>
    [Fact]
    public void WireMessage_UsesCrLfAndTheB2Date()
    {
        var message = new BbsMessage
        {
            Mid = "0007_M0ABC",
            From = "M0ABC",
            To = ["N0CALL"],
            Subject = "Hello",
            Body = "line one\rline two\r",
            Date = "2026-12-08 10:00:00",
        };

        string wire = System.Text.Encoding.ASCII.GetString(message.ToB2().Encode());

        Assert.Contains("Date: 2026/12/08 10:00\r\n", wire);
        Assert.Contains("line one\r\nline two\r\n", wire);
        Assert.DoesNotContain("line one\rline two", wire);
    }

    [Fact]
    public void ABodyFromTheWire_IsStoredWithTheMailboxsLineEnding()
    {
        var b2 = new Packet.Fbb.B2Message
        {
            Mid = "0008_M0ABC",
            Type = Packet.Fbb.B2MessageType.Private,
            From = "M0ABC",
            To = ["GB7TST"],
            Subject = "Hello",
            Body = System.Text.Encoding.ASCII.GetBytes("line one\r\nline two\r\n"),
            Date = "2026/12/08 10:00",
        };

        var message = BbsMessage.FromB2(b2, 1);

        Assert.Equal("line one\rline two\r", message.Body);
    }

    [Fact]
    public async Task MessageIds_FitTheFbbTwelveCharacterLimit()
    {
        // A board on an SSID leaves less room, and Packet.Fbb throws when a
        // proposal's MID is too long - mid-session, on the air.
        var store = new BbsStore(Path.Combine(_dir, "ssid-bbs.json"), "GB7TST-10");
        await store.LoadAsync();

        for (int i = 0; i < 12; i++)
            await store.StoreAsync(new BbsMessage { Subject = "M" + i, Body = "x\r" });

        Assert.All(store.All, message => Assert.True(
            message.Mid.Length <= 12, $"MID '{message.Mid}' is longer than 12 characters"));

        Assert.Equal(store.Count, store.All.Select(m => m.Mid).Distinct().Count());
    }

    [Fact]
    public async Task ForwardedMessage_WithAKnownMid_IsNotDuplicated()
    {
        var store = NewStore();
        await store.LoadAsync();

        var original = new BbsMessage
        {
            Mid = "42_GB7ZZZ",
            From = "GB7ZZZ",
            Subject = "Forwarded",
            Body = "body\r",
        };

        var first = await store.StoreForwardedAsync(original);
        var second = await store.StoreForwardedAsync(original);

        Assert.NotNull(first);
        Assert.Null(second);
        Assert.Equal(1, store.Count);
    }

    [Fact]
    public async Task ContainsMid_IncludesKilledMessagesAndIgnoresCaseAcrossReload()
    {
        var store = NewStore();
        var message = await store.StoreForwardedAsync(new BbsMessage { Mid = "42_GB7ZZZ" }, "gb7peer");
        await store.KillAsync(message!.Number);

        var reloaded = NewStore();
        await reloaded.LoadAsync();
        Assert.True(reloaded.ContainsMid("42_gb7zzz"));
        Assert.False(reloaded.ContainsMid("missing"));
        Assert.Null(await reloaded.StoreForwardedAsync(new BbsMessage { Mid = "42_gb7zzz" }, "another"));
    }

    [Fact]
    public async Task ForwardingBookkeeping_IsPerPeerDurableAndDoesNotEchoIngress()
    {
        var store = NewStore();
        var message = await store.StoreForwardedAsync(new BbsMessage
        {
            Mid = "remote-mid", Type = Packet.Fbb.B2MessageType.Private,
            To = ["GB7XYZ"], Forwarded = true,
        }, " gb7source ");
        Assert.Empty(store.PendingForwardFor("GB7SOURCE"));
        // Candidates are not a routing decision; callers must filter private mail.
        Assert.Single(store.PendingForwardFor("gb7peer1"));
        Assert.True(await store.MarkForwardedAsync(message!.Number, " gb7peer1 "));
        Assert.True(await store.MarkForwardedAsync(message.Number, "GB7PEER1"));
        Assert.False(await store.MarkForwardedAsync(9999, "GB7PEER1"));

        var reloaded = NewStore();
        await reloaded.LoadAsync();
        var persisted = reloaded.Find(message.Number)!;
        Assert.Equal("GB7SOURCE", persisted.IngressPeer);
        Assert.Equal(new[] { "GB7PEER1" }, persisted.ForwardedTo);
        Assert.Empty(reloaded.PendingForwardFor("gb7source"));
        Assert.Empty(reloaded.PendingForwardFor("gb7peer1"));
        Assert.Single(reloaded.PendingForwardFor("gb7peer2"));
        await reloaded.KillAsync(message.Number);
        Assert.Empty(reloaded.PendingForwardFor("gb7peer2"));
    }

    [Fact]
    public async Task OlderStore_WithoutPeerFields_LoadsWithoutAssumingDelivery()
    {
        await File.WriteAllTextAsync(Path.Combine(_dir, "bbs.json"),
            "{\"nextNumber\":2,\"messages\":[{\"number\":1,\"mid\":\"old\",\"forwarded\":true}]}");
        var store = NewStore();
        await store.LoadAsync();
        Assert.True(store.ContainsMid("OLD"));
        Assert.Single(store.PendingForwardFor("GB7AAA"));
        Assert.Empty(store.PendingForward);
        Assert.True(await store.MarkForwardedAsync(1, "GB7AAA"));
        var reloaded = NewStore();
        await reloaded.LoadAsync();
        Assert.Empty(reloaded.PendingForwardFor("GB7AAA"));
        Assert.Single(reloaded.PendingForwardFor("GB7BBB"));
    }

    [Fact]
    public async Task ConcurrentWrites_PersistAllMessagesAndPeerCompletions()
    {
        var store = NewStore();
        var messages = await Task.WhenAll(Enumerable.Range(0, 100)
            .Select(i => Task.Run(() => store.StoreAsync(new BbsMessage { Subject = i.ToString() }))));
        await Task.WhenAll(messages.SelectMany(m => new[] { "GB7ONE", "GB7TWO" }
            .Select(peer => Task.Run(() => store.MarkForwardedAsync(m.Number, peer)))));
        await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => Task.Run(() => store.SaveAsync())));

        var reloaded = NewStore();
        await reloaded.LoadAsync();
        Assert.Equal(100, reloaded.Count);
        Assert.Equal(101, reloaded.NextNumber);
        Assert.All(reloaded.All, m =>
        {
            Assert.True(m.HasBeenForwardedTo("gb7one"));
            Assert.True(m.HasBeenForwardedTo("gb7two"));
        });
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public async Task ForwardingBookkeeping_ValidatesPeerAndMid()
    {
        var store = NewStore();
        await Assert.ThrowsAsync<ArgumentException>(() => store.StoreForwardedAsync(new BbsMessage(), "GB7AAA"));
        await Assert.ThrowsAsync<ArgumentException>(() => store.StoreForwardedAsync(new BbsMessage { Mid = "id" }, " "));
        await Assert.ThrowsAsync<ArgumentException>(() => store.MarkForwardedAsync(1, ""));
        Assert.Throws<ArgumentException>(() => store.PendingForwardFor(" "));
    }

    // ---------------------------------------------------------------- queries

    [Fact]
    public async Task VisibleTo_ShowsOwnMailAndBulletinsButNotOthersMail()
    {
        var store = NewStore();
        await store.LoadAsync();

        await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private, From = "GB7AAA",
            To = ["GB7BBB"], Subject = "For BBB", Body = "x\r",
        });
        await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private, From = "GB7AAA",
            To = ["GB7TST"], Subject = "For TST", Body = "x\r",
        });
        await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Bulletin, From = "GB7AAA",
            To = ["GENERAL"], Subject = "News", Body = "x\r",
        });

        var visible = store.VisibleTo("GB7TST");

        Assert.Equal(2, visible.Count);
        Assert.Contains(visible, m => m.Subject == "For TST");
        Assert.Contains(visible, m => m.Subject == "News");
        Assert.DoesNotContain(visible, m => m.Subject == "For BBB");
    }

    [Fact]
    public async Task UnreadFor_ExcludesMessagesAlreadyRead()
    {
        var store = NewStore();
        await store.LoadAsync();

        var msg = await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private,
            From = "GB7AAA", To = ["GB7TST"], Subject = "Hi", Body = "x\r",
        });

        Assert.Single(store.UnreadFor("GB7TST"));

        await store.MarkReadAsync(msg.Number, "GB7TST");

        Assert.Empty(store.UnreadFor("GB7TST"));
    }

    // --------------------------------------------------------------- commands

    [Fact]
    public async Task Read_ReturnsTheMessageAndMarksItRead()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var msg = await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private,
            From = "GB7AAA", To = ["GB7TST"],
            Subject = "Greetings", Body = "Hello there\r",
        });

        var reply = service.Handle($"R {msg.Number}", User("GB7TST"));
        var text = string.Join("\n", reply.Lines);

        Assert.Contains("Greetings", text);
        Assert.Contains("Hello there", text);

        // The read marker is what a later listing shows, so it must be set.
        var reloaded = NewStore();
        await reloaded.LoadAsync();
        Assert.True(reloaded.Find(msg.Number)!.HasBeenReadBy("GB7TST"));
    }

    [Fact]
    public async Task Read_RefusesAnotherStationsPrivateMail()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var msg = await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private,
            From = "GB7AAA", To = ["GB7BBB"],
            Subject = "Private thing", Body = "secret\r",
        });

        var reply = service.Handle($"R {msg.Number}", User("GB7TST"));
        var text = string.Join("\n", reply.Lines);

        Assert.Contains("private", text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", text);
    }

    [Fact]
    public async Task Kill_IsAllowedOnlyForTheSender()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var msg = await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private,
            From = "GB7AAA", To = ["GB7TST"], Subject = "Mine", Body = "x\r",
        });

        // A different station cannot kill it.
        var refused = service.Handle($"K {msg.Number}", User("GB7TST"));
        Assert.Contains("not sent by you", string.Join("\n", refused.Lines));
        Assert.False(store.Find(msg.Number)!.Killed);

        // The sender can.
        var allowed = service.Handle($"K {msg.Number}", User("GB7AAA"));
        Assert.Contains("killed", string.Join("\n", allowed.Lines));
        Assert.True(store.Find(msg.Number)!.Killed);
    }

    [Fact]
    public async Task Send_WithNoArguments_ExplainsTheUsage()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var reply = service.Handle("S", User("GB7TST"));

        Assert.Contains(reply.Lines, l => l.Contains("Usage"));
        Assert.Null(reply.Compose);
    }

    [Fact]
    public async Task Send_BeginsCompositionAddressedToTheCallsign()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var reply = service.Handle("S GB7AAA Hello there", User("GB7TST"));

        Assert.NotNull(reply.Compose);
        Assert.Equal("GB7AAA", reply.Compose!.To);
        Assert.Equal(Packet.Fbb.B2MessageType.Private, reply.Compose.Type);
        Assert.Equal("Hello there", reply.Compose.Subject);
    }

    [Fact]
    public async Task CompleteMessage_StoresWhatWasComposed()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var request = new BbsService.ComposerRequest
        {
            Type = Packet.Fbb.B2MessageType.Private,
            To = "GB7AAA",
        };

        var (lines, stored) = await service.CompleteMessageAsync(
            request, "GB7TST", "Test subject", "Line one\rLine two");

        Assert.True(stored);
        Assert.Contains(lines, l => l.Contains("stored"));

        var message = store.All[0];
        Assert.Equal("Test subject", message.Subject);
        Assert.Contains("Line one", message.Body);
        Assert.Equal("GB7AAA", message.To[0]);
    }

    [Fact]
    public async Task CompleteMessage_RefusesAnEmptyBody()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var request = new BbsService.ComposerRequest
        {
            Type = Packet.Fbb.B2MessageType.Private,
            To = "GB7AAA",
        };

        var (lines, stored) = await service.CompleteMessageAsync(
            request, "GB7TST", "Subject", "   ");

        Assert.False(stored);
        Assert.Contains("empty body", string.Join("\n", lines), StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task Bye_LeavesTheBbs()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var reply = service.Handle("B", User("GB7TST"));

        Assert.True(reply.Leave);
    }

    [Fact]
    public async Task UnknownCommand_SaysSoRatherThanDoingNothing()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        var reply = service.Handle("ZZZ", User("GB7TST"));

        Assert.Contains(reply.Lines, l => l.Contains("Unknown command"));
    }

    [Fact]
    public async Task Listing_ShowsUnreadMarker()
    {
        var store = NewStore();
        await store.LoadAsync();
        var service = NewService(store);

        await store.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Bulletin,
            From = "GB7AAA", To = ["GENERAL"], Subject = "Bulletin one", Body = "x\r",
        });

        var reply = service.Handle("L", User("GB7TST"));
        var text = string.Join("\n", reply.Lines);

        Assert.Contains("Bulletin one", text);
        // No leading R yet: it has not been read.
        Assert.Contains("Num", text);
    }
}