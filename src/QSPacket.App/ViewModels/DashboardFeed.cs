using System.Globalization;
using QSPacket.Core.Config;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The numbers a Dashboard refresh needs that do not come from the table state.
/// </summary>
public sealed record DashboardReadings(
    int Sessions,
    int MailHeld,
    int MailPending,
    string RmsState,
    string HfState,
    IReadOnlyList<string> FaultNotes,
    IReadOnlyList<ServiceLine>? Services = null,
    IReadOnlyList<ActivityRow>? Warnings = null);

/// <summary>
/// Takes the readings the Dashboard and the port details panel need, once a second.
/// <para>
/// This lives outside the window view model because it is arithmetic and
/// formatting, not window wiring: the rate samplers are stateful, so they need
/// one owner, and the snapshot is built here so a test can ask for it without a
/// window. Nothing here waits on a port, a station or the internet.
/// </para>
/// </summary>
public sealed class DashboardFeed
{
    /// <summary>The reading behind the traffic rate: the last minute of counters.</summary>
    private readonly TrafficRate _traffic = new();

    /// <summary>One rate sampler per port, for the details panel.</summary>
    private readonly Dictionary<int, TrafficRate> _portRates = [];

    /// <summary>One traffic line per port, for the port card.</summary>
    private readonly Dictionary<int, PortSparkline> _portSpark = [];

    /// <summary>Samples the per-port counters and the whole-node counters.</summary>
    public void SampleRates(IReadOnlyList<PortStatus> ports, long totalRx, long totalTx, DateTime now)
    {
        _traffic.Sample(now, totalRx, totalTx);

        foreach (var port in ports)
        {
            if (!_portRates.TryGetValue(port.PortNum, out var rate))
            {
                rate = new TrafficRate();
                _portRates[port.PortNum] = rate;
            }

            rate.Sample(now, port.FramesRx, port.FramesTx);

            if (!_portSpark.TryGetValue(port.PortNum, out var spark))
            {
                spark = new PortSparkline();
                _portSpark[port.PortNum] = spark;
            }

            spark.Sample(now, port.FramesRx, port.FramesTx);
        }
    }

    /// <summary>The traffic line for one port, or null before its first sample.</summary>
    public PortSparkline? SparkFor(int portNum) =>
        _portSpark.TryGetValue(portNum, out var spark) ? spark : null;

    /// <summary>The rates for one port, or null when it has not been sampled yet.</summary>
    public TrafficRate? RateFor(int portNum) =>
        _portRates.TryGetValue(portNum, out var rate) ? rate : null;

    /// <summary>
    /// Builds one reading of the dashboard and hands it to the view model.
    /// Faults are built before the snapshot because the tile counts the rows on
    /// screen, not a number kept somewhere else.
    /// </summary>
    public void Refresh(
        DashboardViewModel dashboard,
        NodeStateViewModel state,
        DashboardReadings readings)
    {
        var faults = new List<ActivityRow>();

        foreach (string note in readings.FaultNotes)
        {
            faults.Add(new ActivityRow("", "error", note, ActivityEntry.Error));
        }

        // A readiness warning, such as a node with no ports, joins the same
        // list. It comes from the checks the Dashboard shows, so the row and the
        // card cannot disagree, and it carries its own way to fix it.
        foreach (var row in readings.Warnings ?? [])
        {
            faults.Add(row);
        }

        // Every warning joins the one Attention list, not only the errors: a
        // configuration warning is exactly what a sysop is being asked to read
        // before it becomes a fault. Its word and its dot keep the severity.
        foreach (var row in state.Warnings)
        {
            string text = row.Where.Length == 0 ? row.Message : $"{row.Message} ({row.Where})";
            bool isError = row.Severity == "Error";
            faults.Add(new ActivityRow(
                "",
                isError ? "error" : "warning",
                text,
                isError ? ActivityEntry.Error : ActivityEntry.Warning));
        }

        // A gateway service that failed says so in the same list. Its state
        // sentence is already the reason, so the row needs no second wording,
        // and it carries the one action that opens the settings that fix it.
        MergeServiceFaults(faults, readings.Services);

        var snapshot = new DashboardSnapshot(
            PortsUp: state.PortsUp,
            PortsTotal: state.PortsTotal,
            Sessions: readings.Sessions,
            Nodes: state.NodeCount,
            Routes: state.RouteCount,
            Heard: state.MheardCount,
            MailHeld: readings.MailHeld,
            MailPending: readings.MailPending,
            FramesInPerMinute: _traffic.FramesInPerMinute,
            FramesOutPerMinute: _traffic.FramesOutPerMinute,
            Faults: faults.Count,
            RmsState: readings.RmsState,
            HfState: readings.HfState);

        // The rows carry a time of day only, like the console. The date is added
        // back here so the list sorts across midnight as well as within a day.
        var activity = new List<ActivityEntry>(state.RuntimeEvents.Count);
        foreach (var entry in state.RuntimeEvents)
        {
            activity.Add(new ActivityEntry(
                DateTime.Today + ParseClock(entry.Time),
                entry.Severity switch
                {
                    "ERROR" => ActivityEntry.Error,
                    "WARNING" => ActivityEntry.Warning,
                    _ => ActivityEntry.Info,
                },
                entry.Category.Length == 0 ? entry.Message : $"{entry.Category}: {entry.Message}"));
        }

        var down = state.Ports
            .Where(port => !port.IsActive)
            .Select(port => port.StatusMessage.Length == 0
                ? port.Id
                : $"{port.Id} ({port.StatusMessage})")
            .ToList();

        dashboard.Refresh(snapshot, activity, faults, down);
    }

    /// <summary>
    /// The Attention rows for the gateway services that failed.
    /// <para>
    /// A failure is often logged as an error note as well. The note and the
    /// service row are the same fact, so the log's row keeps its place and
    /// takes the action, rather than the list showing the sentence twice.
    /// </para>
    /// </summary>
    public static List<ActivityRow> ServiceFaults(IReadOnlyList<ServiceLine>? services)
    {
        var rows = new List<ActivityRow>();

        foreach (var service in services ?? [])
        {
            if (!service.IsFault) continue;

            rows.Add(new ActivityRow(
                "",
                "error",
                service.Sentence.Length > 0 ? service.Sentence : $"{service.Name} has failed.",
                ActivityEntry.Error,
                service.ActionLabel,
                service.ActionKey));
        }

        return rows;
    }

    /// <summary>
    /// Adds the service rows to the list, merging a row that repeats a note the
    /// node already logged. That way one fault is one line, with the action.
    /// </summary>
    public static void MergeServiceFaults(List<ActivityRow> faults, IReadOnlyList<ServiceLine>? services)
    {
        foreach (var row in ServiceFaults(services))
        {
            int at = faults.FindIndex(existing => existing.Text == row.Text);

            if (at >= 0) faults[at] = faults[at] with { ActionLabel = row.ActionLabel, ActionKey = row.ActionKey };
            else faults.Add(row);
        }
    }

    private static TimeSpan ParseClock(string text) =>
        TimeSpan.TryParseExact(text, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out TimeSpan time)
            ? time
            : TimeSpan.Zero;
}
