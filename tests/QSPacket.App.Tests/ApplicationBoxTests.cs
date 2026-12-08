using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

public class ApplicationBoxTests
{
    private static QspacketConfig WithApplications() => new()
    {
        Applications =
        [
            new ApplicationConfig { ApplNum = 2, Callsign = "GB7TST-2", Alias = "BBS" },
            new ApplicationConfig { ApplNum = 1, Callsign = "GB7TST-1", Alias = "CHAT" },
        ],
    };

    [Fact]
    public void One_box_per_configured_application_in_appl_number_order()
    {
        var state = new NodeStateViewModel(new NodeRuntime())
        {
            AppStatusProvider = alias => alias == "BBS" ? "running" : "alias only",
        };

        state.ApplyConfig(WithApplications());

        Assert.True(state.HasApps);
        Assert.Equal(["CHAT", "BBS"], state.Apps.Select(a => a.Alias));
        Assert.Equal("GB7TST-2", state.Apps[1].Callsign);
        Assert.Equal("running", state.Apps[1].Status);
        Assert.Equal("alias only", state.Apps[0].Status);
    }

    [Fact]
    public void A_box_counts_the_users_in_its_own_application()
    {
        var runtime = new NodeRuntime();

        // Seeded before the view model exists. Adding a user raises the
        // runtime's change event, and the view model answers that by touching the
        // UI dispatcher — which must not be created from a test thread, or the
        // headless UI session cannot own it afterwards.
        runtime.AddUser(new UserSession { Call = "W1ABC", Mode = "BBS" });

        var state = new NodeStateViewModel(runtime);
        state.ApplyConfig(WithApplications());

        Assert.Equal("1 user", state.Apps[1].UsersText);
        Assert.Equal("0 users", state.Apps[0].UsersText);
    }

    [Fact]
    public void A_command_only_box_has_no_callsign_but_still_lights_up()
    {
        var config = new QspacketConfig
        {
            Applications =
            [
                // The callsign is stale, left from when this slot answered on
                // an SSID. The box must not show an address nothing answers.
                new ApplicationConfig
                {
                    ApplNum = 4, Callsign = "GB7TST-10", Alias = "DX",
                    AnswersOnSsid = false,
                },
            ],
        };

        var state = new NodeStateViewModel(new NodeRuntime())
        {
            AppStatusProvider = _ => "node command",
        };

        state.ApplyConfig(config);

        Assert.Equal("", state.Apps[0].Callsign);

        // It is still offered, just not on an address: the lamp is lit.
        Assert.True(state.Apps[0].IsLive);
    }

    [Fact]
    public void A_box_that_is_not_being_served_has_a_dark_lamp()
    {
        var state = new NodeStateViewModel(new NodeRuntime())
        {
            AppStatusProvider = _ => "not configured",
        };

        state.ApplyConfig(WithApplications());

        Assert.All(state.Apps, a => Assert.False(a.IsLive));
    }

    [Fact]
    public void A_config_with_no_applications_shows_no_boxes()
    {
        var state = new NodeStateViewModel(new NodeRuntime());

        state.ApplyConfig(new QspacketConfig());

        Assert.False(state.HasApps);
        Assert.Empty(state.Apps);
    }
}
