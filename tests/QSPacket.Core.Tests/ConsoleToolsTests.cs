using QSPacket.Core.ConsoleTools;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The console's rules: finding text, searching the command history, and reading
/// a call sign or a port out of a line. They are here rather than in the window
/// so they can be tested without a screen.
/// </summary>
public class ConsoleToolsTests
{
    // ------------------------------------------------------------ history search

    [Fact]
    public void HistorySearchFindsNewestFirst()
    {
        var history = new List<string> { "PORTS", "STATUS", "NODES", "STATUS" };

        var hits = HistorySearch.Matches(history, "STAT");

        Assert.Equal(["STATUS", "STATUS"], hits);
    }

    [Fact]
    public void HistorySearchIgnoresCase()
    {
        var history = new List<string> { "port 1 on", "help" };

        Assert.Equal(["port 1 on"], HistorySearch.Matches(history, "PORT"));
    }

    [Fact]
    public void HistorySearchSkipsTheSameCommandTwiceInARow()
    {
        var history = new List<string> { "STATUS", "STATUS", "STATUS", "HELP" };

        Assert.Equal(["STATUS"], HistorySearch.Matches(history, "s"));
    }

    [Fact]
    public void HistorySearchMatchesNothingForABlankQuery()
    {
        Assert.Empty(HistorySearch.Matches(["STATUS"], ""));
        Assert.Empty(HistorySearch.Matches(["STATUS"], "   "));
    }

    [Fact]
    public void HistorySearchStopsAtTheLimit()
    {
        var history = Enumerable.Range(1, 30).Select(i => $"STATUS {i}").ToList();

        Assert.Equal(5, HistorySearch.Matches(history, "STATUS", max: 5).Count);
    }

    // -------------------------------------------------------------------- find

    [Fact]
    public void FindCountsMatchesAndWrapsInBothDirections()
    {
        var lines = new[] { "one apple", "two", "three apple", "four apple" };

        var first = ConsoleFind.Search(lines, "apple", 0);
        Assert.Equal(3, first.Count);
        Assert.Equal(0, first.Index);
        Assert.Equal(0, first.LineIndex);

        var wrapped = ConsoleFind.Search(lines, "apple", 3);
        Assert.Equal(0, wrapped.Index);
        Assert.Equal(0, wrapped.LineIndex);

        var back = ConsoleFind.Search(lines, "apple", -1);
        Assert.Equal(2, back.Index);
        Assert.Equal(3, back.LineIndex);
    }

    [Fact]
    public void FindIgnoresCaseAndSaysWhenThereIsNoMatch()
    {
        Assert.Equal(1, ConsoleFind.Search(new[] { "Port 2 is down" }, "PORT", 0).Count);
        Assert.Equal(FindResult.None, ConsoleFind.Search(new[] { "Port 2 is down" }, "zzz", 0));
    }

    [Fact]
    public void FindFindsNothingForABlankQuery()
    {
        Assert.Equal(FindResult.None, ConsoleFind.Search(new[] { "anything" }, "", 0));
    }

    [Fact]
    public void FindCountGrowsWhenALineArrivesWithoutMovingTheMatch()
    {
        var lines = new List<string> { "apple", "pear" };

        var before = ConsoleFind.Search(lines, "apple", 0);
        Assert.Equal(1, before.Count);

        lines.Add("apple again");

        // The same match index reads the same line; only the count changed.
        var after = ConsoleFind.Search(lines, "apple", before.Index);
        Assert.Equal(2, after.Count);
        Assert.Equal(0, after.Index);
        Assert.Equal(0, after.LineIndex);
    }

    [Fact]
    public void FindStatusReadsAsAPersonWouldSayIt()
    {
        Assert.Equal("No matches", ConsoleFind.Status(0, -1));
        Assert.Equal("3 of 12", ConsoleFind.Status(12, 2));
    }

    // ------------------------------------------------------------------ tokens

    [Fact]
    public void ATokenReaderFindsACallSign()
    {
        var tokens = ConsoleTokens.Find("BBS started: GB7TST-1 (BBS), 0 message(s) held");

        var call = Assert.Single(tokens);
        Assert.Equal(ConsoleTokenKind.Call, call.Kind);
        Assert.Equal("GB7TST-1", call.Text);
    }

    [Fact]
    public void ATokenReaderFindsAPortInEitherCase()
    {
        var upper = Assert.Single(ConsoleTokens.Find("Port 2 is down"));
        Assert.Equal(ConsoleTokenKind.Port, upper.Kind);
        Assert.Equal(2, upper.Number);

        var lower = Assert.Single(ConsoleTokens.Find("waiting on port 10"));
        Assert.Equal(10, lower.Number);
    }

    [Fact]
    public void ATokenReaderTakesBothFromOneLine()
    {
        var tokens = ConsoleTokens.Find("GB7TST-7: Port 1 up, heard W1ABC");

        Assert.Equal(2, tokens.Count(t => t.Kind == ConsoleTokenKind.Call));
        Assert.Single(tokens, t => t.Kind == ConsoleTokenKind.Port);
    }

    [Fact]
    public void ATokenReaderLeavesPlainTextAlone()
    {
        Assert.Empty(ConsoleTokens.Find("Type HELP for the command list."));
        Assert.Empty(ConsoleTokens.Find(""));
    }

    // ------------------------------------------------------- pause and target

    [Fact]
    public void ThePauseBannerCountsWhatIsHeld()
    {
        Assert.Equal("Paused — the console stays where it is", ConsolePauseText.Banner(0));
        Assert.Equal("Paused — 1 new line held", ConsolePauseText.Banner(1));
        Assert.Equal("Paused — 4 new lines held", ConsolePauseText.Banner(4));
    }

    [Fact]
    public void TheTypingTargetSaysWhereACommandGoes()
    {
        Assert.Equal("Typing to the local console",
            ConsoleTargets.Describe(isConsole: true, "GB7TST", "BBS", 1));

        Assert.Equal("Typing to GB7TST (BBS) on port 1",
            ConsoleTargets.Describe(isConsole: false, "GB7TST", "BBS", 1));

        Assert.Equal("Typing to GB7TST",
            ConsoleTargets.Describe(isConsole: false, "GB7TST", "", 0));

        Assert.Equal("Typing to the open session",
            ConsoleTargets.Describe(isConsole: false, "", "", 0));
    }
}
