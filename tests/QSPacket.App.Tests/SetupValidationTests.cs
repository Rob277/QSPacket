using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// What Setup says before it saves: a bad call sign or locator, two listeners on
/// one port, a soundcard port with no Dire Wolf, and the summary that names the
/// changed settings and what will restart.
/// </summary>
public class SetupValidationTests
{
    private static (SetupMenuViewModel Setup, MainWindowViewModel Main) Build(
        Action<QspacketConfig>? edit = null)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-validate-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        edit?.Invoke(main.Config);

        return (new SetupMenuViewModel(main), main);
    }

    [Fact]
    public void A_bad_ssid_is_named_under_the_field()
    {
        var (setup, _) = Build();

        setup.NodeCall = "W1ABC-99";

        Assert.Contains("0 to 15", setup.NodeCallError);
        Assert.True(setup.HasValidationErrors);
        Assert.Contains(setup.ValidationNotes, note => note.Error && note.Text.StartsWith("Node callsign"));
    }

    [Fact]
    public void A_short_locator_is_named_under_the_field()
    {
        var (setup, _) = Build();

        setup.Locator = "FN2";

        Assert.Contains("4, 6 or 8 characters", setup.LocatorError);
        Assert.True(setup.HasValidationErrors);
    }

    [Fact]
    public void Two_tcp_listeners_on_one_port_are_named_together()
    {
        var (setup, _) = Build();

        setup.Telnet = true;
        setup.TelnetPort = "6300";
        setup.RmsTelnetPort = "6300";

        var collision = Assert.Single(setup.ValidationNotes.Where(note => note.Text.Contains("TCP port 6300")));

        Assert.True(collision.Error);
        Assert.Contains("telnet console", collision.Text);
        Assert.Contains("Winlink telnet port", collision.Text);
    }

    [Fact]
    public void A_tcp_and_a_udp_listener_may_share_a_number()
    {
        var (setup, _) = Build();

        setup.Telnet = true;
        setup.TelnetPort = "6300";
        setup.Snmp = true;
        setup.SnmpPort = "6300";
        setup.SnmpCommunity = "public";

        Assert.DoesNotContain(setup.ValidationNotes, note => note.Text.Contains("port 6300"));
    }

    [Fact]
    public void A_soundcard_port_without_a_dire_wolf_binary_is_an_error()
    {
        var (setup, _) = Build(config =>
        {
            config.Ports.Add(new PortConfig
            {
                PortNum = 1,
                Id = "2m",
                Type = "SOUNDCARD",
                Protocol = "KISS",
                Band = PortBand.VhfUhf,
            });

            config.DireWolfPath = @"C:\nowhere\direwolf.exe";
        });

        Assert.Contains(setup.ValidationNotes,
            note => note.Error && note.Text.StartsWith("Dire Wolf"));
    }

    [Fact]
    public void The_summary_names_the_directive_that_changed()
    {
        var (setup, _) = Build();

        setup.NodeCall = "W1XYZ-7";

        string summary = setup.DescribePendingChanges();

        Assert.Contains("NODECALL=W1XYZ-7", summary);
        Assert.Contains("line(s) in the file differ", summary);
    }

    [Fact]
    public async Task Cancelling_the_summary_saves_nothing()
    {
        var (setup, main) = Build();
        string asked = "";
        int askedTimes = 0;

        setup.ConfirmAsync = request =>
        {
            asked = request.Message;
            askedTimes++;
            return Task.FromResult(false);
        };

        setup.NodeCall = "W1XYZ-7";
        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.Equal(1, askedTimes);
        Assert.Contains("NODECALL=W1XYZ-7", asked);
        Assert.Contains("restarts the ports", asked);
        Assert.False(File.Exists(main.ConfigPath));
        Assert.Contains("cancelled", setup.SaveMessage);
    }

    [Fact]
    public async Task An_error_stops_the_save_before_the_summary_is_offered()
    {
        var (setup, main) = Build();
        bool asked = false;

        setup.ConfirmAsync = _ =>
        {
            asked = true;
            return Task.FromResult(true);
        };

        setup.NodeCall = "W1ABC-99";
        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.False(asked);
        Assert.False(File.Exists(main.ConfigPath));
        Assert.Contains("Nothing was saved", setup.SaveMessage);
    }

    [Fact]
    public async Task Accepting_the_summary_writes_the_file()
    {
        var (setup, main) = Build();

        setup.ConfirmAsync = _ => Task.FromResult(true);
        setup.NodeCall = "W1XYZ-7";

        await setup.ApplyCommand.ExecuteAsync(null);

        Assert.True(File.Exists(main.ConfigPath));
        Assert.Contains("NODECALL=W1XYZ-7", File.ReadAllText(main.ConfigPath));
        Assert.Equal("", setup.SaveMessage);
    }

    [Fact]
    public async Task A_ptt_test_is_confirmed_before_it_keys_anything()
    {
        var (setup, _) = Build();

        setup.AddPortCommand.Execute(null);

        var row = setup.SelectedPort!;
        row.PttMethod = "RTS";
        row.PttPort = "COM9";

        setup.ConfirmAsync = _ => Task.FromResult(false);

        await setup.TestPttCommand.ExecuteAsync(row);

        Assert.Contains("Cancelled", row.PttTestResult);
        Assert.False(row.IsTestingPtt);
    }

    [Theory]
    [InlineData("W1ABC", true)]
    [InlineData("w1abc-7", true)]
    [InlineData("GB7TST-15", true)]
    [InlineData("", true)]
    [InlineData("W1ABC-16", false)]
    [InlineData("ABC", false)]
    [InlineData("W1ABC-7-8", false)]
    [InlineData("W1AB!", false)]
    public void A_callsign_is_checked_the_way_the_air_uses_it(string call, bool usable)
    {
        Assert.Equal(usable, SetupMenuViewModel.CallProblem(call).Length == 0);
    }

    [Theory]
    [InlineData("FN20", true)]
    [InlineData("fn20ab", true)]
    [InlineData("FN20ab12", true)]
    [InlineData("", true)]
    [InlineData("FN2", false)]
    [InlineData("F020", false)]
    [InlineData("FN20a", false)]
    [InlineData("FN20ab1", false)]
    public void A_locator_is_checked_for_shape(string locator, bool usable)
    {
        Assert.Equal(usable, SetupMenuViewModel.LocatorProblem(locator).Length == 0);
    }
}
