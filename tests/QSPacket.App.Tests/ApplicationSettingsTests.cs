using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The settings panels in the Applications window: each application's own
/// settings can be changed there and land in the configuration, without anyone
/// editing a file.
/// </summary>
public class ApplicationSettingsTests
{
    private static (ApplicationsViewModel Window, MainWindowViewModel Main) Open(string nodeCall = "GB7TST")
    {
        string path = Path.Combine(
            Path.GetTempPath(), "qspacket-appsettings-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var main = new MainWindowViewModel { ConfigPath = path };
        main.Config.NodeCall = nodeCall;

        return (new ApplicationsViewModel(main), main);
    }

    private static ApplicationTabViewModel Tab(ApplicationsViewModel window, string alias) =>
        window.Tabs.Single(t => t.Alias == alias);

    [Fact]
    public void EachApplicationHasItsOwnSettingsObject()
    {
        var (window, _) = Open();

        Assert.IsType<InfoPageSettings>(Tab(window, "INFO").Settings);
        Assert.IsType<BbsSettings>(Tab(window, "BBS").Settings);
        Assert.IsType<DxSettings>(Tab(window, "DX").Settings);
        Assert.IsType<RmsSettings>(Tab(window, "RMS").Settings);
        Assert.IsType<WeatherSettings>(Tab(window, "WX").Settings);
        Assert.IsType<PropagationSettings>(Tab(window, "PROP").Settings);

        // No tab is left with a placeholder: every one has a settings object,
        // and the ones with nothing to set say so.
        Assert.All(window.Tabs, tab => Assert.NotNull(tab.Settings));
        Assert.Equal("Nothing to set", Tab(window, "WHO").Summary);
    }

    [Fact]
    public async Task TheDxFeedIsEditedInTheDxTabAndReachesTheConfig()
    {
        var (window, main) = Open();
        var dx = Assert.IsType<DxSettings>(Tab(window, "DX").Settings);

        Tab(window, "DX").IsOn = true;
        dx.Enabled = true;
        dx.Host = "  dxc.example.org ";
        dx.Port = "7300";

        window.Apply();
        await main.SaveConfigAsync();

        Assert.True(main.Config.DxClusterEnabled);
        Assert.Equal("dxc.example.org", main.Config.DxClusterHost);
        Assert.Equal(7300, main.Config.DxClusterPort);
    }

    [Fact]
    public async Task TheGatewayIsEditedInTheRmsTabAndReachesTheConfig()
    {
        var (window, main) = Open();
        var rms = Assert.IsType<RmsSettings>(Tab(window, "RMS").Settings);

        Tab(window, "RMS").IsOn = true;
        rms.Enabled = true;
        rms.CmsPassword = "secret";
        rms.CmsPollMinutes = "15";

        window.Apply();
        await main.SaveConfigAsync();

        Assert.True(main.Config.WinlinkRmsEnabled);
        Assert.Equal("secret", main.Config.CmsPassword);
        Assert.Equal(15, main.Config.CmsPollMinutes);

        // A poll interval out of range is refused rather than written as junk.
        rms.CmsPollMinutes = "99999";
        window.Apply();
        Assert.Equal(0, main.Config.CmsPollMinutes);
    }

    [Fact]
    public async Task ForwardingPeersAreAddedAndRemovedInTheMailboxTab()
    {
        var (window, main) = Open();
        var bbs = Assert.IsType<BbsSettings>(Tab(window, "BBS").Settings);
        Tab(window, "BBS").IsOn = true;

        bbs.NewPeerCall = "gb7xyz";
        bbs.NewPeerPersonal = true;
        bbs.AddPeer();

        // The new-peer row is cleared, so the next one starts blank.
        Assert.Equal("", bbs.NewPeerCall);
        Assert.Single(bbs.Peers);

        // The same peer twice would forward twice and make FWDDROP ambiguous.
        bbs.NewPeerCall = "GB7XYZ";
        bbs.AddPeer();
        Assert.Single(bbs.Peers);

        bbs.NewPeerCall = "GB7ABC";
        bbs.AddPeer();
        Assert.Equal(2, bbs.Peers.Count);

        bbs.RemovePeer(bbs.Peers[0]);

        window.Apply();
        await main.SaveConfigAsync();

        Assert.Single(main.Config.ForwardPeers);
        Assert.Equal("GB7ABC", main.Config.ForwardPeers[0].Callsign);
    }

    /// <summary>
    /// The forwarding interval is set where the peers are, because the two are
    /// one idea: who the node forwards to, and whether it does so on its own.
    /// Without this field the timer never starts, so the node forwards only
    /// when a sysop types FWD.
    /// </summary>
    [Fact]
    public async Task TheForwardingIntervalIsSetInTheMailboxTab()
    {
        var (window, main) = Open();
        var bbs = Assert.IsType<BbsSettings>(Tab(window, "BBS").Settings);
        Tab(window, "BBS").IsOn = true;

        bbs.ForwardInterval = "20";
        window.Apply();
        await main.SaveConfigAsync();

        Assert.Equal(20, main.Config.ForwardIntervalMinutes);

        // An interval out of range is refused rather than written as junk.
        bbs.ForwardInterval = "99999";
        window.Apply();
        Assert.Equal(0, main.Config.ForwardIntervalMinutes);
    }

    [Fact]
    public async Task TheInfoPageIsWrittenBesideTheConfigAndRemovedWhenCleared()
    {
        var (window, main) = Open();
        string infoPath = window.InfoPagePath;

        // The page is written by the window itself, beside the saved
        // configuration; it is not a node restart, so no reload is needed.
        Tab(window, "INFO").IsOn = true;
        window.InfoPage.Text = "Open 24 hours\r\nGB7TST";

        window.Apply();
        await window.SaveForTestAsync();

        Assert.True(File.Exists(infoPath));
        Assert.Contains("Open 24 hours", File.ReadAllText(infoPath));

        // Clearing every line means there is no page; the file goes rather than
        // being left empty and claiming otherwise.
        window.InfoPage.Text = "   \r\n";
        window.Apply();
        await window.SaveForTestAsync();

        Assert.False(File.Exists(infoPath));

        Directory.Delete(Path.GetDirectoryName(infoPath)!, recursive: true);
    }

    [Fact]
    public void ASwitchedOffApplicationWritesNoSettings()
    {
        var (window, main) = Open();
        var dx = Assert.IsType<DxSettings>(Tab(window, "DX").Settings);

        // Stored but not switched on: the panel must not change the node.
        dx.Enabled = true;
        dx.Host = "changed.example.org";

        window.Apply();

        Assert.False(main.Config.DxClusterEnabled);
        Assert.NotEqual("changed.example.org", main.Config.DxClusterHost);
    }

    [Fact]
    public void TheWeatherPanelPointsAtSetupOnlyWhileThereIsNoLocator()
    {
        var (window, main) = Open();
        var wx = Assert.IsType<WeatherSettings>(Tab(window, "WX").Settings);

        Assert.False(wx.HasLocator);

        // With no locator the panel offers the button that opens the Setup tab
        // holding it, rather than describing where to go.
        Assert.True(Tab(window, "WX").ShowsSetupLink);

        main.Config.Locator = "IO91WM";
        window.BindSettings();

        Assert.True(wx.HasLocator);
        Assert.Contains("IO91WM", wx.Note);

        // The button that sends the sysop to Setup is only offered when the
        // setting it depends on is actually missing.
        Assert.False(Tab(window, "WX").ShowsSetupLink);
    }

    [Fact]
    public async Task AButtonCanBeTurnedOffForTheMainScreenOnly()
    {
        var (window, main) = Open();
        var bbs = Tab(window, "BBS");

        bbs.IsOn = true;
        bbs.Slot.ShowsOnMainScreen = false;

        window.Apply();
        await main.SaveConfigAsync();

        // The application is still offered; only its shortcut is gone.
        var saved = Assert.Single(main.Config.Applications);
        Assert.Equal("BBS", saved.Alias);
        Assert.False(saved.ShowsOnMainScreen);

        var state = new NodeStateViewModel(new Core.Node.NodeRuntime());
        state.ApplyConfig(main.Config);

        Assert.Empty(state.Apps);
        Assert.False(state.HasApps);
    }

    /// <summary>
    /// An application answers on the node's callsigns, so its base is the node's
    /// base. A stale base from an earlier configuration is an address nothing
    /// holds, which is how a node ends up advertising GB7TST-1 while it is called
    /// W4RSW-7.
    /// </summary>
    [Fact]
    public void AnApplicationCallsignUsesTheNodeBaseCall()
    {
        var (window, _) = Open("W4RSW-7");
        var bbs = Tab(window, "BBS");

        bbs.IsOn = true;
        bbs.SelectedMode = "-1";

        Assert.Equal("W4RSW-1", bbs.Slot.Callsign);

        // The SSID the sysop chose is kept; only the base moves.
        Assert.Equal("W4RSW-10", ApplicationEditRow.AlignToNodeBase("GB7TST-10", "W4RSW-7"));

        // A callsign with no SSID belongs to no application slot at all, so it
        // becomes the node's own base rather than keeping a stale one.
        Assert.Equal("W4RSW", ApplicationEditRow.AlignToNodeBase("GB7TST", "W4RSW-7"));
    }

    [Fact]
    public void ACommandOnlySlotWritesNoCallsign()
    {
        var (window, _) = Open("W4RSW-7");
        var dx = Tab(window, "DX");

        dx.IsOn = true;
        dx.SelectedMode = ApplicationTabViewModel.CommandOnly;

        Assert.Equal("", dx.Slot.ToConfig().Callsign);
    }

    [Fact]
    public void ACommandOnlyApplicationShowsNoCallsign()
    {
        var (window, _main) = Open();
        var info = Tab(window, "INFO");

        // Command only: nothing answers on a suffix, so none is shown.
        info.SelectedMode = ApplicationTabViewModel.CommandOnly;

        Assert.False(info.ShowsCallsign);

        info.SelectedMode = "-5";
        Assert.True(info.ShowsCallsign);
        Assert.EndsWith("-5", info.Slot.Callsign);
    }

    [Fact]
    public void TheNodeCallFollowsTheConfiguration()
    {
        var (window, main) = Open("GB7OLD");

        Assert.Equal("GB7OLD", window.NodeCall);

        // Setup saves and the host replaces the configuration object. The
        // window was opened against the old one, and must not keep quoting it.
        main.Config.NodeCall = "GB7NEW";

        Assert.Equal("GB7NEW", window.NodeCall);
    }

    [Fact]
    public void AConfigChangeIsReadBackIntoThePanels()
    {
        var (window, main) = Open();
        var dx = Assert.IsType<DxSettings>(Tab(window, "DX").Settings);

        main.Config.DxClusterEnabled = true;
        main.Config.DxClusterHost = "from-file.example.org";

        window.BindSettings();

        Assert.True(dx.Enabled);
        Assert.Equal("from-file.example.org", dx.Host);
    }
}
