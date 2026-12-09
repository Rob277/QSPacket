using QSPacket.Core.Bbs;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The mailbox password: a slow hash on disk, a prompt on entry, and never the
/// password itself in a reply or a file.
/// </summary>
public sealed class BbsPasswordTests
{
    [Fact]
    public void AHashIsNotThePasswordAndVerifiesIt()
    {
        string hash = BbsPassword.Hash("hunter2");

        Assert.True(BbsPassword.IsHash(hash));
        Assert.DoesNotContain("hunter2", hash);
        Assert.True(BbsPassword.Verify(hash, "hunter2"));
        Assert.False(BbsPassword.Verify(hash, "hunter3"));
    }

    [Fact]
    public void TheSamePasswordHashesDifferentlyEachTime()
    {
        // A random salt per hash: two users with one password look different,
        // and a copied hash cannot be compared against another board.
        Assert.NotEqual(BbsPassword.Hash("hunter2"), BbsPassword.Hash("hunter2"));
    }

    [Fact]
    public void AnEmptyOrDamagedHashVerifiesNothing()
    {
        Assert.False(BbsPassword.IsHash(""));
        Assert.False(BbsPassword.Verify("", ""));
        Assert.False(BbsPassword.Verify("plain", "plain"));
        Assert.False(BbsPassword.Verify("pbkdf2-sha256$nope$c2FsdA==$aGFzaA==", "x"));
        Assert.False(BbsPassword.Verify("pbkdf2-sha256$1000$notbase64$aGFzaA==", "x"));
    }
}

/// <summary>
/// The password gate at the mailbox door, as a caller meets it: set it with PW,
/// answer it on the next visit, and lose the mailbox after three wrong tries.
/// </summary>
public sealed class BbsMailboxPasswordTests
{
    private static (BbsService Bbs, BbsUserStore Users, string Folder) Open()
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "qspacket-bbspw-" + Guid.NewGuid().ToString("N"));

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

    /// <summary>A caller who has already answered the first-visit questions.</summary>
    private static UserSession Known(BbsUserStore users, string call = "M0ABC")
    {
        var record = users.Touch(call);
        record.Name = "Rob";
        users.Save();

        return User(call);
    }

    [Fact]
    public void ACallerSetsAPasswordAndIsAskedForItNextTime()
    {
        var (bbs, users, folder) = Open();
        var user = Known(users);

        var prompt = bbs.Handle("PW", user);
        Assert.Contains(prompt.Lines, line => line.Contains("New password"));

        var set = bbs.Handle("hunter2", user);
        Assert.Contains(set.Lines, line => line.Contains("Password set"));

        // A hash on disk, never the password. The file may be copied anywhere.
        Assert.True(BbsPassword.IsHash(users.Find("M0ABC")!.PasswordHash));
        Assert.DoesNotContain("hunter2", File.ReadAllText(Path.Combine(folder, "bbs-users.json")));

        var entry = bbs.Enter(user).ToList();

        Assert.Contains(entry, line => line.Contains("mailbox has a password"));
        Assert.DoesNotContain(entry, line => line.Contains("Commands:"));

        var wrong = bbs.Handle("nope", user);
        Assert.Contains(wrong.Lines, line => line.Contains("Incorrect password"));

        var right = bbs.Handle("hunter2", user);
        Assert.Contains(right.Lines, line => line.Contains("Correct"));
        Assert.Contains(right.Lines, line => line.Contains("Commands:"));
    }

    [Fact]
    public void ThePasswordIsNeverEchoedBack()
    {
        var (bbs, users, _) = Open();
        var user = Known(users);

        bbs.Handle("PW", user);
        var set = bbs.Handle("hunter2", user);

        bbs.Enter(user).ToList();
        var wrong = bbs.Handle("hunter3", user);

        Assert.DoesNotContain(set.Lines, line => line.Contains("hunter2"));
        Assert.DoesNotContain(wrong.Lines, line => line.Contains("hunter3"));
    }

    [Fact]
    public void ThreeWrongPasswords_CloseTheMailbox()
    {
        var (bbs, users, _) = Open();
        var user = Known(users);

        bbs.Handle("PW", user);
        bbs.Handle("hunter2", user);
        bbs.Enter(user).ToList();

        bbs.Handle("one", user);
        bbs.Handle("two", user);
        var third = bbs.Handle("three", user);

        Assert.True(third.Leave);
        Assert.Contains(third.Lines, line => line.Contains("Too many attempts"));
    }

    [Fact]
    public void ADotClearsThePassword()
    {
        var (bbs, users, _) = Open();
        var user = Known(users);

        bbs.Handle("PW", user);
        bbs.Handle("hunter2", user);

        bbs.Handle("PW", user);
        var cleared = bbs.Handle(".", user);

        Assert.Contains(cleared.Lines, line => line.Contains("Password cleared"));
        Assert.Equal("", users.Find("M0ABC")!.PasswordHash);

        var entry = bbs.Enter(user).ToList();
        Assert.Contains(entry, line => line.Contains("Commands:"));
    }
}
