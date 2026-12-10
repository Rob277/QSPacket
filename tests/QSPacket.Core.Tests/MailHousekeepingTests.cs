using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Mailbox search and housekeeping: what a search matches, what expiry would
/// delete, what it spares and why, and the settings that decide it.
/// <para>
/// Deleting mail cannot be undone, so these tests are written to pin the
/// sparing rules harder than the deleting ones.
/// </para>
/// </summary>
public sealed class MailHousekeepingTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private readonly ConfigParser _parser = new();

    private static BbsMessage Personal(
        int number, string from, string to, string subject = "", string body = "",
        int daysOld = 0, bool read = false, bool forwarded = false) => new()
    {
        Number = number,
        Type = B2MessageType.Private,
        From = from,
        To = [to],
        Subject = subject,
        Body = body,
        StoredAt = Now.AddDays(-daysOld),
        ReadBy = read ? [to] : [],
        Forwarded = forwarded,
    };

    private static BbsMessage Bulletin(
        int number, string area, string subject = "", int daysOld = 0, bool forwarded = false) => new()
    {
        Number = number,
        Type = B2MessageType.Bulletin,
        From = "GB7TST",
        To = [area],
        Subject = subject,
        StoredAt = Now.AddDays(-daysOld),
        Forwarded = forwarded,
    };

    // ------------------------------------------------------------------ search

    [Fact]
    public void ASearchByCall_MatchesSenderAndRecipient()
    {
        var messages = new[]
        {
            Personal(1, "M0ABC", "GB7TST", "one"),
            Personal(2, "GB7TST", "M0ABC", "two"),
            Personal(3, "G4XYZ", "GB7TST", "three"),
        };

        var hit = messages.Where(m => MailSearch.Matches(m, new MailQuery { Call = "m0abc" })).ToList();

        Assert.Equal([1, 2], hit.Select(m => m.Number));
    }

    [Fact]
    public void ASearchBySubjectAndText_IsCaseInsensitiveAndSeparate()
    {
        var message = Personal(7, "M0ABC", "GB7TST", "Antenna down", "The mast came down in the gale.");

        Assert.True(MailSearch.Matches(message, new MailQuery { Subject = "ANTENNA" }));
        Assert.False(MailSearch.Matches(message, new MailQuery { Subject = "gale" }));
        Assert.True(MailSearch.Matches(message, new MailQuery { Text = "gale" }));
        Assert.False(MailSearch.Matches(message, new MailQuery { Text = "antenna" }));
    }

    [Fact]
    public void ThePartsOfASearch_Combine()
    {
        var message = Personal(7, "M0ABC", "GB7TST", "Antenna down", "The mast came down.");

        Assert.True(MailSearch.Matches(message, new MailQuery { Call = "M0ABC", Subject = "antenna" }));
        Assert.False(MailSearch.Matches(message, new MailQuery { Call = "M0ABC", Subject = "antenna", Text = "snow" }));
    }

    [Fact]
    public void AnEmptySearch_MatchesEverything()
    {
        Assert.True(MailSearch.Matches(Personal(1, "M0ABC", "GB7TST"), new MailQuery()));
        Assert.True(new MailQuery { Call = "  " }.IsEmpty);
    }

    [Fact]
    public void TheCountLine_SaysWhatIsHidden()
    {
        Assert.Equal("showing 12 of 340", MailSearch.CountLine(12, 340));
        Assert.Equal("340 message(s)", MailSearch.CountLine(340, 340));
        Assert.Equal("no messages", MailSearch.CountLine(0, 0));
    }

    [Fact]
    public void TheEmptySentence_TellsTheTwoCasesApart()
    {
        Assert.Equal("No messages held at GB7TST.", MailSearch.EmptySentence(new MailQuery(), "GB7TST"));
        Assert.Equal("No message matches that search.", MailSearch.EmptySentence(new MailQuery { Call = "X" }, "GB7TST"));
    }

    // ------------------------------------------------------------------ expiry

    [Fact]
    public void ExpiryIsOffUntilAnumberOfDaysIsSet()
    {
        var plan = MailHousekeeping.Plan([Personal(1, "M0ABC", "GB7TST", daysOld: 400, forwarded: true)], Now, days: 0);

        Assert.True(plan.IsOff);
        Assert.Empty(plan.Expire);
        Assert.Contains("off", plan.Summary);
    }

    [Fact]
    public void UnreadPersonalMailIsNeverDeleted()
    {
        var plan = MailHousekeeping.Plan(
            [Personal(1, "M0ABC", "GB7TST", daysOld: 400, forwarded: true)], Now, days: 30);

        Assert.Empty(plan.Expire);
        Assert.Equal(1, plan.SparedCount(SpareReason.UnreadPersonal));
    }

    [Fact]
    public void MailStillOwedToAPeer_IsNeverDeleted()
    {
        var plan = MailHousekeeping.Plan(
            [Personal(1, "M0ABC", "GB7TST", daysOld: 400, read: true, forwarded: false)], Now, days: 30);

        Assert.Empty(plan.Expire);
        Assert.Equal(1, plan.SparedCount(SpareReason.ForwardingPending));
    }

    /// <summary>
    /// The plan asks the send queue when it can. Mail the queue has finished
    /// with is no longer spared, even though the legacy Forwarded flag is false:
    /// that flag is never set, so reading it counted sent mail as waiting and the
    /// preview disagreed with the log.
    /// </summary>
    [Fact]
    public void MailTheSendQueueIsDoneWith_IsNotCountedAsWaiting()
    {
        var plan = MailHousekeeping.Plan(
            [Bulletin(1, "GENERAL", daysOld: 400)], Now, days: 30,
            isOwed: _ => false);

        Assert.Equal(1, plan.Expire.Count);
        Assert.Equal(0, plan.SparedCount(SpareReason.ForwardingPending));
        Assert.Contains("would go", plan.Summary);
    }

    /// <summary>
    /// The other half: a message the queue still owes somebody is spared, so
    /// fixing the count cannot make mail for a second peer expirable.
    /// </summary>
    [Fact]
    public void MailOwedToASecondPeer_IsStillSpared()
    {
        var plan = MailHousekeeping.Plan(
            [Bulletin(1, "GENERAL", daysOld: 400)], Now, days: 30,
            isOwed: _ => true);

        Assert.Empty(plan.Expire);
        Assert.Equal(1, plan.SparedCount(SpareReason.ForwardingPending));
        Assert.Contains("waiting to be forwarded", plan.Summary);
    }

    [Fact]
    public void MailHeldForAPeer_IsNeverDeleted()
    {
        var message = Bulletin(1, "GENERAL", daysOld: 400, forwarded: true);

        var plan = MailHousekeeping.Plan([message], Now, days: 30, isHeld: _ => true);

        Assert.Empty(plan.Expire);
        Assert.Equal(1, plan.SparedCount(SpareReason.Held));
    }

    /// <summary>
    /// A message nobody can put a peer to is spared, and it says so in the
    /// breakdown, so a sysop reading the plan is not told a peer is held when
    /// the truth is that the peer is unknown.
    /// </summary>
    [Fact]
    public void MailWithAnUnknownPeer_IsSparedAndNamed()
    {
        var message = Personal(1, "M0ABC", "GB7TST", daysOld: 400, read: true, forwarded: true);

        var plan = MailHousekeeping.Plan([message], Now, days: 30, isHeld: _ => false, isPeerUnknown: _ => true);

        Assert.Empty(plan.Expire);
        Assert.Equal(1, plan.SparedCount(SpareReason.PeerUnknown));
        Assert.Contains("no peer to tell", plan.Summary);
    }

    [Fact]
    public void OldForwardedMail_IsWhatGoes()
    {
        var plan = MailHousekeeping.Plan(
            [
                Personal(1, "M0ABC", "GB7TST", daysOld: 40, read: true, forwarded: true),
                Bulletin(2, "GENERAL", daysOld: 40, forwarded: true),
            ],
            Now, days: 30);

        Assert.Equal([1, 2], plan.Expire.Select(m => m.Number));
        Assert.Contains("2 in", plan.Summary);
    }

    [Fact]
    public void TheCutoffIsExact()
    {
        var justInside = Bulletin(1, "GENERAL", forwarded: true);
        justInside.StoredAt = Now.AddDays(-30).AddSeconds(-1);

        var justOutside = Bulletin(2, "GENERAL", forwarded: true);
        justOutside.StoredAt = Now.AddDays(-30);

        var plan = MailHousekeeping.Plan([justInside, justOutside], Now, days: 30);

        Assert.Equal([1], plan.Expire.Select(m => m.Number));
        Assert.Equal(1, plan.SparedCount(SpareReason.NotOldEnough));
    }

    [Fact]
    public void TheSummaryGroupsByAreaAndSaysWhyTheRestStays()
    {
        var plan = MailHousekeeping.Plan(
            [
                Bulletin(1, "GENERAL", daysOld: 40, forwarded: true),
                Bulletin(2, "general", daysOld: 40, forwarded: true),
                Bulletin(3, "LOCAL", daysOld: 40, forwarded: true),
                Personal(4, "M0ABC", "GB7TST", daysOld: 40),
            ],
            Now, days: 30);

        Assert.Equal(3, plan.Expire.Count);
        Assert.Equal(2, plan.ByGroup()["GENERAL"]);
        Assert.Equal(1, plan.ByGroup()["LOCAL"]);
        Assert.Contains("1 unread", plan.Summary);
    }

    [Fact]
    public void TheConfirmQuestion_NamesTheNumber()
    {
        var plan = MailHousekeeping.Plan(
            [
                Bulletin(1, "GENERAL", daysOld: 40, forwarded: true),
                Bulletin(2, "GENERAL", daysOld: 40, forwarded: true),
            ],
            Now, days: 30);

        Assert.Equal("Delete 2 messages? This cannot be undone.", plan.ConfirmQuestion);

        var single = MailHousekeeping.Plan([Bulletin(3, "GENERAL", daysOld: 40, forwarded: true)], Now, days: 30);
        Assert.Equal("Delete 1 message? This cannot be undone.", single.ConfirmQuestion);
    }

    [Fact]
    public void KilledMessagesAreNotCountedEitherWay()
    {
        var killed = Bulletin(1, "GENERAL", daysOld: 40, forwarded: true);
        killed.Killed = true;

        var plan = MailHousekeeping.Plan([killed], Now, days: 30);

        Assert.Empty(plan.Expire);
        Assert.Empty(plan.Spared);
    }

    // ---------------------------------------------------------------- settings

    [Fact]
    public void AnAreaNumberOverridesTheNodeNumber()
    {
        var settings = new MailHousekeepingSettings { Days = 30 };
        settings.SetAreaDays("LOCAL", 90);

        Assert.Equal(90, settings.DaysFor("LOCAL"));
        Assert.Equal(90, settings.DaysFor("local"));
        Assert.Equal(30, settings.DaysFor("GENERAL"));

        settings.SetAreaDays("LOCAL", 0);
        Assert.Equal(30, settings.DaysFor("LOCAL"));
    }

    [Fact]
    public void ValidateDaysAndAreaNames_SayWhatIsWrong()
    {
        Assert.True(MailHousekeeping.ValidateDays(0).Ok);
        Assert.False(MailHousekeeping.ValidateDays(-1).Ok);
        Assert.False(MailHousekeeping.ValidateDays(MailHousekeeping.MaxDays + 1).Ok);

        Assert.True(MailHousekeeping.ValidateAreaName("GENERAL-2").Ok);
        Assert.False(MailHousekeeping.ValidateAreaName("").Ok);
        Assert.False(MailHousekeeping.ValidateAreaName("GEN ERAL").Ok);
    }

    // ------------------------------------------------------------------ config

    [Fact]
    public void TheExpiryDaysRoundTripThroughTheFile()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            MAILEXPIRY=30
            AREAEXPIRY=GENERAL,30|LOCAL,90
            """);

        Assert.Equal(30, config.MailExpiryDays);
        Assert.Equal(2, config.AreaExpiries.Count);
        Assert.Equal(90, config.AreaExpiries[1].Days);

        string text = _parser.Serialize(config);
        Assert.Contains("MAILEXPIRY=30", text);
        Assert.Contains("AREAEXPIRY=GENERAL,30|LOCAL,90", text);

        var reloaded = _parser.Parse(text);
        Assert.Equal(30, reloaded.MailExpiryDays);
        Assert.Equal(2, reloaded.AreaExpiries.Count);
    }

    [Fact]
    public void ABadExpiryValue_IsWarnedAboutAndIgnored()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            MAILEXPIRY=soon
            AREAEXPIRY=GENERAL
            AREAEXPIRY=LOCAL,0
            """);

        Assert.Equal(0, config.MailExpiryDays);
        Assert.Empty(config.AreaExpiries);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("MAILEXPIRY"));
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("AREAEXPIRY"));
    }

    // ------------------------------------------------------------------- store

    [Fact]
    public async Task RemovingThePlan_DeletesExactlyThoseMessages()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-expiry-" + Guid.NewGuid().ToString("N"));
        var store = new BbsStore(Path.Combine(folder, "bbs.json"), "GB7TST-1");

        var keep = await store.StoreAsync(Personal(1, "M0ABC", "GB7TST", "keep"));
        var go1 = await store.StoreAsync(Bulletin(2, "GENERAL", "go one"));
        var go2 = await store.StoreAsync(Bulletin(3, "GENERAL", "go two"));

        int removed = await store.RemoveMessagesAsync([go1.Number, go2.Number]);

        Assert.Equal(2, removed);
        Assert.Equal([keep.Number], store.VisibleToSysop().Select(m => m.Number));
    }

    [Fact]
    public async Task ARename_ChangesOnlyThatArea()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-rename-" + Guid.NewGuid().ToString("N"));
        var store = new BbsStore(Path.Combine(folder, "bbs.json"), "GB7TST-1");

        await store.StoreAsync(Bulletin(1, "GENERAL", "one"));
        await store.StoreAsync(Bulletin(2, "LOCAL", "two"));

        int changed = await store.RenameAreaAsync("general", "NEWS");

        Assert.Equal(1, changed);
        Assert.Equal("NEWS", store.Find(1)!.Area);
        Assert.Equal("LOCAL", store.Find(2)!.Area);
    }

    [Fact]
    public void ANonEmptyAreaIsNotRemovedByARenameToNothing()
    {
        Assert.False(MailHousekeeping.ValidateAreaName("").Ok);
    }
}
