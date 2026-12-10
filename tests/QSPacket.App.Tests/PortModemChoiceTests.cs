using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The two weak-signal choices in the port editor: the modem (1200, 9600 or the
/// 300 baud HF packet modem) and IL2P. The combo boxes carry words, the config
/// carries numbers, so this is where the two must agree.
/// </summary>
public sealed class PortModemChoiceTests
{
    [Theory]
    [InlineData(1200, "1200 - AFSK, VHF and UHF")]
    [InlineData(9600, "9600 - FSK (G3RUH)")]
    [InlineData(300, "300 - HF packet, weak signal")]
    public void ModemSpeed_ShowsAndTakesTheWord(int speed, string label)
    {
        var row = new PortEditRow { ModemSpeed = speed };

        Assert.Equal(label, row.ModemSpeedText);

        row.ModemSpeedText = label;
        Assert.Equal(speed, row.ModemSpeed);
    }

    /// <summary>A speed the list does not know must not leave a half-set row.</summary>
    [Fact]
    public void ModemSpeed_AnUnknownWordFallsBackTo1200()
    {
        var row = new PortEditRow { ModemSpeed = 300 };

        row.ModemSpeedText = "some other modem";

        Assert.Equal(1200, row.ModemSpeed);
    }

    [Theory]
    [InlineData(0, "Off")]
    [InlineData(1, "On - recommended FEC")]
    [InlineData(2, "On - weaker, older FEC")]
    public void Il2p_ShowsAndTakesTheWord(int value, string label)
    {
        var row = new PortEditRow { Il2pTx = value };

        Assert.Equal(label, row.Il2pText);

        row.Il2pText = label;
        Assert.Equal(value, row.Il2pTx);
    }

    [Fact]
    public void ANewRow_IsAWeakSignalFreeVhfPort()
    {
        var row = PortEditRow.New(1);

        Assert.Equal(1200, row.ModemSpeed);
        Assert.Equal(0, row.Il2pTx);
    }

    /// <summary>
    /// The HF packet preset must set all three settings together: a port with
    /// the 300 baud modem but the VHF/UHF band would pass the licence check for
    /// the wrong band, and one without IL2P would be a plain AX.25 HF port.
    /// </summary>
    [Fact]
    public void TheHfPacketPreset_SetsModemIl2pAndBand()
    {
        var row = PortEditRow.NewWithPreset(2, PortEditRow.HfPacketPreset);

        Assert.Equal(300, row.ModemSpeed);
        Assert.Equal(1, row.Il2pTx);
        Assert.Equal(QSPacket.Core.Config.PortBand.Hf, row.Band);
        Assert.Equal(PortKind.SoundCard, row.Kind);

        var config = row.ToConfig();
        Assert.Equal("SOUNDCARD", config.Type);
        Assert.Equal(300, config.ModemSpeed);
        Assert.Equal(1, config.Il2pTx);
        Assert.Equal(QSPacket.Core.Config.PortBand.Hf, config.Band);
    }

    [Fact]
    public void TheStandardPreset_LeavesTheDefaultsAlone()
    {
        var row = PortEditRow.NewWithPreset(3, PortEditRow.PresetOptions[0]);

        Assert.Equal(1200, row.ModemSpeed);
        Assert.Equal(0, row.Il2pTx);
        Assert.Equal(QSPacket.Core.Config.PortBand.VhfUhf, row.Band);
        Assert.Equal(PortKind.Serial, row.Kind);
    }

    [Fact]
    public void TheRoundTripThroughConfigKeepsBothChoices()
    {
        var row = PortEditRow.From(new QSPacket.Core.Config.PortConfig
        {
            PortNum = 1,
            Type = "SOUNDCARD",
            ModemSpeed = 300,
            Il2pTx = 2,
        });

        Assert.Equal(300, row.ModemSpeed);
        Assert.Equal(2, row.Il2pTx);

        var back = row.ToConfig();
        Assert.Equal("SOUNDCARD", back.Type);
        Assert.Equal(300, back.ModemSpeed);
        Assert.Equal(2, back.Il2pTx);
    }
}
