using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A configuration written out and read back, which is how the app makes a copy:
/// the setup window edits one, the preview builds one and the diff compares two.
/// A copy that quietly loses a port would make the window edit a smaller node.
/// </summary>
public sealed class ConfigCopyTests
{
    private static QspacketConfig RoundTrip(QspacketConfig config)
    {
        var parser = new ConfigParser();
        return parser.Parse(parser.Serialize(config));
    }

    [Fact]
    public void The_identity_and_a_port_survive()
    {
        var config = new QspacketConfig
        {
            NodeCall = "W1ABC-7",
            NodeAlias = "ALPHA",
            Locator = "FN20aa",
        };

        config.Ports.Add(new PortConfig
        {
            PortNum = 1,
            Id = "2m",
            Type = "SOUNDCARD",
            Protocol = "KISS",
            Band = PortBand.VhfUhf,
        });

        QspacketConfig copy = RoundTrip(config);

        Assert.Equal("W1ABC-7", copy.NodeCall);
        Assert.Equal("ALPHA", copy.NodeAlias);
        Assert.Equal("FN20aa", copy.Locator);

        PortConfig port = Assert.Single(copy.Ports);
        Assert.Equal(1, port.PortNum);
        Assert.Equal("2m", port.Id);
        Assert.Equal("SOUNDCARD", port.Type);
        Assert.Equal(PortBand.VhfUhf, port.Band);
    }

    /// <summary>
    /// A first-run config is written canonically, and a path typed in the
    /// wizard was dropped there: the copy had no Dire Wolf, so a soundcard port
    /// could not start on the next run.
    /// </summary>
    [Fact]
    public void A_named_Dire_Wolf_program_survives()
    {
        var config = new QspacketConfig { DireWolfPath = @"C:\Program Files\Dire Wolf\direwolf.exe" };

        Assert.Equal(
            @"C:\Program Files\Dire Wolf\direwolf.exe",
            RoundTrip(config).DireWolfPath);

        // The default name is on PATH, so it is not written and comes back.
        Assert.Equal("direwolf", RoundTrip(new QspacketConfig()).DireWolfPath);
    }
}
