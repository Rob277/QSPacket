using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The mailbox's first-visit questions, as BPQ asks them: who the caller is and
/// where their mail should be routed, answerable once and changeable later.
/// </summary>
public sealed class BbsUserProfileTests
{
    private static (BbsService Bbs, BbsUserStore Users, string Folder) Open()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-bbsuser-" + Guid.NewGuid().ToString("N"));

        var store = new BbsStore(Path.Combine(folder, "bbs-messages.json"), "GB7TST-1");
        store.LoadAsync().GetAwaiter().GetResult();

        var users = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        users.LoadAsync().GetAwaiter().GetResult();

        return (new BbsService(store, "GB7TST-1", "BBS", users: users), users, folder);
    }

    private static UserSession User(string call) => new()
    {
        Call = call,
        Port = 0,
        PortId = "test",
        Mode = "BBS",
    };

    [Fact]
    public void AFirstVisitAsksForAName()
    {
        var (bbs, _, _) = Open();

        var lines = bbs.Enter(User("M0ABC")).ToList();

        Assert.Contains(lines, line => line.Contains("First visit"));
        Assert.Contains(lines, line => line.Contains("Your name"));
    }

    [Fact]
    public void TheQuestionsAreAskedInOrderAndCanBeSkipped()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();

        var name = bbs.Handle("Rob", user);
        Assert.Contains(name.Lines, line => line.Contains("QTH"));

        var qth = bbs.Handle("", user);
        Assert.Contains(qth.Lines, line => line.Contains("ZIP"));

        var zip = bbs.Handle("SW1A 1AA", user);
        Assert.Contains(zip.Lines, line => line.Contains("Home BBS"));

        var home = bbs.Handle("GB7XYZ", user);
        Assert.Contains(home.Lines, line => line.Contains("Thanks, Rob"));

        var record = users.Find("M0ABC");
        Assert.NotNull(record);
        Assert.Equal("Rob", record!.Name);
        Assert.Equal("", record.Qth);
        Assert.Equal("SW1A 1AA", record.Zip);
        Assert.Equal("GB7XYZ", record.HomeBbs);
    }

    [Fact]
    public void ANameCannotBeSkipped()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");
        _ = bbs.Enter(user).ToList();

        var reply = bbs.Handle("", user);

        Assert.Contains(reply.Lines, line => line.Contains("name is required"));
        Assert.Equal("", users.Find("M0ABC")!.Name);
    }

    [Fact]
    public void TheDetailsAreNotAskedAgain()
    {
        var (bbs, _, folder) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("", user);

        // A second board reading the same file is a stand-in for the next visit.
        var users = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        users.LoadAsync().GetAwaiter().GetResult();

        var store = new BbsStore(Path.Combine(folder, "bbs-messages.json"), "GB7TST-1");
        store.LoadAsync().GetAwaiter().GetResult();

        var again = new BbsService(store, "GB7TST-1", "BBS", users: users);
        var lines = again.Enter(user).ToList();

        Assert.DoesNotContain(lines, line => line.Contains("First visit"));
        Assert.Contains(lines, line => line.Contains("last connected"));
    }

    [Fact]
    public void TheDetailsCanBeChangedLater()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("", user);

        bbs.Handle("NAME Robert", user);
        bbs.Handle("QTH IO91", user);
        bbs.Handle("ZIP SW1", user);
        bbs.Handle("HOME GB7XYZ", user);

        var record = users.Find("M0ABC")!;
        Assert.Equal("Robert", record.Name);
        Assert.Equal("IO91", record.Qth);
        Assert.Equal("SW1", record.Zip);
        Assert.Equal("GB7XYZ", record.HomeBbs);
    }

    [Fact]
    public void BpqsOwnLettersChangeTheDetails()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("", user);

        bbs.Handle("N Robert", user);
        bbs.Handle("Q IO91", user);
        bbs.Handle("Z SW1", user);
        bbs.Handle("HOME GB7XYZ", user);

        var record = users.Find("M0ABC")!;
        Assert.Equal("Robert", record.Name);
        Assert.Equal("IO91", record.Qth);
        Assert.Equal("SW1", record.Zip);
        Assert.Equal("GB7XYZ", record.HomeBbs);

        // BPQ caps a user name at twelve characters; so do we.
        bbs.Handle("N Bartholomew Jones", user);
        Assert.Equal("Bartholomew ", users.Find("M0ABC")!.Name);
    }

    [Fact]
    public void ABareLetterAsksForThatDetailOnly()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("", user);

        var asked = bbs.Handle("N", user);
        Assert.Contains(asked.Lines, line => line.Contains("Your name"));

        var answered = bbs.Handle("Robert", user);
        Assert.Contains(answered.Lines, line => line.Contains("Name set to Robert"));

        // One question, one answer: it must not run on to QTH, ZIP and Home.
        Assert.DoesNotContain(answered.Lines, line => line.Contains("QTH"));
        Assert.Equal("Robert", users.Find("M0ABC")!.Name);
    }

    [Fact]
    public void ADotClearsTheHomeBbs()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("GB7XYZ", user);

        Assert.Equal("GB7XYZ", users.Find("M0ABC")!.HomeBbs);

        var reply = bbs.Handle("HOME .", user);

        Assert.Contains(reply.Lines, line => line.Contains("Home BBS cleared"));
        Assert.Equal("", users.Find("M0ABC")!.HomeBbs);
    }

    [Fact]
    public void ABareQAsksForTheQthRatherThanLeaving()
    {
        var (bbs, users, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("", user);

        var reply = bbs.Handle("Q", user);

        Assert.False(reply.Leave);
        Assert.Contains(reply.Lines, line => line.Contains("QTH"));

        bbs.Handle("IO91", user);
        Assert.Equal("IO91", users.Find("M0ABC")!.Qth);
    }

    [Fact]
    public void U_ShowsWhatTheBoardHolds()
    {
        var (bbs, _, _) = Open();
        var user = User("M0ABC");

        _ = bbs.Enter(user).ToList();
        bbs.Handle("Rob", user);
        bbs.Handle("", user);
        bbs.Handle("", user);
        bbs.Handle("", user);

        var reply = bbs.Handle("U", user);
        string shown = string.Join("\n", reply.Lines);

        Assert.Contains("Rob", shown);
        Assert.Contains("Home BBS", shown);
        Assert.Contains("(not set)", shown);
    }
}
