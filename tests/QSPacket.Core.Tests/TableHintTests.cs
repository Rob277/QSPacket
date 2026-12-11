using QSPacket.Core.Bbs;
using QSPacket.Core.Licensing;
using QSPacket.Core.Tables;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The two gaps closed after the table work: a row hint that never starts a
/// lookup, and the one-station view's mail taken from the real store.
/// </summary>
public sealed class TableHintTests
{
    // ---------------------------------------------------------------- licence

    [Fact]
    public void AnUnknownCallIsNotLookedUp()
    {
        var db = new LicenseDatabase();

        Assert.False(db.TryGetCached("W9ZZZ", out var record));
        Assert.Null(record);
    }

    [Fact]
    public void AStoredCallComesBackWithoutALookup()
    {
        var db = new LicenseDatabase();
        db.Add(new LicenseRecord { Callsign = "W1ABC", Class = LicenseClass.Extra });

        Assert.True(db.TryGetCached("W1ABC", out var record));
        Assert.Equal("W1ABC", record!.Callsign);
        Assert.Equal(LicenseClass.Extra, record.Class);
    }

    [Fact]
    public void AnSsidFindsTheLicensee()
    {
        var db = new LicenseDatabase();
        db.Add(new LicenseRecord { Callsign = "W1ABC", Class = LicenseClass.General });

        Assert.True(db.TryGetCached("w1abc-7", out var record));
        Assert.Equal("W1ABC", record!.Callsign);
    }

    /// <summary>
    /// The word the strip and the console print: the class, with no call and no
    /// sentence, and nothing at all when the cache has no record.
    /// </summary>
    [Fact]
    public void TheLicenceWordIsTheClassAndNothingElse()
    {
        Assert.Equal("", LicenseTooltip.Word(null));
        Assert.Equal("General", LicenseTooltip.Word(
            new LicenseRecord { Callsign = "W1ABC", Class = LicenseClass.General }));
        Assert.Equal("Amateur Extra", LicenseTooltip.Word(
            new LicenseRecord { Callsign = "W1ABC", Class = LicenseClass.Extra }));
    }

    [Fact]
    public void ASysopOverrideIsSeen()
    {
        var options = new LicenseDatabaseOptions();
        options.Overrides["W9XYZ"] = new LicenseRecord
        {
            Callsign = "W9XYZ",
            Class = LicenseClass.Technician,
        };

        var db = new LicenseDatabase(options);

        Assert.True(db.TryGetCached("W9XYZ", out var record));
        Assert.Equal(LicenseClass.Technician, record!.Class);
    }

    [Fact]
    public void AnEmptyCallIsNotLookedUp()
    {
        var db = new LicenseDatabase();

        Assert.False(db.TryGetCached(" ", out var record));
        Assert.Null(record);
    }

    [Theory]
    [InlineData(true, "W1ABC: Amateur Extra")]
    [InlineData(false, "Not looked up")]
    public void TheHintReadsAsWords(bool known, string expected)
    {
        var record = known
            ? new LicenseRecord { Callsign = "W1ABC", Class = LicenseClass.Extra }
            : null;

        Assert.Equal(expected, LicenseTooltip.From(record));
    }

    // ------------------------------------------------------------------- mail

    private static BbsMessage Message(
        int number, string from, string to, string subject, int minutesAgo = 0,
        string? cc = null, string? readBy = null)
    {
        var message = new BbsMessage
        {
            Number = number,
            From = from,
            Subject = subject,
            StoredAt = DateTimeOffset.UtcNow.AddMinutes(-minutesAgo),
        };

        message.To.Add(to);
        if (cc is not null) message.Cc.Add(cc);
        if (readBy is not null) message.ReadBy.Add(readBy);

        return message;
    }

    [Fact]
    public void MailToAndFromTheCallIsFound()
    {
        var lines = MailboxLines.ForCall(
        [
            Message(1, "W1ABC", "W2DEF", "To them"),
            Message(2, "W2DEF", "W1ABC", "To us"),
            Message(3, "W3GHI", "W4JKL", "Not ours"),
        ], "W1ABC");

        Assert.Equal(2, lines.Count);
        Assert.Contains(lines, l => l.Contains("To them"));
        Assert.Contains(lines, l => l.Contains("To us"));
        Assert.DoesNotContain(lines, l => l.Contains("Not ours"));
    }

    [Fact]
    public void ANoteFromBeforeMidnightSortsByStoredTime()
    {
        // Newest first by the store's own time, which carries the date.
        var lines = MailboxLines.ForCall(
        [
            Message(1, "W1ABC", "W2DEF", "Older", minutesAgo: 30),
            Message(2, "W2DEF", "W1ABC", "Newer", minutesAgo: 1),
        ], "W1ABC");

        Assert.Contains("Newer", lines[0]);
        Assert.Contains("Older", lines[1]);
    }

    [Fact]
    public void ACopyRecipientCounts()
    {
        var lines = MailboxLines.ForCall(
            [Message(1, "W2DEF", "W3GHI", "Copied", cc: "W1ABC")], "W1ABC-7");

        Assert.Single(lines);
    }

    [Fact]
    public void AnotherStationsMailLeavesNothing()
    {
        var lines = MailboxLines.ForCall(
            [Message(1, "W2DEF", "W3GHI", "Not ours")], "W1ABC");

        Assert.Empty(lines);
    }

    [Fact]
    public void ReadingTheMailMarksNothingRead()
    {
        var message = Message(1, "W2DEF", "W1ABC", "Untouched");

        MailboxLines.ForCall([message], "W1ABC");

        Assert.Empty(message.ReadBy);
    }

    [Fact]
    public void ALongListSaysHowManyAreLeft()
    {
        var messages = Enumerable.Range(1, MailboxLines.MaxLines + 5)
            .Select(i => Message(i, "W2DEF", "W1ABC", $"Message {i}"))
            .ToList();

        var lines = MailboxLines.ForCall(messages, "W1ABC");

        Assert.Equal(MailboxLines.MaxLines + 1, lines.Count);
        Assert.Equal("and 5 more in the mailbox.", lines[^1]);
    }
}
