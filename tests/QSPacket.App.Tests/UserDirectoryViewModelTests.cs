using QSPacket.App.ViewModels;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The directory window's view model, over a temporary user file. The point is
/// that a save, a block and a lift reach the file the mailbox reads, and that a
/// refused edit never reaches it.
/// </summary>
public sealed class UserDirectoryViewModelTests
{
    private static (UserDirectoryViewModel Vm, BbsUserStore Users, string Folder) Open()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-userdirvm-" + Guid.NewGuid().ToString("N"));

        var users = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        users.LoadAsync().GetAwaiter().GetResult();

        var record = users.Touch("M0ABC");
        record.Name = "Rob";
        record.Note = "Club station";
        users.Touch("GB7TST").Name = "The board";
        users.Save();

        return (new UserDirectoryViewModel(users), users, folder);
    }

    private static BbsUserStore Reload(string folder)
    {
        var again = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        again.LoadAsync().GetAwaiter().GetResult();
        return again;
    }

    [Fact]
    public void TheListShowsEveryCaller()
    {
        var (vm, _, _) = Open();

        Assert.Equal(2, vm.Entries.Count);
        Assert.Equal("showing 2 of 2 user(s)", vm.CountLine);
        Assert.Equal("GB7TST", vm.Selected?.Call);
    }

    [Fact]
    public void TheSearchFiltersByCallAndNote()
    {
        var (vm, _, _) = Open();

        vm.Search = "club";

        Assert.Equal("M0ABC", Assert.Single(vm.Entries).Call);
        Assert.Equal("showing 1 of 2 user(s)", vm.CountLine);
    }

    [Fact]
    public void AMissSaysSoInWords()
    {
        var (vm, _, _) = Open();

        vm.Search = "nobody";

        Assert.Empty(vm.Entries);
        Assert.Contains("No call sign or note matches", vm.Notice);
    }

    [Fact]
    public void ChoosingACallerFillsTheFields()
    {
        var (vm, _, _) = Open();

        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");

        Assert.Equal("Rob", vm.EditName);
        Assert.Equal("Club station", vm.EditNote);
        Assert.Equal(0, vm.EditPerDay);
        Assert.False(vm.EditBlocked);
    }

    [Fact]
    public async Task ASaveReachesTheFile()
    {
        var (vm, _, folder) = Open();
        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");

        vm.EditNote = "Let back in";
        vm.EditPerDay = 4;
        vm.EditMaxHeld = 6;

        await vm.SaveCommand.ExecuteAsync(null);

        var record = Reload(folder).Find("M0ABC")!;
        Assert.Equal("Let back in", record.Note);
        Assert.Equal(4, record.MessagesPerDay);
        Assert.Equal(6, record.MaxHeld);
        Assert.Contains("saved", vm.Notice);
    }

    [Fact]
    public async Task ASaveLeavesThePasswordHashAlone()
    {
        var (vm, users, folder) = Open();
        users.Find("M0ABC")!.PasswordHash = BbsPassword.Hash("secret");
        users.Save();
        string before = users.Find("M0ABC")!.PasswordHash;

        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");
        vm.EditName = "Robert";
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Equal(before, Reload(folder).Find("M0ABC")!.PasswordHash);
    }

    [Fact]
    public async Task AValuePastTheLimitIsRefusedAndSaidUnderTheField()
    {
        var (vm, _, folder) = Open();
        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");

        vm.EditPerDay = 1000;
        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("cannot be more than", vm.EditProblem);
        Assert.Equal(0, Reload(folder).Find("M0ABC")!.MessagesPerDay);
    }

    [Fact]
    public void TheFilterShowsAllListedOrBlocked()
    {
        var (vm, users, _) = Open();
        users.Find("M0ABC")!.Listed = true;
        users.Find("GB7TST")!.Blocked = true;
        users.Save();
        vm.Reload();

        vm.Filter = "Blocked";
        Assert.Equal(["GB7TST"], vm.Entries.Select(entry => entry.Call));

        vm.Filter = "Listed";
        Assert.Equal(["M0ABC"], vm.Entries.Select(entry => entry.Call));

        vm.Filter = "All";
        Assert.Equal(2, vm.Entries.Count);
    }

    [Fact]
    public async Task ABlockAsksFirstAndThenSaves()
    {
        var (vm, _, folder) = Open();
        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");

        string asked = "";
        vm.ConfirmAsync = (title, message, _) =>
        {
            asked = title + " " + message;
            return Task.FromResult(true);
        };

        vm.EditBlocked = true;
        vm.EditBlockReason = "abuse";

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.Contains("refused at the mailbox door", asked);

        var record = Reload(folder).Find("M0ABC")!;
        Assert.True(record.Blocked);
        Assert.Equal("abuse", record.BlockReason);
        Assert.Contains("is blocked", vm.Notice);
    }

    [Fact]
    public async Task ABadAnswerToTheQuestionMakesNoBlock()
    {
        var (vm, _, folder) = Open();
        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");

        vm.ConfirmAsync = (_, _, _) => Task.FromResult(false);
        vm.EditBlocked = true;

        await vm.SaveCommand.ExecuteAsync(null);

        Assert.False(Reload(folder).Find("M0ABC")!.Blocked);
        Assert.Contains("not made", vm.Notice);
    }

    [Fact]
    public void ALiftClearsTheBlockAtOnce()
    {
        var (vm, users, folder) = Open();
        users.Find("M0ABC")!.Blocked = true;
        users.Find("M0ABC")!.BlockReason = "abuse";
        users.Save();
        vm.Reload();
        vm.Selected = vm.Entries.Single(e => e.Call == "M0ABC");

        vm.LiftBlockCommand.Execute(null);

        var record = Reload(folder).Find("M0ABC")!;
        Assert.False(record.Blocked);
        Assert.Equal("", record.BlockReason);
        Assert.Contains("may use the mailbox again", vm.Notice);
    }

    [Fact]
    public async Task AnEmptyListSaysWhatItMeans()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-userdirempty-" + Guid.NewGuid().ToString("N"));
        var users = new BbsUserStore(Path.Combine(folder, "bbs-users.json"));
        users.LoadAsync().GetAwaiter().GetResult();

        var vm = new UserDirectoryViewModel(users);
        await Task.CompletedTask;

        Assert.Empty(vm.Entries);
        Assert.Contains("No callers yet", vm.Notice);
        Assert.Equal("showing 0 of 0 user(s)", vm.CountLine);
    }

    [Fact]
    public async Task ListingIsOffByDefaultAndIsSavedWhenTheSysopTicksIt()
    {
        var (vm, users, folder) = Open();

        vm.Selected = vm.Entries.First(e => e.Call == "M0ABC");

        Assert.False(vm.Record!.Listed);

        vm.EditListed = true;
        await vm.SaveAsync();

        Assert.True(Reload(folder).Find("M0ABC")!.Listed);
        Assert.Contains("listed in the White Pages", vm.Notice);

        var entry = Assert.Single(WhitePages.Entries(users.All()));
        Assert.Equal("M0ABC", entry.Call);
    }
}
