using Packet.Fbb;
using QSPacket.App.ViewModels;
using QSPacket.Core.Bbs;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The mailbox window's search and housekeeping, driven through the view model
/// with a temporary store: no window, and no real mailbox in %APPDATA%.
/// </summary>
public sealed class MailboxHousekeepingTests
{
    private static string TempPath(string name) =>
        Path.Combine(Path.GetTempPath(), "qspacket-mailbox-" + Guid.NewGuid().ToString("N"), name);

    private static async Task<BbsStore> StoreAsync(params BbsMessage[] messages)
    {
        var store = new BbsStore(TempPath("bbs.json"), "GB7TST-1");

        foreach (var message in messages)
        {
            // StoreAsync stamps the time it is stored; the test wants the age
            // it asked for, so capture it and put it back afterwards.
            var wanted = message.StoredAt;
            await store.StoreAsync(message);
            message.StoredAt = wanted;
        }

        return store;
    }

    private static BbsMessage Message(
        int number, string from, string to, string subject = "", string body = "",
        bool bulletin = false, int daysOld = 0, bool read = false, bool forwarded = false) => new()
    {
        Number = number,
        Type = bulletin ? B2MessageType.Bulletin : B2MessageType.Private,
        From = from,
        To = [to],
        Subject = subject,
        Body = body,
        StoredAt = DateTimeOffset.Now.AddDays(-daysOld),
        ReadBy = read ? [to] : [],
        Forwarded = forwarded,
    };

    [Fact]
    public async Task TheSearchBoxes_FilterTheListAndCountIt()
    {
        var store = await StoreAsync(
            Message(1, "M0ABC", "GB7TST", "Antenna"),
            Message(2, "G4XYZ", "GB7TST", "Rotator"),
            Message(3, "M0ABC", "GB7TST", "Rotator again"));

        var vm = new BbsWindowViewModel(store, "GB7TST");

        vm.SearchCall = "m0abc";

        Assert.Equal(2, vm.Messages.Count);
        Assert.Contains("2 of 3", vm.CountText);

        vm.SearchSubject = "rotator";

        Assert.Single(vm.Messages);
        Assert.Equal(3, vm.Messages[0].Number);
    }

    [Fact]
    public async Task APersonalSearchThatFindsNothingSaysSo()
    {
        var vm = new BbsWindowViewModel(await StoreAsync(Message(1, "M0ABC", "GB7TST")), "GB7TST");

        vm.SearchText = "snow";

        Assert.Empty(vm.Messages);
        Assert.False(vm.HasMessages);
        Assert.Equal("No message matches that search.", vm.EmptyText);
    }

    [Fact]
    public async Task ExpiryStartsOffAndSaysSo()
    {
        var vm = new BbsWindowViewModel(await StoreAsync(Message(1, "M0ABC", "GB7TST")), "GB7TST");

        vm.ToggleHousekeeping();

        Assert.True(vm.IsHousekeepingOpen);
        Assert.Contains("off", vm.PlanText);
    }

    [Fact]
    public async Task WithNoConfirmSeam_NothingIsRemoved()
    {
        var store = await StoreAsync(Message(1, "M0ABC", "GB7TST", daysOld: 40, read: true, forwarded: true));
        var vm = new BbsWindowViewModel(store, "GB7TST", new MailHousekeepingSettings { Days = 30 });

        await vm.ExpireNowAsync();

        Assert.Single(store.VisibleToSysop());
        Assert.Contains("did not ask", vm.Status);
    }

    [Fact]
    public async Task DecliningTheQuestion_RemovesNothing()
    {
        var store = await StoreAsync(Message(1, "M0ABC", "GB7TST", daysOld: 40, read: true, forwarded: true));
        var vm = new BbsWindowViewModel(store, "GB7TST", new MailHousekeepingSettings { Days = 30 })
        {
            ConfirmAsync = _ => Task.FromResult(false),
        };

        await vm.ExpireNowAsync();

        Assert.Single(store.VisibleToSysop());
        Assert.Equal("Nothing removed.", vm.Status);
    }

    [Fact]
    public async Task Agreeing_RemovesExactlyThePlanAndKeepsUnreadMail()
    {
        var store = await StoreAsync(
            Message(1, "M0ABC", "GB7TST", daysOld: 40, read: true, forwarded: true),
            Message(2, "G4XYZ", "GB7TST", daysOld: 40), // unread: spared
            Message(3, "GB7TST", "GENERAL", bulletin: true, daysOld: 40, forwarded: true));

        var vm = new BbsWindowViewModel(store, "GB7TST", new MailHousekeepingSettings { Days = 30 });
        string? question = null;
        vm.ConfirmAsync = request =>
        {
            question = request.Message;
            return Task.FromResult(true);
        };

        await vm.ExpireNowAsync();

        Assert.Equal("Delete 2 messages? This cannot be undone.", question);
        Assert.Equal([2], store.VisibleToSysop().Select(m => m.Number));
        Assert.Equal("Removed 2 message(s).", vm.Status);
    }

    [Fact]
    public async Task ANonEmptyAreaIsRefused_NotCascaded()
    {
        var store = await StoreAsync(Message(1, "GB7TST", "GENERAL", bulletin: true));
        var vm = new BbsWindowViewModel(store, "GB7TST");

        vm.RefreshPlan();
        vm.SelectedArea = vm.Areas.Single(a => a.Area == "GENERAL");

        await vm.RemoveAreaAsync();

        Assert.Contains("still holds 1 bulletin", vm.SettingsError);
        Assert.Single(store.VisibleToSysop());
    }

    [Fact]
    public async Task ABadDaysValue_IsRefusedWithASentence()
    {
        var vm = new BbsWindowViewModel(await StoreAsync(Message(1, "M0ABC", "GB7TST")), "GB7TST");

        vm.ExpiryDaysText = "next week";
        await vm.ApplyDaysAsync();
        Assert.Contains("whole number", vm.SettingsError);
        Assert.Equal(0, vm.Settings.Days);

        vm.ExpiryDaysText = "-3";
        await vm.ApplyDaysAsync();
        Assert.Contains("negative", vm.SettingsError);
    }

    [Fact]
    public async Task SavedNumbersGoBackThroughTheSeam()
    {
        MailHousekeepingSettings? saved = null;
        var store = await StoreAsync(Message(1, "GB7TST", "GENERAL", bulletin: true));

        var vm = new BbsWindowViewModel(store, "GB7TST", null, updated =>
        {
            saved = updated;
            return Task.CompletedTask;
        });

        vm.ExpiryDaysText = "45";
        await vm.ApplyDaysAsync();

        vm.RefreshPlan();
        vm.SelectedArea = vm.Areas.Single(a => a.Area == "GENERAL");
        vm.SelectedArea.DaysInput = "90";
        await vm.ApplyAreaDaysAsync(vm.SelectedArea);

        Assert.NotNull(saved);
        Assert.Equal(45, saved!.Days);
        Assert.Equal(90, saved.AreaDays["GENERAL"]);
        Assert.Equal(90, vm.Settings.DaysFor("GENERAL"));
    }

    [Fact]
    public async Task ARenameMovesTheBulletinsAndKeepsTheirNumbers()
    {
        var store = await StoreAsync(Message(1, "GB7TST", "GENERAL", subject: "one", bulletin: true));
        var vm = new BbsWindowViewModel(store, "GB7TST");

        vm.RefreshPlan();
        vm.SelectedArea = vm.Areas.Single(a => a.Area == "GENERAL");
        vm.RenameTo = "NEWS";

        await vm.RenameAreaAsync();

        Assert.Equal("NEWS", store.Find(1)!.Area);
        Assert.Contains("1 bulletin(s) moved", vm.Status);
    }

    /// <summary>
    /// A peer the sysop held meant it, so its mail must survive an expiry run
    /// even when it is old, read and finished with.
    /// </summary>
    [Fact]
    public async Task AHeldPeersMail_IsSpared()
    {
        var store = await StoreAsync(Message(1, "GB7TST", "GB7ABC", daysOld: 90, read: true, forwarded: true));
        var vm = new BbsWindowViewModel(
            store, "GB7TST", new MailHousekeepingSettings { Days = 30 }, null,
            isPeerHeld: call => call.Equals("GB7ABC", StringComparison.OrdinalIgnoreCase))
        {
            ConfirmAsync = _ => Task.FromResult(true),
        };

        vm.ToggleHousekeeping();
        await vm.ExpireNowAsync();

        Assert.Single(store.VisibleToSysop());
        Assert.Contains("held", vm.PlanText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// When nobody can say which peer the mail belongs to, it stays. An
    /// unknown peer may be a held one, and a delete cannot be undone.
    /// </summary>
    [Fact]
    public async Task MailWithNoPeer_IsSpared()
    {
        var store = await StoreAsync(Message(1, "GB7TST", "", daysOld: 90, read: true, forwarded: true));
        var vm = new BbsWindowViewModel(
            store, "GB7TST", new MailHousekeepingSettings { Days = 30 }, null,
            isPeerHeld: _ => false)
        {
            ConfirmAsync = _ => Task.FromResult(true),
        };

        vm.ToggleHousekeeping();
        await vm.ExpireNowAsync();

        Assert.Single(store.VisibleToSysop());
        Assert.Contains("no peer to tell", vm.PlanText, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The seam must not quietly spare mail no peer is holding.</summary>
    [Fact]
    public async Task WithNoPeerHeld_TheSameSetExpires()
    {
        var store = await StoreAsync(Message(1, "GB7TST", "GB7ABC", daysOld: 90, read: true, forwarded: true));
        var vm = new BbsWindowViewModel(
            store, "GB7TST", new MailHousekeepingSettings { Days = 30 }, null,
            isPeerHeld: _ => false)
        {
            ConfirmAsync = _ => Task.FromResult(true),
        };

        vm.ToggleHousekeeping();
        await vm.ExpireNowAsync();

        Assert.Empty(store.VisibleToSysop());
        Assert.Contains("Removed 1", vm.Status);
    }
}
