using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The read-only status page as Setup offers it: the three directives were file
/// only, so a sysop had to edit the configuration by hand. These check that the
/// fields reach the file, that search finds them, and that the Open button
/// cannot be pressed when there is nothing to open.
/// </summary>
public sealed class SetupWebStatusTests : IDisposable
{
    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-web-setup-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private (SetupMenuViewModel Setup, MainWindowViewModel Main) Build(
        Action<QspacketConfig>? edit = null)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        main.Config.NodeCall = "W1ABC-7";
        edit?.Invoke(main.Config);

        return (new SetupMenuViewModel(main), main);
    }

    [Fact]
    public void The_fields_start_from_the_configuration()
    {
        var (setup, _) = Build(config =>
        {
            config.WebStatusPort = 8090;
            config.WebStatusBind = "192.0.2.10";
            config.WebStatusToken = "abc";
        });

        Assert.Equal("8090", setup.WebPort);
        Assert.Equal("192.0.2.10", setup.WebBind);
        Assert.Equal("abc", setup.WebToken);
    }

    [Fact]
    public async Task The_three_directives_are_written_on_apply()
    {
        var (setup, main) = Build();

        setup.WebPort = "8090";
        setup.WebBind = "192.0.2.10";
        setup.WebToken = "abc";

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.Equal("", setup.SaveMessage);

        string text = File.ReadAllText(main.ConfigPath);

        Assert.Contains("WEBPORT=8090", text);
        Assert.Contains("WEBBIND=192.0.2.10", text);
        Assert.Contains("WEBTOKEN=abc", text);
    }

    [Fact]
    public void Search_finds_the_page_by_name_and_by_directive()
    {
        var (setup, _) = Build();

        setup.SearchText = "status page";
        Assert.Contains(setup.SearchResults, hit => hit.Directive == "WEBPORT");

        setup.SearchText = "WEBBIND";
        Assert.Contains(setup.SearchResults, hit => hit.Tab == "Network");
    }

    [Fact]
    public void A_page_beyond_this_machine_with_no_token_is_a_warning()
    {
        var (setup, _) = Build();

        setup.WebPort = "8090";
        setup.WebBind = "0.0.0.0";

        Assert.Contains(setup.ValidationNotes,
            note => !note.Error && note.Text.Contains("has no token"));

        setup.WebToken = "abc";

        Assert.DoesNotContain(setup.ValidationNotes, note => note.Text.Contains("has no token"));
    }

    [Fact]
    public void A_port_that_is_not_a_number_is_an_error()
    {
        var (setup, _) = Build();

        setup.WebPort = "eighty";

        Assert.True(setup.HasValidationErrors);
        Assert.Contains(setup.ValidationNotes,
            note => note.Error && note.Text.Contains("65535"));
    }

    [Fact]
    public void The_open_button_needs_a_port()
    {
        var (setup, _) = Build();

        Assert.False(setup.CanOpenWebPage);
        Assert.Equal("", setup.WebPageUrl);

        setup.WebPort = "8090";

        Assert.True(setup.CanOpenWebPage);
        Assert.Equal("http://127.0.0.1:8090/", setup.WebPageUrl);

        setup.WebBind = "0.0.0.0";

        // A browser cannot open a wildcard, and loopback is where it answers.
        Assert.Equal("http://127.0.0.1:8090/", setup.WebPageUrl);
    }

    [Fact]
    public void The_open_button_asks_the_window_to_open_the_page()
    {
        var (setup, _) = Build();
        string opened = "";

        setup.OpenUrl = url => opened = url;
        setup.WebPort = "8090";
        setup.OpenWebPageCommand.Execute(null);

        Assert.Equal("http://127.0.0.1:8090/", opened);
    }

    [Fact]
    public void The_palette_offers_the_page_and_the_node_says_so_when_it_is_off()
    {
        Assert.Contains(
            QSPacket.Core.Shell.CommandPalette.Catalogue,
            item => item.Key == "webpage");

        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        string? requested = null;
        main.WindowRequested += (_, what) => requested = what;

        main.OpenWebPage();

        Assert.Null(requested);
        Assert.Contains(main.Console.Lines, line => line.Text.Contains("status page is off"));
    }

    [Fact]
    public void The_node_opens_the_page_when_it_has_one()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(_dir, "qspacket.cfg"),
        };

        main.Config.WebStatusPort = 8090;

        string? requested = null;
        main.WindowRequested += (_, what) => requested = what;

        main.OpenWebPage();

        Assert.Equal("url:http://127.0.0.1:8090/", requested);
    }
}
