using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Test buttons and the warnings that sit next to a field in Setup. The
/// point of both is that a sysop proves a setting where they typed it, rather
/// than in a console or a diagnostics table far away.
/// </summary>
public class SetupTestButtonsTests
{
    private static SetupMenuViewModel Setup(Action<QspacketConfig>? edit = null)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-setup-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        edit?.Invoke(main.Config);

        return new SetupMenuViewModel(main);
    }

    [Fact]
    public void A_missing_password_with_the_relay_on_is_named_at_the_field()
    {
        var setup = Setup();
        setup.WinlinkRms = true;

        Assert.True(setup.HasCmsWarning);
        Assert.Contains("no password", setup.CmsWarning);

        setup.CmsPassword = "secret";

        Assert.False(setup.HasCmsWarning);
        Assert.Equal("", setup.CmsWarning);
    }

    [Fact]
    public void The_password_warning_needs_the_relay_turned_on()
    {
        var setup = Setup();
        setup.WinlinkRms = false;

        Assert.False(setup.HasCmsWarning);
    }

    [Fact]
    public async Task Testing_the_login_without_a_password_says_so_without_contacting_anything()
    {
        var setup = Setup();
        setup.CmsPassword = "";

        await setup.TestCmsCommand.ExecuteAsync(null);

        Assert.Contains("Enter the Winlink account password", setup.CmsTestResult);
        Assert.False(setup.IsTestingCms);
    }

    [Fact]
    public async Task Testing_the_login_without_a_callsign_says_so()
    {
        var setup = Setup();
        setup.WinlinkRms = true;
        setup.CmsPassword = "secret";

        await setup.TestCmsCommand.ExecuteAsync(null);

        Assert.Contains("Set the node callsign", setup.CmsTestResult);
    }

    [Fact]
    public void A_Dire_Wolf_path_to_nothing_warns_at_the_field()
    {
        var setup = Setup();
        setup.DireWolfPath = @"C:\nowhere\direwolf.exe";

        Assert.True(setup.HasDireWolfWarning);
        Assert.Contains("No file exists", setup.DireWolfWarning);

        // A bare name is looked up on PATH and is never called wrong.
        setup.DireWolfPath = "direwolf";

        Assert.False(setup.HasDireWolfWarning);
    }

    [Fact]
    public void A_Dire_Wolf_path_that_exists_does_not_warn()
    {
        string path = Path.GetTempFileName();

        try
        {
            var setup = Setup();
            setup.DireWolfPath = path;

            Assert.False(setup.HasDireWolfWarning);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task PTT_methods_Dire_Wolf_drives_are_not_keyed_from_here()
    {
        var setup = Setup();
        var row = PortEditRow.New(1);
        row.Kind = PortKind.SoundCard;
        row.PttMethod = "CM108";

        await setup.TestPttCommand.ExecuteAsync(row);

        Assert.Contains("driven by Dire Wolf", row.PttTestResult);
    }

    private static SetupWizardViewModel Wizard()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-wizard-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        return new SetupWizardViewModel(main);
    }

    /// <summary>
    /// The wizard keys through the row, which holds the only copy of the test. A
    /// refusal must keep the same words the Setup window uses.
    /// </summary>
    [Fact]
    public async Task The_wizard_refuses_a_PTT_method_Dire_Wolf_drives()
    {
        var wizard = Wizard();
        var row = PortEditRow.New(1);
        row.Kind = PortKind.SoundCard;
        row.PttMethod = "CM108";

        await wizard.TestPttCommand.ExecuteAsync(row);

        Assert.Contains("driven by Dire Wolf", row.PttTestResult);
        Assert.False(row.PttAwaitingAnswer);
    }

    [Fact]
    public async Task The_wizard_asks_for_the_serial_port_before_keying()
    {
        var wizard = Wizard();
        var row = PortEditRow.New(1);
        row.Kind = PortKind.SoundCard;
        row.PttMethod = "RTS";
        row.PttPort = "";

        await wizard.TestPttCommand.ExecuteAsync(row);

        Assert.Contains("Name the serial port", row.PttTestResult);
        Assert.False(row.PttAwaitingAnswer);
    }

    /// <summary>
    /// The keyed line is not proof on its own: only the sysop can see the TX
    /// light. The question stays open until one of the two answers is pressed.
    /// </summary>
    [Fact]
    public void A_TX_light_that_comes_on_confirms_the_line()
    {
        var row = PortEditRow.New(1);
        row.PttAwaitingAnswer = true;

        row.PttSeenCommand.Execute(null);

        Assert.False(row.PttAwaitingAnswer);
        Assert.Contains("the line keys the transmitter", row.PttTestResult);
        Assert.Contains("audio level", row.PttTestResult);
    }

    [Fact]
    public void A_TX_light_that_stays_off_lists_what_to_check()
    {
        var row = PortEditRow.New(1);
        row.PttAwaitingAnswer = true;

        row.PttNotSeenCommand.Execute(null);

        Assert.False(row.PttAwaitingAnswer);
        Assert.Contains("the serial port is the one the interface uses", row.PttTestResult);
        Assert.Contains("RTS, not DTR", row.PttTestResult);
        Assert.Contains("VOX", row.PttTestResult);
    }

    [Fact]
    public async Task No_PTT_method_gets_an_explanation_rather_than_a_key_up()
    {
        var setup = Setup();
        var row = PortEditRow.New(1);
        row.Kind = PortKind.SoundCard;
        row.PttMethod = "";

        await setup.TestPttCommand.ExecuteAsync(row);

        Assert.Contains("No PTT method is set", row.PttTestResult);
    }

    [Fact]
    public async Task Serial_PTT_with_no_port_asks_for_one_before_keying()
    {
        var setup = Setup();
        var row = PortEditRow.New(1);
        row.Kind = PortKind.SoundCard;
        row.PttMethod = "RTS";
        row.PttPort = "";

        await setup.TestPttCommand.ExecuteAsync(row);

        Assert.Contains("Name the serial port", row.PttTestResult);
    }

    /// <summary>
    /// The port test really opens the port. A loopback needs no hardware, so it
    /// is the one path a test machine can prove end to end.
    /// </summary>
    [Fact]
    public async Task Testing_a_loopback_port_opens_it_and_says_what_happened()
    {
        var setup = Setup();
        var row = PortEditRow.New(9);
        row.Id = "TEST";
        row.Kind = PortKind.Internal;

        await setup.TestPortCommand.ExecuteAsync(row);

        Assert.Contains("Opened:", row.TestResult);
        Assert.Contains("Nothing was transmitted", row.TestResult);
        Assert.False(row.IsTesting);
    }

    /// <summary>
    /// A serial port that is not there must report the reason, not throw.
    /// </summary>
    [Fact]
    public async Task Testing_a_port_that_cannot_open_reports_the_reason()
    {
        var setup = Setup();
        var row = PortEditRow.New(9);
        row.Id = "MISSING";
        row.Kind = PortKind.Serial;
        row.ComPort = "COM254";

        await setup.TestPortCommand.ExecuteAsync(row);

        Assert.Contains("Could not open", row.TestResult);
    }

    /// <summary>
    /// The soundcard test must use the path in the box, not the one last
    /// saved. Naming a binary that is not there fails at once and names the
    /// path the test tried, so no process is started.
    /// </summary>
    [Fact]
    public async Task Testing_a_soundcard_port_uses_the_Dire_Wolf_path_on_screen()
    {
        var setup = Setup(config => config.DireWolfPath = "direwolf");
        setup.DireWolfPath = @"C:\nowhere\typed-direwolf.exe";

        var row = PortEditRow.New(9);
        row.Id = "HF";
        row.Kind = PortKind.SoundCard;

        await setup.TestPortCommand.ExecuteAsync(row);

        Assert.Contains("Could not open", row.TestResult);
        Assert.Contains(@"C:\nowhere\typed-direwolf.exe", row.TestResult);
        Assert.False(row.IsTesting);
    }

    [Fact]
    public void A_port_warning_appears_on_the_row_for_that_port()
    {
        var hf = new PortConfig { PortNum = 3, Id = "hf", Type = "SOUNDCARD", PttMethod = "RTS" };
        hf.Diagnostics.Add(new ConfigDiagnostic(
            DiagnosticSeverity.Error, "Port 3 (hf) uses RTS PTT but has no PTTPORT."));

        var setup = Setup(config => config.Ports.Add(hf));

        PortEditRow row = Assert.Single(setup.Ports);

        Assert.True(row.HasValidation);
        Assert.Contains("no PTTPORT", row.Validation);
    }

    [Fact]
    public void A_port_with_no_problems_shows_no_warning()
    {
        // The band is named on purpose: a port with no band is a real warning
        // (it is treated as HF), and the row now shows the parser's own
        // diagnostics because the window edits a parsed copy of the config.
        var setup = Setup(config => config.Ports.Add(
            new PortConfig { PortNum = 1, Id = "vhf", Type = "ASYNC", Band = PortBand.VhfUhf }));

        Assert.False(Assert.Single(setup.Ports).HasValidation);
    }
}
