using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The White Pages: what a caller may see on air, and what must never travel.
/// <para>
/// These tests are the promise. A note, a limit, a block reason or a first-seen
/// date reaching a caller would be a privacy fault, so every output is checked
/// for the things it must not contain, not only for the things it must.
/// </para>
/// </summary>
public sealed class WhitePagesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 14, 30, 0, TimeSpan.Zero);

    private static BbsUserRecord Person(
        string call,
        string name = "",
        string home = "",
        string note = "",
        bool listed = true,
        bool blocked = false,
        int perDay = 0,
        DateTimeOffset? seen = null) => new()
    {
        Call = call,
        Name = name,
        HomeBbs = home,
        Note = note,
        Listed = listed,
        Blocked = blocked,
        BlockReason = blocked ? "abuse" : "",
        MessagesPerDay = perDay,
        FirstSeen = Now.AddYears(-2),
        LastSeen = seen ?? Now,
    };

    private static (BbsService Bbs, BbsUserStore Users, string Folder) Open()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-wp-" + Guid.NewGuid().ToString("N"));

        var store = new BbsStore(Path.Combine(folder, "bbs-messages.json"), "GB7TST-1");
        store.LoadAsync().GetAwaiter().GetResult();

        var users = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        users.LoadAsync().GetAwaiter().GetResult();

        var bbs = new BbsService(store, "GB7TST-1", "BBS", () => Now, users);
        return (bbs, users, folder);
    }

    private static UserSession User(string call) => new()
    {
        Call = call,
        Port = 0,
        PortId = "test",
        Mode = "BBS",
        Role = UserRole.User,
    };

    private static string All(IEnumerable<string> lines) => string.Join("\n", lines);

    [Fact]
    public void OnlyListedUsersAppear()
    {
        var entries = WhitePages.Entries(
        [
            Person("M0ABC", listed: true),
            Person("M0XYZ", listed: false),
        ]);

        Assert.Equal("M0ABC", Assert.Single(entries).Call);
    }

    [Fact]
    public void ABlockedUserNeverAppearsEvenWhenListed()
    {
        var entries = WhitePages.Entries([Person("M0BAD", listed: true, blocked: true)]);

        Assert.Empty(entries);
    }

    [Fact]
    public void TheNoteLimitsAndCountsNeverReachTheAir()
    {
        var (bbs, users, _) = Open();
        var record = users.Touch("M0ABC", Now);
        record.Listed = true;
        record.Note = "pays slowly and owes a favour";
        record.MessagesPerDay = 7;
        record.MaxHeld = 42;
        users.Save();

        string page = All(bbs.Handle("WP", User("M0XYZ")).Lines);
        string lookup = All(bbs.Handle("WP M0ABC", User("M0XYZ")).Lines);

        foreach (string output in new[] { page, lookup })
        {
            Assert.DoesNotContain("pays slowly", output, StringComparison.Ordinal);
            Assert.DoesNotContain("7", output, StringComparison.Ordinal);
            Assert.DoesNotContain("42", output, StringComparison.Ordinal);
            Assert.DoesNotContain("limit", output, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void LastSeenIsMonthAndYearOnly()
    {
        var entries = WhitePages.Entries([Person("M0ABC", seen: new DateTimeOffset(2025, 4, 17, 9, 12, 0, TimeSpan.Zero))]);

        string line = WhitePages.Page(entries, 1)[1];

        Assert.Contains("2025-04", line, StringComparison.Ordinal);
        Assert.DoesNotContain("17", line, StringComparison.Ordinal);
        Assert.DoesNotContain("09:12", line, StringComparison.Ordinal);
    }

    [Fact]
    public void ANameAndAHomeBbsShowWhenSet()
    {
        string line = WhitePages.Page(WhitePages.Entries([Person("M0ABC", "Rob", "GB7TST")]), 1)[1];

        Assert.Contains("M0ABC", line, StringComparison.Ordinal);
        Assert.Contains("Rob", line, StringComparison.Ordinal);
        Assert.Contains("GB7TST", line, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEntryWithoutANameOrHomeIsStillOneLine()
    {
        string line = WhitePages.Page(WhitePages.Entries([Person("M0ABC")]), 1)[1];

        Assert.StartsWith("M0ABC", line, StringComparison.Ordinal);
        Assert.DoesNotContain("home", line, StringComparison.Ordinal);
    }

    [Fact]
    public void AnUnknownCallSaysNotListed()
    {
        var lines = WhitePages.Lookup(WhitePages.Entries([Person("M0ABC")]), "M0ZZZ");

        Assert.Equal(WhitePages.NotListed, Assert.Single(lines));
    }

    [Fact]
    public void AHiddenCallSaysTheSameWordsAsAnUnknownOne()
    {
        string hidden = All(WhitePages.Lookup(WhitePages.Entries([Person("M0XYZ", listed: false)]), "M0XYZ"));
        string unknown = All(WhitePages.Lookup(WhitePages.Entries([Person("M0XYZ", listed: false)]), "M0AAA"));

        Assert.Equal(unknown, hidden);
        Assert.Equal(WhitePages.NotListed, hidden);
    }

    [Fact]
    public void ALookupByBaseCallFindsTheSsidEntry()
    {
        var lines = WhitePages.Lookup(WhitePages.Entries([Person("M0ABC-7", "Rob")]), "M0ABC");

        Assert.Contains("M0ABC-7", Assert.Single(lines), StringComparison.Ordinal);
    }

    [Fact]
    public void TwelveToAPageAndPageTwoHasTheRest()
    {
        List<BbsUserRecord> people = [];
        for (int i = 0; i < 15; i++) people.Add(Person($"M0AA{i:D2}"));

        var entries = WhitePages.Entries(people);

        var first = WhitePages.Page(entries, 1);
        var second = WhitePages.Page(entries, 2);

        Assert.Equal(1 + WhitePages.PageSize + 1, first.Count);
        Assert.Equal(1 + 3 + 1, second.Count);
        Assert.Contains("page 1 of 2", first[0], StringComparison.Ordinal);
        Assert.Contains("WP 2 for the next page", first[^1], StringComparison.Ordinal);
        Assert.Contains("last page", second[^1], StringComparison.Ordinal);
    }

    [Fact]
    public void ASecondPageDoesNotRepeatTheFirst()
    {
        List<BbsUserRecord> people = [];
        for (int i = 0; i < 13; i++) people.Add(Person($"M0AB{i:D2}"));

        var entries = WhitePages.Entries(people);
        var first = WhitePages.Page(entries, 1);
        var second = WhitePages.Page(entries, 2);

        Assert.DoesNotContain(second[1], first, StringComparer.Ordinal);
    }

    [Fact]
    public void APagePastTheEndShowsTheLastPage()
    {
        var lines = WhitePages.Page(WhitePages.Entries([Person("M0ABC")]), 9);

        Assert.Contains("page 1 of 1", lines[0], StringComparison.Ordinal);
        Assert.Contains("M0ABC", lines[1], StringComparison.Ordinal);
    }

    [Fact]
    public void PageCountIsAtLeastOne()
    {
        Assert.Equal(1, WhitePages.PageCount(0));
        Assert.Equal(1, WhitePages.PageCount(WhitePages.PageSize));
        Assert.Equal(2, WhitePages.PageCount(WhitePages.PageSize + 1));
    }

    [Fact]
    public void AnEmptyDirectorySaysSoInOneSentence()
    {
        string lines = All(WhitePages.Page([], 1));

        Assert.Equal("The White Pages are empty.", lines);
    }

    [Fact]
    public void ALongNameIsClipped()
    {
        string line = WhitePages.Page(WhitePages.Entries([Person("M0ABC", new string('x', 80))]), 1)[1];

        Assert.DoesNotContain(new string('x', WhitePages.NameLimit + 1), line, StringComparison.Ordinal);
    }

    [Fact]
    public void HelpNamesTheCommand()
    {
        var (bbs, _, _) = Open();

        Assert.Contains(bbs.Help(), line => line.Contains("WP", StringComparison.Ordinal));
    }

    [Fact]
    public void AnOrdinaryUserCanReadThePage()
    {
        var (bbs, users, _) = Open();
        var record = users.Touch("M0ABC", Now);
        record.Name = "Rob";
        record.Listed = true;
        users.Save();

        var reply = bbs.Handle("WP", User("M0XYZ"));

        Assert.DoesNotContain(reply.Lines, l => l.StartsWith("Unknown command", StringComparison.Ordinal));
        Assert.Contains(reply.Lines, l => l.Contains("M0ABC", StringComparison.Ordinal));
    }

    [Fact]
    public void ListingIsOffUntilTheSysopSaysSo()
    {
        var (bbs, users, _) = Open();
        users.Touch("M0NEW", Now);
        users.Save();

        Assert.Contains(
            bbs.Handle("WP", User("M0XYZ")).Lines,
            l => l.Contains("empty", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void ThePageNumberCanBeTyped()
    {
        var (bbs, users, _) = Open();
        for (int i = 0; i < 13; i++)
        {
            var record = users.Touch($"M0AC{i:D2}", Now);
            record.Listed = true;
        }

        users.Save();

        var reply = bbs.Handle("WP 2", User("M0XYZ"));

        Assert.Contains(reply.Lines, l => l.Contains("page 2 of 2", StringComparison.Ordinal));
    }
}
