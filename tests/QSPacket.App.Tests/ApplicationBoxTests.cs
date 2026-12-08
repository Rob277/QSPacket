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
    public void A_config_with_no_applications_shows_no_boxes()
    {
        var state = new NodeStateViewModel(new NodeRuntime());

        state.ApplyConfig(new QspacketConfig());

        Assert.False(state.HasApps);
        Assert.Empty(state.Apps);
    }
}
