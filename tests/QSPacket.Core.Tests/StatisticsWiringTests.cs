using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The two numbers that nothing used to feed: a message left on the shelf and a
/// forwarding run. Both are counted where the event happens, so the statistics
/// file cannot quietly disagree with what the node did.
/// </summary>
public sealed class StatisticsWiringTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-stats-wiring-" + Guid.NewGuid().ToString("N"));

    public StatisticsWiringTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private static DateTimeOffset At(int day = 9, int hour = 12) =>
        new(2026, 12, day, hour, 0, 0, TimeSpan.Zero);

    private StatisticsStore NewStats() => new(Path.Combine(_dir, "stats.json"), 90);

    [Fact]
    public void AForwardOfThreeCountsThreeGood()
    {
        var stats = NewStats();

        StatisticsWiring.ForwardFinished(stats, sent: 3, ok: true, At());

        var day = stats.For(At());
        Assert.Equal(3, day.ForwardsOk);
        Assert.Equal(0, day.ForwardsFailed);
    }

    [Fact]
    public void AFailedForwardCountsOneWhateverWasQueued()
    {
        var stats = NewStats();

        StatisticsWiring.ForwardFinished(stats, sent: 4, ok: false, At());

        var day = stats.For(At());
        Assert.Equal(0, day.ForwardsOk);
        Assert.Equal(1, day.ForwardsFailed);
    }

    [Fact]
    public void NoStoreIsNotAnError()
    {
        StatisticsWiring.ForwardFinished(null, sent: 5, ok: true, At());
    }

    [Fact]
    public async Task AStoredMessageIsCountedAsLeft()
    {
        var stats = NewStats();
        var service = NewService(stats);

        var (lines, stored) = await service.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "GB7TST" },
            from: "W1ABC", subject: "hello", body: "one line", CancellationToken.None);

        Assert.True(stored, string.Join(" / ", lines));
        Assert.Equal(1, stats.For(DateTimeOffset.UtcNow).MessagesLeft);
    }

    [Fact]
    public async Task ARefusedMessageCountsNothing()
    {
        var stats = NewStats();
        var service = NewService(stats);

        // An empty subject is refused before the store, so the day must stay clear.
        var (_, stored) = await service.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "GB7TST" },
            from: "W1ABC", subject: "  ", body: "one line", CancellationToken.None);

        Assert.False(stored);
        Assert.Equal(0, stats.For(DateTimeOffset.UtcNow).MessagesLeft);
    }

    private BbsService NewService(StatisticsStore stats)
    {
        var store = new BbsStore(Path.Combine(_dir, "messages.json"), "W4RSW-1");
        var service = new BbsService(store, "W4RSW-1", "BBS", clock: () => DateTimeOffset.UtcNow)
        {
            Statistics = stats,
        };

        return service;
    }
}
