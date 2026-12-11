using QSPacket.Core.Node;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

public class SessionStripTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static UserSession User(string call, int minutesAgo, string mode = "BBS", int port = 1) => new()
    {
        Call = call,
        Port = port,
        Mode = mode,
        ConnectedAt = Now.AddMinutes(-minutesAgo),
    };

    [Fact]
    public void RowsAreOldestFirstSoundsStable()
    {
        var lines = SessionStrip.Build(
            [User("N0BBB", 2), User("N0AAA", 10)], _ => "VHF", Now);

        Assert.Equal(["N0AAA", "N0BBB"], lines.Select(l => l.Call));
    }

    [Fact]
    public void ARowNamesTheCallTheApplicationThePortAndTheAge()
    {
        var lines = SessionStrip.Build([User("N0AAA", 3)], _ => "VHF", Now);

        var line = Assert.Single(lines);
        Assert.Equal("N0AAA", line.Call);
        Assert.Equal("BBS", line.Application);
        Assert.Equal("VHF", line.PortId);
        Assert.Equal("3m 00s", line.Duration);
        Assert.Contains("N0AAA · BBS · VHF · 3m 00s", line.Text);
    }

    /// <summary>
    /// The class word sits in brackets after the call, and only when there is
    /// one: a session for a call the cache does not hold must not gain the word
    /// "Unknown".
    /// </summary>
    [Fact]
    public void ALicenceWordFollowsTheCallOnlyWhenThereIsOne()
    {
        var known = Assert.Single(SessionStrip.Build([User("N0AAA", 3)], _ => "VHF", Now))
            with { Licence = "General" };

        Assert.Equal("N0AAA (General) · BBS · VHF · 3m 00s", known.Text);

        var unknown = Assert.Single(SessionStrip.Build([User("N0BBB", 3)], _ => "VHF", Now));

        Assert.Equal("", unknown.Licence);
        Assert.Equal("N0BBB · BBS · VHF · 3m 00s", unknown.Text);
    }

    [Fact]
    public void ThePortIdOnTheSessionWinsOverTheLookup()
    {
        var user = User("N0AAA", 1);
        user.PortId = "UHF";

        var line = Assert.Single(SessionStrip.Build([user], _ => "VHF", Now));

        Assert.Equal("UHF", line.PortId);
    }

    [Fact]
    public void ASysopSessionSaysSo()
    {
        var user = User("N0AAA", 1);
        user.Role = UserRole.Sysop;

        Assert.True(Assert.Single(SessionStrip.Build([user], _ => "VHF", Now)).IsSysop);
        Assert.False(Assert.Single(SessionStrip.Build([User("N0BBB", 1)], _ => "VHF", Now)).IsSysop);
    }

    [Theory]
    [InlineData(0, "0s")]
    [InlineData(45, "45s")]
    [InlineData(64, "1m 04s")]
    [InlineData(3725, "1h 02m")]
    [InlineData(190000, "2d 4h")]
    public void ADurationReadsTheWayAPersonSaysIt(int seconds, string expected)
    {
        Assert.Equal(expected, SessionStrip.Duration(TimeSpan.FromSeconds(seconds)));
    }

    [Fact]
    public void AClockThatWentBackwardsDoesNotProduceANegativeAge()
    {
        var user = User("N0AAA", 0);
        user.ConnectedAt = Now.AddMinutes(5);

        Assert.Equal("0s", Assert.Single(SessionStrip.Build([user], _ => "VHF", Now)).Duration);
    }

    [Fact]
    public void NoSessionsReadsAsASentence()
    {
        var lines = SessionStrip.Build([], _ => "VHF", Now);

        Assert.Empty(lines);
        Assert.Equal(SessionStrip.NoStations, SessionStrip.Text(lines));
        Assert.Equal("No sessions.", SessionStrip.Summary(0));
        Assert.Equal("2 stations connected.", SessionStrip.Summary(2));
    }
}
