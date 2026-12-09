using Xunit;
using QSPacket.Core.Aprs;

namespace QSPacket.Core.Tests;

/// <summary>
/// APRS positions, read conservatively. A position that is not understood is
/// refused, because a station drawn in the wrong square is worse than a station
/// that is not drawn.
/// </summary>
public class AprsPositionTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static AprsPacket Packet(string payload, string source = "N0CALL")
    {
        Assert.True(AprsPacket.TryParse($"{source}>APRS,WIDE1-1:{payload}", out AprsPacket packet));

        return packet;
    }

    [Fact]
    public void APlainPositionIsRead()
    {
        Assert.True(AprsPosition.TryParse(Packet("!4903.50N/07201.75W-"), Now, out AprsPosition position));

        Assert.Equal("N0CALL", position.Call);
        Assert.Equal(49.0583, position.Latitude, 3);
        Assert.Equal(-72.0292, position.Longitude, 3);
        Assert.Equal(Now, position.At);
    }

    [Fact]
    public void AMessagingStationPositionIsReadTheSameWay()
    {
        Assert.True(AprsPosition.TryParse(Packet("=4903.50N/07201.75W-"), Now, out AprsPosition position));

        Assert.Equal(49.0583, position.Latitude, 3);
    }

    [Fact]
    public void ASouthernAndEasternPositionKeepsItsSigns()
    {
        Assert.True(AprsPosition.TryParse(Packet("!3345.00S/15112.00E-"), Now, out AprsPosition position));

        Assert.True(position.Latitude < 0);
        Assert.True(position.Longitude > 0);
    }

    [Theory]
    [InlineData(":N0CALL   :hello there")]          // a message, not a position
    [InlineData("/092345z4903.50N/07201.75W>")]      // a timestamped position
    [InlineData("`(_fn\"Oj/]\"4x}")]                 // Mic-E, which needs a table
    [InlineData("/5L!!<*e7>7P[")]                    // compressed
    [InlineData("!0000.00N/00000.00E-")]             // the default, not a place
    [InlineData("!9903.50N/07201.75W-")]             // 99 degrees north
    [InlineData("!4960.00N/07201.75W-")]             // 60 minutes
    [InlineData("!")]                                // too short to hold anything
    public void WhatIsNotAPositionIsRefused(string payload)
    {
        Assert.False(AprsPosition.TryParse(Packet(payload), Now, out _));
    }

    [Fact]
    public void TheStoreKeepsTheLatestPositionOfEachStation()
    {
        var store = new AprsPositionStore();

        Assert.True(store.Record(Packet("!4903.50N/07201.75W-"), Now));
        Assert.True(store.Record(Packet("!4904.00N/07202.00W-"), Now.AddMinutes(1)));

        IReadOnlyList<AprsPosition> snapshot = store.Snapshot(Now.AddMinutes(2));

        Assert.Single(snapshot);
        Assert.Equal(49.0667, snapshot[0].Latitude, 3);
    }

    [Fact]
    public void TheStoreRefusesAPacketWithNoPosition()
    {
        var store = new AprsPositionStore();

        Assert.False(store.Record(Packet(":N0CALL   :hello"), Now));
        Assert.Empty(store.Snapshot(Now));
    }

    [Fact]
    public void APositionOlderThanADayIsForgotten()
    {
        var store = new AprsPositionStore();

        store.Record(Packet("!4903.50N/07201.75W-"), Now);

        Assert.Empty(store.Snapshot(Now.AddHours(25)));
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public void TheNewestPositionsComeFirst()
    {
        var store = new AprsPositionStore();

        store.Record(Packet("!4903.50N/07201.75W-", "OLD1"), Now.AddHours(-2));
        store.Record(Packet("!4904.00N/07202.00W-", "NEW1"), Now);

        IReadOnlyList<AprsPosition> snapshot = store.Snapshot(Now);

        Assert.Equal("NEW1", snapshot[0].Call);
        Assert.Equal("OLD1", snapshot[1].Call);
    }

    [Fact]
    public void TheStoreKeepsNoMoreThanItsCapacity()
    {
        var store = new AprsPositionStore { Capacity = 3 };

        for (int i = 0; i < 5; i++)
            store.Record(Packet("!4903.50N/07201.75W-", $"M0ABC{i}"), Now.AddMinutes(i));

        Assert.Equal(3, store.Count);
        Assert.DoesNotContain(store.Snapshot(Now), p => p.Call == "M0ABC0");
    }
}
