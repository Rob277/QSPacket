using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Finding a setting in Setup. The window is long, so a sysop needs to reach a
/// field by the name they know or the directive they read in the file, and to
/// see which address the node will use when a box is left blank.
/// </summary>
public class SetupSearchTests
{
    private static SetupMenuViewModel Setup(Action<QspacketConfig>? edit = null)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-search-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        edit?.Invoke(main.Config);

        return new SetupMenuViewModel(main);
    }

    [Fact]
    public void A_label_finds_its_setting()
    {
        var setup = Setup();

        setup.SearchText = "telnet console";

        Assert.True(setup.HasSearchResults);
        Assert.Contains(setup.SearchResults, hit => hit.Directive == "TELNET");
        Assert.Contains(setup.SearchResults, hit => hit.Tab == "Network");
    }

    [Fact]
    public void A_directive_name_finds_its_setting()
    {
        var setup = Setup();

        setup.SearchText = "TELNETPORT";

        Assert.Contains(setup.SearchResults, hit => hit.Label == "Telnet console port");

        // A directive match is a substring match, so the Winlink listener's
        // RMSTELNETPORT is offered too; the label says which one it is.
        Assert.Contains(setup.SearchResults, hit => hit.Directive == "RMSTELNETPORT");
    }

    [Fact]
    public void A_search_for_something_absent_returns_nothing()
    {
        var setup = Setup();

        setup.SearchText = "zzzznotasetting";

        Assert.False(setup.HasSearchResults);
        Assert.Empty(setup.SearchResults);
    }

    [Fact]
    public void An_empty_search_clears_the_results()
    {
        var setup = Setup();

        setup.SearchText = "telnet";
        Assert.True(setup.HasSearchResults);

        setup.SearchText = "";

        Assert.False(setup.HasSearchResults);
    }

    [Fact]
    public void A_tab_name_finds_the_settings_on_that_tab()
    {
        var setup = Setup();

        setup.SearchText = "Station";

        Assert.True(setup.HasSearchResults);
        Assert.All(setup.SearchResults, hit => Assert.Equal("Station", hit.Tab));
        Assert.Contains(setup.SearchResults, hit => hit.Directive == "NODECALL");
    }

    [Fact]
    public void Effective_values_name_the_addresses_a_blank_box_will_use()
    {
        var setup = Setup(config =>
        {
            config.TelnetEnabled = true;
            config.TelnetPort = 2323;
            config.TelnetBind = "";
            config.SnmpEnabled = false;
            config.RmsTelnetPort = 8774;
            config.RmsTelnetBind = "";
        });

        setup.RefreshEffectiveValues();

        Assert.Contains("Telnet console: 127.0.0.1:2323", setup.EffectiveValues);
        Assert.Contains("SNMP: off", setup.EffectiveValues);
        Assert.Contains("Winlink telnet P2P: 127.0.0.1:8774", setup.EffectiveValues);
        Assert.Contains("Winlink CMS: cms.winlink.org:8772", setup.EffectiveValues);
        Assert.Contains("A blank address means 127.0.0.1", setup.EffectiveValues);
    }

    [Fact]
    public void A_switched_off_service_reads_as_off()
    {
        var setup = Setup(config =>
        {
            config.TelnetEnabled = true;
            config.TelnetPort = 0;
            config.RmsTelnetPort = 0;
        });

        setup.RefreshEffectiveValues();

        Assert.Contains("Telnet console: off", setup.EffectiveValues);
        Assert.Contains("Winlink telnet P2P: off", setup.EffectiveValues);
    }

    [Fact]
    public void Setup_opens_in_basic_mode()
    {
        Assert.False(Setup().ShowAdvanced);
    }
}
