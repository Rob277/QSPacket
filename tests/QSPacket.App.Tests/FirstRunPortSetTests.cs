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
