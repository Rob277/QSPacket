using Packet.Fbb;
using QSPacket.App.ViewModels;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The mailbox window: read what the board holds, kill a message, and write a
/// new one, without knowing the command line. It edits the same store the BBS
/// command uses, so nothing here is a second mailbox.
/// </summary>
public class BbsWindowTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-bbswin-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<BbsStore> StoreAsync()
    {
        Directory.CreateDirectory(_dir);

        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), "GB7TST-1");
        await store.LoadAsync();

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Private, From = "W1ABC", To = ["W1XYZ"],
            Subject = "Hello", Body = "First line\rSecond line",
        });

        await store.StoreAsync(new BbsMessage
        {
            Type = B2MessageType.Bulletin, From = "W1ABC", To = ["GENERAL"],
            Subject = "News", Body = "All good",
        });

        return store;
    }

    [Fact]
    public async Task TheWindowListsNewestFirstAndReadsTheOpenMessage()
    {
        var store = await StoreAsync();
        var window = new BbsWindowViewModel(store, "gb7tst-1");

        Assert.Equal("GB7TST-1", window.BoardCall);
        Assert.Equal(2, window.Messages.Count);

        // Newest first: the bulletin was stored second.
        Assert.Equal(2, window.Messages[0].Number);
        Assert.Equal("News", window.Messages[0].Subject);
        Assert.Equal("W1ABC", window.Messages[0].From);

        // The open message's body is shown with the line endings the screen uses.
        window.SelectedMessage = window.Messages[1];
        Assert.Equal("First line\nSecond line", window.Body);

        Assert.Contains("2 message(s)", window.Status);
    }

    [Fact]
    public async Task KillingTheOpenMessageRemovesItFromTheListAndTheStore()
    {
        var store = await StoreAsync();
        var window = new BbsWindowViewModel(store, "GB7TST-1")
        {
            ConfirmAsync = _ => Task.FromResult(true),
        };

        await window.KillSelectedAsync();

        Assert.Single(window.Messages);
        Assert.Null(store.Find(2) is { Killed: false } ? "still there" : null);
        Assert.True(store.Find(2)!.Killed);
    }

    [Fact]
    public async Task KillingIsRefusedWhenTheAnswerIsNo()
    {
        var store = await StoreAsync();
        var window = new BbsWindowViewModel(store, "GB7TST-1")
        {
            ConfirmAsync = _ => Task.FromResult(false),
        };

        await window.KillSelectedAsync();

        Assert.Equal(2, window.Messages.Count);
        Assert.False(store.Find(2)!.Killed);
        Assert.Contains("Nothing was killed", window.Status);
    }

    [Fact]
    public async Task KillingIsRefusedWhenTheWindowCannotAsk()
    {
        var store = await StoreAsync();
        var window = new BbsWindowViewModel(store, "GB7TST-1");

        await window.KillSelectedAsync();

        Assert.Equal(2, window.Messages.Count);
        Assert.False(store.Find(2)!.Killed);
    }

    [Fact]
    public async Task AWrittenMessageIsStoredAsTheBoardAndHeldForForwarding()
    {
        var store = await StoreAsync();
        var window = new BbsWindowViewModel(store, "GB7TST-1");

        window.StartCompose();
        window.ComposeTo = " gb7xyz ";
        window.ComposeSubject = "Test";
        window.ComposeBody = "Line one\nLine two";

        await window.SendAsync();

        Assert.False(window.IsComposing);
        Assert.Equal("", window.ComposeTo);

        BbsMessage? stored = store.Find(3);

        Assert.NotNull(stored);
        Assert.Equal("GB7TST-1", stored!.From);
        Assert.Equal(["GB7XYZ"], stored.To);
        Assert.Equal(B2MessageType.Private, stored.Type);

        // The store speaks FBB, which ends every line with CR.
        Assert.Equal("Line one\rLine two", stored.Body);

        Assert.Contains("Message 3 to GB7XYZ", window.Status);
        Assert.Contains(window.Messages, row => row.Number == 3);
    }

    [Fact]
    public async Task AMessageWithNoCallsignIsRefused()
    {
        var store = await StoreAsync();
        var window = new BbsWindowViewModel(store, "GB7TST-1");

        window.StartCompose();
        window.ComposeSubject = "Nobody";

        await window.SendAsync();

        Assert.Contains("callsign is needed", window.Status);
        Assert.True(window.IsComposing);
        Assert.Equal(2, store.Count);
    }
}
