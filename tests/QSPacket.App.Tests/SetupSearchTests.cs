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

    // ------------------------------------------------------- the Ctrl+K palette

    /// <summary>
    /// The palette offers each setting once, with the tab and directive in its
    /// key, so one search box finds a screen, a node command and a setting.
    /// </summary>
    [Fact]
    public void Every_setting_is_offered_in_the_palette()
    {
        var entries = SetupMenuViewModel.PaletteEntries();

        Assert.Equal(SetupMenuViewModel.Catalogue.Count(hit => hit.Directive != "action"), entries.Count);

        var ptt = Assert.Single(entries.Where(e => e.Key == "setup:Ports:PTTMETHOD"));

        Assert.Equal("PTT method", ptt.Title);
        Assert.Contains("Ports", ptt.Detail);
    }

    [Fact]
    public void A_directive_typed_into_the_palette_finds_its_setting()
    {
        var entries = SetupMenuViewModel.PaletteEntries();
        var all = QSPacket.Core.Shell.CommandPalette.Catalogue.Concat(entries).ToList();

        var matches = QSPacket.Core.Shell.CommandPalette.Filter("PTTMETHOD", all);

        Assert.Contains(matches, item => item.Key == "setup:Ports:PTTMETHOD");
    }

    /// <summary>
    /// Choosing a setting asks the main window for Setup on that tab, with the
    /// directive after it, which is what puts the cursor in the field.
    /// </summary>
    [Fact]
    public async Task Choosing_a_setting_opens_its_tab_and_names_the_field()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-palette-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        string? asked = null;
        main.WindowRequested += (_, which) => asked = which;

        var entry = SetupMenuViewModel.PaletteEntries()
            .Single(e => e.Key == "setup:Ports:PTTMETHOD");

        await main.RunPaletteItemAsync(entry);

        Assert.Equal("setup:Ports:PTTMETHOD", asked);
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
    public void The_Start_tab_can_be_found_by_its_name()
    {
        var setup = Setup();

        setup.SearchText = "Start";

        Assert.Contains(setup.SearchResults, hit => hit.Tab == "Start" && hit.Label == "Starting points");
        Assert.Contains(setup.SearchResults, hit => hit.Label == "Import a BPQ configuration");
    }

    /// <summary>
    /// Every section of the window must have at least one entry in the
    /// catalogue, and every entry must name a section the window has. The
    /// sections are read from the window itself, so a new one cannot ship with
    /// nothing to find it by, and a renamed one cannot leave its entries
    /// pointing at nothing.
    /// </summary>
    [Fact]
    public void Every_setup_section_is_in_the_catalogue()
    {
        List<string> sections = SectionNames();

        Assert.NotEmpty(sections);

        foreach (string section in sections)
        {
            Assert.True(
                SetupMenuViewModel.Catalogue.Any(hit => hit.Tab == section),
                $"Nothing in the catalogue names the {section} section, so the search cannot find it.");
        }

        foreach (SettingHit hit in SetupMenuViewModel.Catalogue)
        {
            Assert.Contains(hit.Tab, sections);
            Assert.False(string.IsNullOrWhiteSpace(hit.Label));
            Assert.False(string.IsNullOrWhiteSpace(hit.Directive));
        }
    }

    private static List<string> SectionNames()
    {
        string path = Path.Combine(
            RepoRoot(), "src", "QSPacket.App", "Views", "SetupMenuWindow.axaml");

        Assert.True(File.Exists(path), $"Expected the Setup window at {path}.");

        var sections = new List<string>();

        foreach (string line in File.ReadLines(path))
        {
            string text = line.Trim();
            if (!text.StartsWith("<ListBoxItem Content=\"", StringComparison.Ordinal)) continue;

            int start = text.IndexOf('"') + 1;
            int end = text.IndexOf('"', start);
            sections.Add(text[start..end]);
        }

        return sections;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "QSPacket.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }

    /// <summary>
    /// A search hit is only useful if it can point at something. Every setting
    /// in the catalogue must have a control named after its directive, so the
    /// window can find it and show it.
    /// </summary>
    [Fact]
    public void Every_catalogued_setting_has_a_named_control()
    {
        string path = Path.Combine(
            RepoRoot(), "src", "QSPacket.App", "Views", "SetupMenuWindow.axaml");
        string xaml = File.ReadAllText(path);

        // Only a row that opens an action has no field to name. Anything else
        // without a control would pass the loop below in silence, so the empty
        // set is counted here and every member must be such a row.
        var withoutControl = SetupMenuViewModel.Catalogue.Where(hit => hit.Control.Length == 0).ToList();
        Assert.All(withoutControl, hit => Assert.Equal("action", hit.Directive));
        Assert.Equal(2, withoutControl.Count);

        foreach (SettingHit hit in SetupMenuViewModel.Catalogue.Where(hit => hit.Control.Length > 0))
        {
            Assert.True(
                xaml.Contains($"x:Name=\"{hit.Control}\"", StringComparison.Ordinal),
                $"The catalogue entry '{hit.Label}' names {hit.Control}, but the window has no such control.");
        }
    }

    [Fact]
    public void Setup_opens_in_basic_mode()
    {
        Assert.False(Setup().ShowAdvanced);
    }
}
