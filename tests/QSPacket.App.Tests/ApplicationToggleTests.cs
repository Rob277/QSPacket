using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Applications window: one tab per application, each with an on/off switch
/// that adds or removes the slot the node actually uses.
/// </summary>
public class ApplicationToggleTests
{
    private static (ApplicationsViewModel Window, MainWindowViewModel Main) Open(string nodeCall = "GB7TST")
    {
        string path = Path.Combine(
            Path.GetTempPath(), "qspacket-apps-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var main = new MainWindowViewModel { ConfigPath = path };
        main.Config.NodeCall = nodeCall;

        return (new ApplicationsViewModel(main), main);
    }

    private static ApplicationTabViewModel Tab(ApplicationsViewModel window, string alias) =>
        window.Tabs.Single(t => t.Alias == alias);

    [Fact]
    public void EveryCommonApplicationHasItsOwnTab()
    {
        var (window, _) = Open();

        Assert.Equal(
            ApplicationEditRow.CommonApplications.Select(info => info.Alias),
            window.Tabs.Select(tab => tab.Alias));

        Assert.Equal(window.Tabs.Count, window.Tabs.Select(tab => tab.Alias).Distinct().Count());
    }

    [Fact]
    public void ApplicationsAreOffUntilSwitchedOn()
    {
        var (window, _) = Open();

        Assert.False(Tab(window, "BBS").IsOn);
        Assert.False(Tab(window, "CHAT").IsOn);

        // The node is the one thing that is always there, and cannot be switched off.
        Assert.True(Tab(window, "NODE").IsOn);
        Assert.False(Tab(window, "NODE").CanToggle);
    }

    [Fact]
    public void TheReachLineIsBuiltFromTheCallsignAndAlias()
    {
        var (window, _) = Open("GB7TST-7");
        var chat = Tab(window, "CHAT");

        Assert.Equal("", chat.ReachPreview);
        Assert.Equal("MutedBrush", chat.LampBrush);

        chat.IsOn = true;

        Assert.Equal("Stations connect to GB7TST-4 or type CHAT.", chat.ReachPreview);
        Assert.Equal("UpBrush", chat.LampBrush);
        Assert.Equal(1.0, chat.ContentOpacity);

        chat.IsOn = false;

        Assert.Equal("", chat.ReachPreview);
        Assert.True(chat.ContentOpacity < 1.0, "a switched-off tab is dimmed, not hidden");
    }

    [Fact]
    public void AnApplicationUsesTheBaseCall_NotTheNodeSsid()
    {
        var (window, main) = Open("GB7TST-7");
        var chat = Tab(window, "CHAT");

        chat.IsOn = true;

        // The node answers on GB7TST-7; the chat is GB7TST-4, not GB7TST-7-4.
        Assert.Equal("GB7TST-4", chat.Slot.Callsign);

        window.Apply();
        Assert.Equal("GB7TST-4", Assert.Single(main.Config.Applications).Callsign);
    }

    [Fact]
    public void ADoubleSuffixedCallsign_IsPutRightWhenRead()
    {
        var (window, main) = Open("GB7TST-7");

        main.Config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 4,
            Alias = "CHAT",
            Callsign = "GB7TST-7-4",
        });

        var reopened = new ApplicationsViewModel(main);

        Assert.Equal("GB7TST-4", Tab(reopened, "CHAT").Slot.Callsign);

        reopened.Apply();
        Assert.Equal("GB7TST-4", Assert.Single(main.Config.Applications).Callsign);
    }

    [Fact]
    public void SwitchingOnTheBbs_GivesItTheCallsignStationsDial()
    {
        var (window, main) = Open();
        var bbs = Tab(window, "BBS");

        bbs.IsOn = true;

        Assert.Equal("GB7TST-1", bbs.Slot.Callsign);

        window.Apply();

        var application = Assert.Single(main.Config.Applications);
        Assert.Equal("BBS", application.Alias);
        Assert.Equal("GB7TST-1", application.Callsign);
        Assert.True(application.AnswersOnSsid);
    }

    [Fact]
    public void SwitchingOff_TakesTheSlotOutOfTheConfiguration()
    {
        var (window, main) = Open();
        var bbs = Tab(window, "BBS");

        bbs.IsOn = true;
        bbs.IsOn = false;
        window.Apply();

        Assert.Empty(main.Config.Applications);

        // The slot is kept, so switching it back on restores the same call.
        Assert.Equal("GB7TST-1", bbs.Slot.Callsign);
    }

    [Fact]
    public void TwoLiveApplicationsNeverShareACallsign()
    {
        var (window, _) = Open();

        Tab(window, "BBS").IsOn = true;

        var chat = Tab(window, "CHAT");
        chat.Slot.Callsign = "GB7TST-1";
        chat.IsOn = true;

        Assert.Equal("GB7TST-4", chat.Slot.Callsign);
    }

    [Fact]
    public void ACallsignTypedBeforeSwitchingOnIsKept()
    {
        var (window, _) = Open();
        var chat = Tab(window, "CHAT");
        chat.Slot.Callsign = "GB7TST-9";

        chat.IsOn = true;

        Assert.Equal("GB7TST-9", chat.Slot.Callsign);
    }

    [Fact]
    public void TheNodeIsNeverWrittenAsAnApplication()
    {
        var (window, main) = Open();
        var node = Tab(window, "NODE");

        node.IsOn = false;

        Assert.True(node.IsOn);

        window.Apply();
        Assert.Empty(main.Config.Applications);
    }

    [Fact]
    public void AConfiguredApplicationTheCatalogueDoesNotKnowGetsItsOwnTab()
    {
        var (_, main) = Open();
        main.Config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1, Callsign = "GB7TST-5", Alias = "TEST",
        });

        var window = new ApplicationsViewModel(main);
        var tab = Tab(window, "TEST");

        Assert.True(tab.IsOn);
        Assert.True(tab.IsCustom);
    }

    [Fact]
    public async Task AHandAddedApplicationKeepsAFreeCallsignAndCanBeRemoved()
    {
        var (window, _) = Open();
        Tab(window, "BBS").IsOn = true;

        window.AddCommand.Execute(null);

        var added = window.SelectedTab;
        Assert.NotNull(added);
        Assert.True(added!.IsCustom);
        Assert.Equal("GB7TST-2", added.Slot.Callsign);

        window.ConfirmAsync = _ => Task.FromResult(true);
        await window.RemoveCommand.ExecuteAsync(null);
        Assert.DoesNotContain(added, window.Tabs);
    }

    [Fact]
    public void TheChoiceListRunsFromCommandOnlyToMinusFifteen()
    {
        var (window, _) = Open();
        var modes = Tab(window, "BBS").Modes;

        Assert.Equal(17, modes.Count);
        Assert.Equal(ApplicationTabViewModel.CommandOnly, modes[0]);
        Assert.Equal("-0", modes[1]);
        Assert.Equal("-15", modes[^1]);
    }

    [Fact]
    public void EachApplicationStartsOnItsConventionalSsid()
    {
        var (window, _) = Open();

        Assert.Equal("-7", Tab(window, "NODE").SelectedMode);
        Assert.Equal("-1", Tab(window, "BBS").SelectedMode);
        Assert.Equal("-4", Tab(window, "CHAT").SelectedMode);
        Assert.Equal("-10", Tab(window, "RMS").SelectedMode);
    }

    [Fact]
    public void EverythingButTheFourWellKnownDoors_StartsCommandOnly()
    {
        var (window, _) = Open();

        foreach (string alias in new[]
                 { "DX", "INFO", "HELP", "WHO", "HEARD", "NETLOG", "SYSOP", "WX", "PROP", "TALK" })
        {
            var tab = Tab(window, alias);

            Assert.Equal(ApplicationTabViewModel.CommandOnly, tab.SelectedMode);
            Assert.False(tab.Slot.AnswerOnSsid);
        }
    }

    /// <summary>
    /// Every tab must have something behind it. MAIL was offered with no
    /// implementation, so switching it on gave a sysop an application that only
    /// ever answered "nothing is running behind it"; the text applications that
    /// do exist were missing, so they could only be reached by inventing a slot.
    /// </summary>
    [Fact]
    public void TheCatalogueOffersOnlyWhatTheNodeAnswers()
    {
        var aliases = ApplicationEditRow.CommonApplications.Select(info => info.Alias).ToList();

        Assert.DoesNotContain("MAIL", aliases);

        foreach (string alias in new[] { "BBS", "CHAT", "RMS", "DX", "INFO", "HELP", "WX", "PROP", "TALK" })
            Assert.Contains(alias, aliases);

        foreach (string alias in new[] { "WHO", "HEARD", "NETLOG", "SYSOP" })
            Assert.Contains(alias, aliases);
    }

    [Fact]
    public void ChoosingAnSsidRewritesTheCallsign()
    {
        var (window, main) = Open();
        var bbs = Tab(window, "BBS");

        bbs.SelectedMode = "-3";
        bbs.IsOn = true;
        window.Apply();

        Assert.True(bbs.Slot.AnswerOnSsid);
        Assert.Equal("GB7TST-3", bbs.Slot.Callsign);
        Assert.Equal("GB7TST-3", Assert.Single(main.Config.Applications).Callsign);
    }

    [Fact]
    public void CommandOnly_IsNeverAnsweredOnAir()
    {
        var (window, main) = Open();
        var bbs = Tab(window, "BBS");

        bbs.SelectedMode = ApplicationTabViewModel.CommandOnly;
        bbs.IsOn = true;
        window.Apply();

        Assert.False(bbs.Slot.AnswerOnSsid);
        Assert.False(Assert.Single(main.Config.Applications).AnswersOnSsid);
    }

    [Fact]
    public void ATabSaysWhenItsApplicationIsOff()
    {
        var (window, _) = Open();
        var chat = Tab(window, "CHAT");

        Assert.EndsWith("(off)", chat.Header);

        chat.IsOn = true;

        Assert.Equal("CHAT", chat.Header);
    }
}
