using System.Globalization;
using Avalonia.Media;
using QSPacket.App.Converters;
using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A lamp has three meanings, and each one has its own colour. Red is kept for
/// a fault, so a thing that is simply switched off must not borrow it.
/// </summary>
public class LampStateTests
{
    private static Color ColourOf(LampState state) =>
        Assert.IsAssignableFrom<ISolidColorBrush>(
            new StateBrushConverter().Convert(state, typeof(IBrush), null, CultureInfo.InvariantCulture)).Color;

    [Fact]
    public void Off_maps_to_the_muted_brush()
    {
        Assert.Equal(Color.Parse("#8A9199"), ColourOf(LampState.Off));
    }

    [Fact]
    public void Up_maps_to_the_up_brush()
    {
        Assert.Equal(Color.Parse("#5FB878"), ColourOf(LampState.Up));
    }

    [Fact]
    public void Fault_maps_to_the_down_brush()
    {
        Assert.Equal(Color.Parse("#D16B6B"), ColourOf(LampState.Fault));
    }

    [Fact]
    public void An_inactive_port_is_off_grey_not_a_fault()
    {
        var (runtime, state) = Ports(
            up: false, reason: null);

        var row = Assert.Single(state.Ports);

        Assert.False(runtime.FindPort(1)!.IsActive);
        Assert.Equal(LampState.Off, row.Lamp);
    }

    [Fact]
    public void A_port_that_failed_to_start_stays_red()
    {
        var (_, state) = Ports(up: false, reason: "KISS host did not answer");

        Assert.Equal(LampState.Fault, Assert.Single(state.Ports).Lamp);
    }

    [Fact]
    public void An_up_lamp_is_filled_and_a_resting_lamp_is_a_ring()
    {
        var fill = new StateFillConverter();

        Assert.Equal(Color.Parse("#5FB878"), Assert.IsAssignableFrom<ISolidColorBrush>(fill.Convert(LampState.Up, typeof(IBrush), null, CultureInfo.InvariantCulture)).Color);
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(fill.Convert(LampState.Off, typeof(IBrush), null, CultureInfo.InvariantCulture)).Color.A);
        Assert.Equal(0, Assert.IsAssignableFrom<ISolidColorBrush>(fill.Convert(LampState.Fault, typeof(IBrush), null, CultureInfo.InvariantCulture)).Color.A);
    }

    [Fact]
    public void An_up_port_is_green()
    {
        var (_, state) = Ports(up: true, reason: null);

        Assert.Equal(LampState.Up, Assert.Single(state.Ports).Lamp);
    }

    [Fact]
    public void An_application_that_is_switched_off_is_grey()
    {
        var state = Apps("not configured");

        Assert.Equal(LampState.Off, Assert.Single(state.Apps).Lamp);
    }

    [Fact]
    public void A_running_application_is_green()
    {
        var state = Apps("running");

        Assert.Equal(LampState.Up, Assert.Single(state.Apps).Lamp);
    }

    [Fact]
    public void An_application_the_gateway_gave_up_on_is_red()
    {
        var state = Apps("offline");

        Assert.Equal(LampState.Fault, Assert.Single(state.Apps).Lamp);
    }

    [Fact]
    public void The_node_lamp_is_grey_until_the_node_runs()
    {
        var main = new MainWindowViewModel();

        Assert.Equal(LampState.Off, main.NodeLamp);
    }

    [Fact]
    public void The_hf_lamp_is_grey_when_the_gateway_is_off_and_red_when_it_failed()
    {
        var main = new MainWindowViewModel();

        main.HfState = "Off";
        Assert.Equal(LampState.Off, main.HfLamp);

        main.HfState = "Offline: the modem did not answer";
        Assert.Equal(LampState.Fault, main.HfLamp);

        main.HfIsLive = true;
        Assert.Equal(LampState.Up, main.HfLamp);
    }

    private static (NodeRuntime Runtime, NodeStateViewModel State) Ports(bool up, string? reason)
    {
        var runtime = new NodeRuntime();
        var config = new QspacketConfig();
        config.Ports.Add(new PortConfig { PortNum = 1, Id = "VHF", Type = "KISS", TcpPort = 8001 });
        runtime.ApplyPortConfig(config.Ports);
        runtime.SetPortState(1, active: up, reason: reason);

        var state = new NodeStateViewModel(runtime);
        state.ApplyConfig(config);
        state.Refresh();

        return (runtime, state);
    }

    private static NodeStateViewModel Apps(string status)
    {
        var config = new QspacketConfig
        {
            Applications = [new ApplicationConfig { ApplNum = 1, Callsign = "GB7TST-1", Alias = "CHAT" }],
        };

        var state = new NodeStateViewModel(new NodeRuntime())
        {
            AppStatusProvider = _ => status,
        };

        state.ApplyConfig(config);

        return state;
    }
}
