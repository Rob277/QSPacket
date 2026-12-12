using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// One grouped Attention row stands for the configuration warnings Attention
/// does not carry one by one. It is counted by note id, so a reworded sentence
/// cannot change the number, and it never outranks a fault.
/// </summary>
public sealed class ReviewWarningsTests
{
    private static ConfigNote Note(string id, NoteSeverity severity = NoteSeverity.Warning) =>
        new(id, severity, $"the {id} sentence");

    [Theory]
    [InlineData("telnet-exposed")]
    [InlineData("snmp-exposed")]
    [InlineData("web-status-exposed")]
    [InlineData("rms-telnet-exposed")]
    [InlineData("ardop-exposed")]
    [InlineData("no-model")]
    public void Each_review_warning_makes_the_row(string id)
    {
        ActivityRow? row = ReviewWarnings.Row([Note(id)]);

        Assert.NotNull(row);
        Assert.Equal("1 configuration warning needs review", row!.Text);
        Assert.Equal("warning", row.Severity);
        Assert.Equal("Show warnings", row.ActionLabel);
        Assert.Equal("table:5", row.ActionKey);
    }

    [Fact]
    public void Every_one_of_them_is_counted()
    {
        var notes = ReviewWarnings.Ids.Select(id => Note(id)).ToList();

        Assert.Equal(6, ReviewWarnings.Count(notes));

        ActivityRow row = ReviewWarnings.Row(notes)!;
        Assert.Equal("6 configuration warnings need review", row.Text);
    }

    [Fact]
    public void Other_notes_are_not_counted()
    {
        var notes = new List<ConfigNote>
        {
            Note("licence-db-old", NoteSeverity.Info),
            Note("port-timing-1", NoteSeverity.Info),
            Note("safe-mode", NoteSeverity.Error),
            Note("no-ports"),
        };

        Assert.Equal(0, ReviewWarnings.Count(notes));
        Assert.Null(ReviewWarnings.Row(notes));
    }

    [Fact]
    public void The_count_does_not_read_the_sentence()
    {
        // The wording is not the fact: the id is.
        ActivityRow? row = ReviewWarnings.Row(
            [new ConfigNote("telnet-exposed", NoteSeverity.Warning, "anything at all")]);

        Assert.NotNull(row);
        Assert.Equal("1 configuration warning needs review", row!.Text);
    }
}
