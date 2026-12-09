using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The starting points a new sysop can pick: what they make, and what they
/// deliberately leave alone.
/// </summary>
public class StartPresetTests
{
    private static StartPreset Named(string name) =>
        Assert.Single(StartPreset.All.Where(preset => preset.Name == name));

    [Fact]
    public void The_bbs_preset_makes_one_vhf_port_and_a_bbs()
    {
        var config = new QspacketConfig();

        Named("Single VHF port and a BBS").Apply(config);

        var port = Assert.Single(config.Ports);
        Assert.Equal("ASYNC", port.Type);
        Assert.Equal("127.0.0.1", port.IpAddr);
        Assert.Equal(8001, port.TcpPort);
        Assert.Equal(PortBand.VhfUhf, port.Band);

        var app = Assert.Single(config.Applications);
        Assert.Equal("BBS", app.Alias);
    }

    [Fact]
    public void The_chat_preset_has_both_applications()
    {
        var config = new QspacketConfig();

        Named("Single VHF port, BBS and chat").Apply(config);

        Assert.Equal(new[] { "BBS", "CHAT" }, config.Applications.Select(app => app.Alias));
    }

    [Fact]
    public void The_rms_preset_turns_on_packet_winlink_only()
    {
        var config = new QspacketConfig();

        Named("Packet Winlink RMS on one port").Apply(config);

        Assert.True(config.WinlinkRmsEnabled);
        Assert.Equal(8774, config.RmsTelnetPort);
        Assert.Equal("127.0.0.1", config.RmsTelnetBind);

        // The CMS exchange is the one thing that reaches the internet, so it
        // stays the sysop's decision.
        Assert.Equal(0, config.CmsPollMinutes);
        Assert.Equal("RMS", Assert.Single(config.Applications).Alias);
    }

    [Fact]
    public void The_telnet_preset_opens_no_radio_port()
    {
        var config = new QspacketConfig();

        Named("Telnet console, no radio").Apply(config);

        Assert.Empty(config.Ports);
        Assert.True(config.TelnetEnabled);
        Assert.Equal(2323, config.TelnetPort);
        Assert.Equal("127.0.0.1", config.TelnetBind);
    }

    [Fact]
    public void A_preset_never_sets_a_callsign_locator_or_password()
    {
        var config = new QspacketConfig();

        Named("Single VHF port and a BBS").Apply(config);

        Assert.Equal("", config.NodeCall);
        Assert.Equal("", config.Locator);
        Assert.Equal("", config.SysopPassword);
        Assert.Equal("", Assert.Single(config.Applications).Callsign);
    }

    [Fact]
    public void Applications_take_the_sysops_call_and_not_a_new_one()
    {
        var config = new QspacketConfig
        {
            NodeCall = "w1xyz-7",
            Locator = "FN20",
            SysopPassword = "secret",
        };

        Named("Single VHF port, BBS and chat").Apply(config);

        Assert.Equal("w1xyz-7", config.NodeCall);
        Assert.Equal("FN20", config.Locator);
        Assert.Equal("secret", config.SysopPassword);

        Assert.Equal(new[] { "W1XYZ-1", "W1XYZ-4" }, config.Applications.Select(app => app.Callsign));
    }

    [Fact]
    public void Applying_twice_does_not_double_the_ports()
    {
        var config = new QspacketConfig();
        var preset = Named("Single VHF port and a BBS");

        preset.Apply(config);
        preset.Apply(config);

        Assert.Single(config.Ports);
        Assert.Single(config.Applications);
    }

    [Fact]
    public void A_preset_leaves_the_other_bridges_off()
    {
        var config = new QspacketConfig();

        Named("Single VHF port and a BBS").Apply(config);

        Assert.False(config.AprsIsGateEnabled);
        Assert.False(config.DxClusterEnabled);
        Assert.False(config.ArdopEnabled);
        Assert.False(config.SnmpEnabled);
        Assert.False(config.TelnetEnabled);
        Assert.False(config.NodeMapEnabled);
    }

    [Fact]
    public void Editing_a_node_does_not_edit_the_preset()
    {
        var preset = Named("Single VHF port and a BBS");
        var first = new QspacketConfig();
        var second = new QspacketConfig();

        preset.Apply(first);
        first.Ports[0].Id = "Changed";

        preset.Apply(second);

        Assert.Equal("VHF", second.Ports[0].Id);
    }

    [Theory]
    [InlineData("W1XYZ", 1, "W1XYZ-1")]
    [InlineData("w1xyz-7", 1, "W1XYZ-1")]
    [InlineData("W1XYZ", 0, "W1XYZ")]
    [InlineData("", 1, "")]
    public void The_suffix_replaces_an_old_one(string call, int ssid, string expected) =>
        Assert.Equal(expected, StartPreset.WithSsid(call, ssid));
}
