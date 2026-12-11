using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The wizard's "Start with" choice: a whole port list, or nothing. Choosing a
/// set replaces the list, and "From scratch" leaves the current rows alone.
/// </summary>
public sealed class FirstRunPortSetTests
{
    private static SetupWizardViewModel Wizard()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-port-set-" + Guid.NewGuid().ToString("N") + ".cfg"),
        };

        main.Config.NodeCall = "GB7TST-7";
        return new SetupWizardViewModel(main);
    }

    // -------------------------------------------------------- the radio page

    [Fact]
    public void TheRadioPageComesBeforePortsAndOffersFiveAnswers()
    {
        Assert.Equal(
            ["Station", "Radio", "Ports", "Network", "Callsigns", "Assistant", "Review"],
            SetupWizardViewModel.PageTitles);

        Assert.Equal(5, SetupWizardViewModel.HardwareChoices.Count);
    }

    [Fact]
    public void A_soundcard_answer_makes_a_Dire_Wolf_port()
    {
        var wizard = Wizard();

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[0]);

        var row = Assert.Single(wizard.Ports);
        Assert.Equal(PortKind.SoundCard, row.Kind);
        Assert.Equal(1200, row.ModemSpeed);
        Assert.Equal(PortBand.VhfUhf, row.Band);
        Assert.Contains("Dire Wolf", wizard.HardwareLine);
    }

    [Fact]
    public void A_TNC_answer_makes_a_serial_port()
    {
        var wizard = Wizard();

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[1]);

        var row = Assert.Single(wizard.Ports);
        Assert.Equal(PortKind.Serial, row.Kind);
        Assert.Equal(9600, row.BaudRate);
    }

    [Fact]
    public void A_modem_program_answer_uses_the_usual_KISS_port()
    {
        var wizard = Wizard();

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[2]);

        var row = Assert.Single(wizard.Ports);
        Assert.Equal(PortKind.Tcp, row.Kind);
        Assert.Equal(8001, row.TcpPort);
    }

    [Fact]
    public void A_Mercury_answer_uses_its_control_and_data_ports_on_HF()
    {
        var wizard = Wizard();

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[3]);

        var row = Assert.Single(wizard.Ports);
        Assert.Equal(PortKind.VARA, row.Kind);
        Assert.Equal(8300, row.TcpPort);
        Assert.Equal(8301, row.VaraDataPort);
        Assert.Equal(PortBand.Hf, row.Band);
    }

    [Fact]
    public void No_radio_makes_a_loopback_port()
    {
        var wizard = Wizard();

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[4]);

        var row = Assert.Single(wizard.Ports);
        Assert.Equal(PortKind.Internal, row.Kind);
        Assert.Equal("TEST", row.Id);
        Assert.Contains("loopback", wizard.HardwareLine);
    }

    [Fact]
    public void A_second_answer_changes_the_port_it_made()
    {
        var wizard = Wizard();

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[0]);
        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[4]);

        var row = Assert.Single(wizard.Ports);
        Assert.Equal(PortKind.Internal, row.Kind);
    }

    [Fact]
    public void The_answer_never_replaces_a_port_the_sysop_made()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-radio-page-" + Guid.NewGuid().ToString("N") + ".cfg"),
        };

        main.Config.NodeCall = "GB7TST-7";
        main.Config.Ports.Add(new PortConfig { PortNum = 1, Id = "MINE", Type = "ASYNC" });

        var wizard = new SetupWizardViewModel(main);

        wizard.ChooseHardwareCommand.Execute(SetupWizardViewModel.HardwareChoices[0]);

        Assert.Equal(2, wizard.Ports.Count);
        Assert.Equal("MINE", wizard.Ports[0].Id);
        Assert.Equal(PortKind.SoundCard, wizard.Ports[1].Kind);
    }

    [Fact]
    public void TheHfSetFillsPortsThreeToSix()
    {
        var wizard = Wizard();
        wizard.AddPortCommand.Execute(null);

        wizard.NewPortSet = "HF set (4 ports)";

        Assert.Equal(new[] { 3, 4, 5, 6 }, wizard.Ports.Select(row => row.PortNum).ToArray());
        Assert.Equal(PortKind.SoundCard, wizard.Ports[0].Kind);
        Assert.Equal(PortKind.VARA, wizard.Ports[2].Kind);
        Assert.Equal("MERCURY", wizard.Ports[2].VaraProgram);
        Assert.Equal(8300, wizard.Ports[2].TcpPort);
        Assert.Equal("DATA2G", wizard.Ports[3].VaraProgram);
        Assert.Equal(PortBand.Hf, wizard.Ports[3].Band);
        Assert.Same(wizard.Ports[0], wizard.SelectedPort);
        Assert.True(wizard.HasPortSetMessage);
    }

    [Fact]
    public void TheBothSetIsSixPortsAndTheVhfSetIsTwo()
    {
        var wizard = Wizard();

        wizard.NewPortSet = "Both sets (6 ports)";
        Assert.Equal(6, wizard.Ports.Count);

        wizard.NewPortSet = "VHF set (2 ports)";
        Assert.Equal(2, wizard.Ports.Count);
        Assert.All(wizard.Ports, row => Assert.Equal(PortBand.VhfUhf, row.Band));
    }

    [Fact]
    public void TheStepperNamesThePagesAndMarksTheCurrentOne()
    {
        var wizard = Wizard();

        Assert.Equal(SetupWizardViewModel.PageTitles, wizard.Steps.Select(step => step.Name));
        Assert.True(wizard.Steps[0].IsCurrent);
        Assert.Equal("AccentBrush", wizard.Steps[0].Brush);
        Assert.False(wizard.ShowMore, "the optional settings start folded away");
    }

    /// <summary>
    /// A page that blocks Next says why beside the field, not only in the footer.
    /// This is the same promise SetupValidationTests makes for Setup.
    /// </summary>
    [Fact]
    public void TheFieldThatBlocksNextSaysWhy()
    {
        var wizard = Wizard();
        wizard.NodeCall = "";

        Assert.Contains("callsign", wizard.NodeCallProblem);

        wizard.NextCommand.Execute(null);
        Assert.Equal(0, wizard.CurrentPage);

        wizard.NodeCall = "GB7TST-7";
        wizard.NodeAlias = "TOOLONG";

        Assert.Contains("alias", wizard.NodeAliasProblem);

        wizard.NodeAlias = "NODE";
        wizard.NextCommand.Execute(null);

        Assert.Equal(1, wizard.CurrentPage);
        Assert.Equal("", wizard.NodeCallProblem);
    }

    [Fact]
    public void FromScratchChangesNothing()
    {
        var wizard = Wizard();
        wizard.AddPortCommand.Execute(null);

        int before = wizard.Ports.Count;
        wizard.NewPortSet = "From scratch";

        Assert.Equal(before, wizard.Ports.Count);
        Assert.False(wizard.HasPortSetMessage);
    }
}
