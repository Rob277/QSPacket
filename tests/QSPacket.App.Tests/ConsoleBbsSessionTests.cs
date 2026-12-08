using QSPacket.App.Services;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The mailbox at the console. It is the same service stations reach over RF,
/// so these tests drive the same commands a user would type.
/// </summary>
public sealed class ConsoleBbsSessionTests
{
    private static async Task<(ConsoleBbsSession Session, BbsStore Store)> Open()
    {
        string path = Path.Combine(
            Path.GetTempPath(), "qspacket-bbs-" + Guid.NewGuid().ToString("N"), "bbs-messages.json");

        var store = new BbsStore(path, "GB7TST-1");
        await store.LoadAsync();

        var bbs = new BbsService(store, "GB7TST-1", "BBS");
        return (new ConsoleBbsSession(bbs, "GB7TST"), store);
    }

    [Fact]
    public async Task EnteringShowsTheMailboxBanner()
    {
        var (session, _) = await Open();

        var lines = session.Enter();

        Assert.True(session.IsOpen);
        Assert.Contains(lines, line => line.Contains("packet bulletin board"));
    }

    [Fact]
    public async Task AMessageIsWrittenWithTheComposerAndCanBeListedBack()
    {
        var (session, store) = await Open();
        session.Enter();

        await session.LineAsync("S GB7TST-2");
        await session.LineAsync("Console test message");   // subject, being the first line
        await session.LineAsync("Body line one");
        await session.LineAsync("Body line two");
        var stored = await session.LineAsync(".");

        Assert.Contains(stored, line => line.Contains("stored"));
        Assert.Equal(1, store.Count);

        var listing = await session.LineAsync("L");
        Assert.Contains(listing, line => line.Contains("Console test message"));
    }

    [Fact]
    public async Task ASubjectGivenOnTheSendLineIsUsed()
    {
        var (session, store) = await Open();
        session.Enter();

        await session.LineAsync("S GB7TST-2 Greetings");
        await session.LineAsync("Just the body");
        var stored = await session.LineAsync(".");

        Assert.Contains(stored, line => line.Contains("stored"));
        Assert.Equal(1, store.Count);

        var listed = await session.LineAsync("L");
        Assert.Contains(listed, line => line.Contains("Greetings"));
    }

    [Fact]
    public async Task ReadingAMessageBackShowsItsText()
    {
        var (session, _) = await Open();
        session.Enter();

        await session.LineAsync("SB GENERAL Weekly net tonight");
        await session.LineAsync("8pm on GB3XX");
        await session.LineAsync(".");

        var read = await session.LineAsync("R 1");

        Assert.Contains(read, line => line.Contains("8pm on GB3XX"));
    }

    [Fact]
    public async Task LeavingClosesTheMailbox()
    {
        var (session, _) = await Open();
        session.Enter();

        var lines = await session.LineAsync("B");

        Assert.False(session.IsOpen);
        Assert.Contains(lines, line => line.Contains("BBS out"));
    }
}
