using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// What the Dashboard puts on screen. The arithmetic is covered in Core; these
/// tests are about what a fresh view model says before anything has happened,
/// what it says after one reading, and that the reading is replaced rather than
/// added to, because the panel describes now.
/// </summary>
public class DashboardViewTests
{
    private static DashboardSnapshot Snapshot(
        int up = 2, int total = 3, int sessions = 1, int nodes = 4, int routes = 5,
        int heard = 6, int held = 1, int pending = 2, int faults = 0) =>
        new(up, total, sessions, nodes, routes, heard, held, pending,
            30, 0, faults, "running", "Off");

    private static ActivityEntry Entry(int minute, int severity, string text) =>
        new(new DateTime(2026, 12, 9, 13, minute, 0), severity, text);

    private static ActivityRow Fault(string text) =>
        new("", "error", text, ActivityEntry.Error);

    [Fact]
    public void The_tiles_read_the_snapshot_as_words()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(Snapshot(), []);

        Assert.Equal("2 of 3 up", dashboard.PortsText);
        Assert.Equal("1 station connected", dashboard.SessionsText);
        Assert.Equal("4 nodes heard", dashboard.NodesText);
        Assert.Equal("5 routes", dashboard.RoutesText);
        Assert.Equal("1 held, 2 waiting", dashboard.MailText);
        Assert.Equal("in 30/min, out idle", dashboard.TrafficText);
        Assert.Equal("running", dashboard.RmsText);
        Assert.Equal("Off", dashboard.HfText);
    }

    [Fact]
    public void A_quiet_node_reads_as_words_and_not_zeros()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(DashboardSnapshot.Empty, []);

        Assert.Equal("no ports", dashboard.PortsText);
        Assert.Equal("no stations connected", dashboard.SessionsText);
        Assert.Equal("no nodes heard", dashboard.NodesText);
        Assert.Equal("no routes", dashboard.RoutesText);
        Assert.Equal("no mail held", dashboard.MailText);
        Assert.Equal("nothing to fix", dashboard.FaultsText);
        Assert.False(dashboard.HasActivity);
        Assert.False(dashboard.HasFaults);
        Assert.Equal("No outstanding faults.", dashboard.FaultsEmptyText);
        Assert.Equal("Nothing has happened yet.", dashboard.ActivityEmptyText);
    }

    [Fact]
    public void The_filter_narrows_the_activity_list()
    {
        var dashboard = new DashboardViewModel();
        dashboard.Refresh(Snapshot(), [
            Entry(3, ActivityEntry.Error, "the port stopped"),
            Entry(2, ActivityEntry.Warning, "the modem waited"),
            Entry(1, ActivityEntry.Info, "port 1 up"),
        ]);

        Assert.Equal(3, dashboard.Activity.Count);

        dashboard.SelectedFilter = "Warning and worse";

        Assert.Equal(2, dashboard.Activity.Count);
        Assert.Equal(["the port stopped", "the modem waited"], dashboard.Activity.Select(r => r.Text));

        dashboard.SelectedFilter = "Errors";

        Assert.Single(dashboard.Activity);
        Assert.Equal("the port stopped", dashboard.Activity[0].Text);
    }

    [Fact]
    public void The_fault_tile_counts_the_rows_below_it()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(Snapshot(faults: 2), [], [Fault("no call sign"), Fault("the model file is missing")]);

        Assert.Equal(2, dashboard.Faults.Count);
        Assert.Equal("2 faults", dashboard.FaultsText);
        Assert.True(dashboard.HasFaults);
    }

    [Fact]
    public void A_down_port_is_named_with_its_reason()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(Snapshot(), [], [], ["VHF (KISS refused)"]);

        Assert.True(dashboard.HasDownPorts);
        Assert.Equal("Down: VHF (KISS refused)", dashboard.DownText);
    }

    /// <summary>
    /// The panel's empty sentence and its rows come from one list, so a down
    /// port with no fault note cannot sit under "No outstanding faults.".
    /// </summary>
    [Fact]
    public void One_down_port_and_no_faults_does_not_read_as_nothing_to_fix()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(Snapshot(), [], [], ["UHF (serial device not found)"]);

        Assert.True(dashboard.HasFaults);
        Assert.Single(dashboard.Faults);
        Assert.Contains("UHF", dashboard.Faults[0].Text);
        Assert.Equal("1 fault", dashboard.FaultsText);
    }

    [Fact]
    public void A_down_port_named_in_a_fault_note_is_not_listed_twice()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(Snapshot(), [], [Fault("port UHF: serial device not found")],
            ["UHF (serial device not found)"]);

        Assert.Single(dashboard.Faults);
    }

    [Fact]
    public void A_reading_replaces_the_lists_instead_of_appending()
    {
        var dashboard = new DashboardViewModel();

        dashboard.Refresh(Snapshot(), [Entry(1, ActivityEntry.Info, "first")], [Fault("a fault")]);
        dashboard.Refresh(Snapshot(), [Entry(1, ActivityEntry.Info, "first")], [Fault("a fault")]);

        Assert.Single(dashboard.Activity);
        Assert.Single(dashboard.Faults);
    }

    [Fact]
    public void The_activity_list_is_newest_first()
    {
        var dashboard = new DashboardViewModel();
        dashboard.Refresh(Snapshot(), [
            Entry(1, ActivityEntry.Info, "oldest"),
            Entry(3, ActivityEntry.Info, "newest"),
            Entry(2, ActivityEntry.Info, "middle"),
        ]);

        Assert.Equal(["newest", "middle", "oldest"], dashboard.Activity.Select(r => r.Text));
    }

    [Fact]
    public void Show_warnings_does_nothing_when_no_window_wired_it()
    {
        var dashboard = new DashboardViewModel();

        dashboard.ShowWarningsCommand.Execute(null);

        Assert.NotNull(dashboard.ShowWarningsCommand);
    }

    [Fact]
    public void Asking_the_main_window_for_a_reading_before_the_node_runs_does_not_throw()
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(Path.GetTempPath(), "qspacket-dashboard-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        main.RefreshDashboard();

        Assert.False(main.Dashboard.HasActivity);
        Assert.Equal("no ports", main.Dashboard.PortsText);
    }
}
