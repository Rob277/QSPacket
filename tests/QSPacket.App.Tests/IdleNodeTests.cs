using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// An application that is off says so once, and an empty node reads as idle
/// rather than as a list of separate problems.
/// </summary>
public class IdleNodeTests
{
    private static NodeStateViewModel Node(string status)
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
        state.Refresh();

        return state;
    }

    [Fact]
    public void An_application_that_is_off_says_off_instead_of_a_user_count()
    {
        Assert.Equal("off", Assert.Single(Node("not configured").Apps).DetailText);
    }

    [Fact]
    public void A_running_application_still_shows_its_user_count()
    {
        Assert.Equal("0 users", Assert.Single(Node("running").Apps).DetailText);
    }

    [Fact]
    public void A_faulted_application_says_why_it_is_not_up()
    {
        Assert.Equal("offline", Assert.Single(Node("offline").Apps).DetailText);
    }

    [Fact]
    public void An_empty_node_is_idle_and_says_so_once()
    {
        var state = Node("not configured");

        Assert.True(state.IsNodeIdle);
        Assert.Equal("Node idle: waiting for the first station heard.", state.NodeIdleText);
    }

    [Fact]
    public void A_node_with_something_in_a_table_is_not_idle()
    {
        var state = Node("not configured");

        state.Warnings.Add(new DiagnosticRow("Warning", "Something to read", "qspacket.cfg"));

        Assert.False(state.IsNodeIdle);
    }
}
