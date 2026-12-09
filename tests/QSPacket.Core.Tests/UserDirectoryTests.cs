using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The user directory: what a sysop looks up, edits, and what the mailbox does
/// about a block or a limit. Every store here is temporary.
/// </summary>
public sealed class UserDirectoryTests
{
    private static (BbsService Bbs, BbsUserStore Users, BbsStore Store, string Folder) Open(
        DateTimeOffset? now = null)
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-userdir-" + Guid.NewGuid().ToString("N"));

        var store = new BbsStore(Path.Combine(folder, "bbs-messages.json"), "GB7TST-1");
        store.LoadAsync().GetAwaiter().GetResult();

        var users = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        users.LoadAsync().GetAwaiter().GetResult();

        var clock = (Func<DateTimeOffset>)(() => now ?? DateTimeOffset.UtcNow);

        return (new BbsService(store, "GB7TST-1", "BBS", clock, users), users, store, folder);
    }

    private static UserSession User(string call, UserRole role = UserRole.User) => new()
    {
        Call = call,
        Port = 0,
        PortId = "test",
        Mode = "BBS",
        Role = role,
    };

    private static BbsUserRecord Known(BbsUserStore users, string call)
    {
        var record = users.Touch(call);
        record.Name = "Rob";
        users.Save();
        return record;
    }

    [Fact]
    public void SearchFindsACallSign()
    {
        var (_, users, _, _) = Open();
        Known(users, "M0ABC");
        Known(users, "GB7TST");

        var hits = UserDirectory.Search(users.All(), "gb7");

        Assert.Equal("GB7TST", Assert.Single(hits).Call);
    }

    [Fact]
    public void SearchFindsANote()
    {
        var (_, users, _, _) = Open();
        Known(users, "M0ABC").Note = "Club station, Thursdays";
        Known(users, "M0XYZ").Note = "";

        var hits = UserDirectory.Search(users.All(), "club");

        Assert.Equal("M0ABC", Assert.Single(hits).Call);
    }

    [Fact]
    public void ABlankSearchShowsEveryCallerInOrder()
    {
        var (_, users, _, _) = Open();
        Known(users, "M0XYZ");
        Known(users, "M0ABC");

        var hits = UserDirectory.Search(users.All(), "  ");

        Assert.Equal(["M0ABC", "M0XYZ"], hits.Select(r => r.Call));
    }

    [Fact]
    public void AnOldRecordWithoutDatesReadsNotKnown()
    {
        var entry = UserDirectory.Describe(new BbsUserRecord
        {
            Call = "M0ABC",
            FirstSeen = default,
            LastSeen = default,
        });

        Assert.Equal(UserDirectory.Unknown, entry.FirstSeen);
        Assert.Equal(UserDirectory.Unknown, entry.LastSeen);
        Assert.Contains("stays here", entry.HomeBbs);
        Assert.Contains("no limit", entry.Sending);
    }

    [Fact]
    public void AVisitStampsTheDatesAndCounts()
    {
        var now = new DateTimeOffset(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);
        var (bbs, users, _, _) = Open(now);

        _ = bbs.Enter(User("M0ABC")).ToList();
        var record = users.Find("M0ABC")!;

        Assert.Equal(now, record.FirstSeen);
        Assert.Equal(now, record.LastSeen);
        Assert.Equal(1, record.Visits);
    }

    [Fact]
    public void ANoteIsAsciiAndCapped()
    {
        string longText = new string('x', UserDirectory.NoteLimit + 50) + "\u00e9";
        string clean = UserDirectory.CleanNote(longText);

        Assert.Equal(UserDirectory.NoteLimit, clean.Length);
        Assert.All(clean, c => Assert.True(c < 128));
    }

    [Fact]
    public void ABlockedCallerIsRefusedAtTheDoorWithTheReason()
    {
        var (bbs, users, _, _) = Open();
        var record = Known(users, "M0ABC");
        record.Blocked = true;
        record.BlockReason = "abuse on the air";
        users.Save();

        var lines = bbs.Enter(User("M0ABC")).ToList();

        Assert.Contains(lines, line => line.Contains("refuses this call sign"));
        Assert.Contains(lines, line => line.Contains("abuse on the air"));
        Assert.DoesNotContain(lines, line => line.Contains("Commands:"));
    }

    [Fact]
    public void ABlockedCallerCannotReachACommand()
    {
        var (bbs, users, _, _) = Open();
        Known(users, "M0ABC").Blocked = true;
        users.Save();

        var user = User("M0ABC");
        _ = bbs.Enter(user).ToList();

        var reply = bbs.Handle("L", user);

        Assert.True(reply.Leave);
        Assert.Empty(reply.Compose?.To ?? "");
    }

    [Fact]
    public void LiftingTheBlockLetsTheStationIn()
    {
        var (bbs, users, _, _) = Open();
        Known(users, "M0ABC").Blocked = true;
        users.Save();

        users.Find("M0ABC")!.Blocked = false;
        users.Save();

        var lines = bbs.Enter(User("M0ABC")).ToList();

        Assert.Contains(lines, line => line.Contains("Commands:"));
    }

    [Fact]
    public void ASysopIsNeverBlockedOut()
    {
        var (bbs, users, _, _) = Open();
        Known(users, "M0ABC").Blocked = true;
        users.Save();

        var lines = bbs.Enter(User("M0ABC", UserRole.Sysop)).ToList();

        Assert.Contains(lines, line => line.Contains("Commands:"));
    }

    [Fact]
    public async Task TheDailyLimitIsADailyLimit()
    {
        var day = new DateTimeOffset(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);
        var (bbs, users, store, _) = Open(day);
        Known(users, "M0ABC").MessagesPerDay = 1;
        users.Save();

        var first = await bbs.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "M0XYZ" },
            "M0ABC", "one", "body", CancellationToken.None);

        var second = await bbs.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "M0XYZ" },
            "M0ABC", "two", "body", CancellationToken.None);

        Assert.True(first.Stored);
        Assert.False(second.Stored);
        Assert.Contains(second.Lines, line => line.Contains("may send 1 message(s) a day"));
        Assert.Single(store.VisibleToSysop());
    }

    [Fact]
    public async Task TheNextDayStartsTheCountAgain()
    {
        var day = new DateTimeOffset(2026, 12, 9, 23, 0, 0, TimeSpan.Zero);
        var (bbs, users, _, _) = Open(day);
        var record = Known(users, "M0ABC");
        record.MessagesPerDay = 1;
        users.Save();

        _ = await bbs.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "M0XYZ" },
            "M0ABC", "one", "body", CancellationToken.None);

        // The service reads its clock through the field, so a later board with
        // a later clock is how a day passes in a test.
        var (tomorrow, tomorrowUsers, _, _) = Open(day.AddDays(1));
        tomorrowUsers.Touch("M0ABC").MessagesPerDay = 1;

        var next = await tomorrow.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "M0XYZ" },
            "M0ABC", "two", "body", CancellationToken.None);

        Assert.True(next.Stored);
    }

    [Fact]
    public async Task AFullMailboxRefusesOneMore()
    {
        var (bbs, users, store, _) = Open();
        var recipient = Known(users, "M0XYZ");
        recipient.MaxHeld = 1;
        users.Save();

        var accepted = await bbs.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "M0XYZ" },
            "M0ABC", "one", "body", CancellationToken.None);

        var refused = await bbs.CompleteMessageAsync(
            new BbsService.ComposerRequest { Type = B2MessageType.Private, To = "M0XYZ" },
            "M0ABC", "two", "body", CancellationToken.None);

        Assert.True(accepted.Stored);
        Assert.False(refused.Stored);
        Assert.Contains(refused.Lines, line => line.Contains("already holds its limit of 1"));
    }

    [Fact]
    public void AProfileEditLeavesThePasswordHashAlone()
    {
        var (_, users, _, folder) = Open();
        var record = Known(users, "M0ABC");
        record.PasswordHash = BbsPassword.Hash("secret");
        users.Save();

        string before = record.PasswordHash;

        record.Note = "let back in on 9 December";
        record.Blocked = true;
        record.MessagesPerDay = 5;
        users.Save();

        var again = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        again.LoadAsync().GetAwaiter().GetResult();

        var reloaded = again.Find("M0ABC")!;
        Assert.Equal(before, reloaded.PasswordHash);
        Assert.Equal("let back in on 9 December", reloaded.Note);
        Assert.True(reloaded.Blocked);
        Assert.Equal(5, reloaded.MessagesPerDay);
    }

    [Fact]
    public void AnEditIsCheckedBeforeItIsSaved()
    {
        Assert.Null(UserDirectory.CheckCall("M0ABC-7"));
        Assert.NotNull(UserDirectory.CheckCall(""));
        Assert.NotNull(UserDirectory.CheckCall("M0 ABC"));
        Assert.Null(UserDirectory.CheckLimit("Messages a day", 0, UserDirectory.MaxPerDay));
        Assert.NotNull(UserDirectory.CheckLimit("Messages a day", -1, UserDirectory.MaxPerDay));
        Assert.NotNull(UserDirectory.CheckLimit("Messages a day", UserDirectory.MaxPerDay + 1, UserDirectory.MaxPerDay));
    }
}
