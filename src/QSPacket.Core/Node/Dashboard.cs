using System.Globalization;

namespace QSPacket.Core.Node;

/// <summary>One reading of the frame counters, taken at a known time.</summary>
public readonly record struct FrameSample(DateTime At, long In, long Out);

/// <summary>
/// Frames in and out per minute over a rolling window.
/// <para>
/// A lifetime total tells a sysop nothing about now: a node that has been up for
/// a month shows a big number while the radio sits silent. This keeps the last
/// minute of counter readings and reports the change across it, so a quiet port
/// reads as quiet.
/// </para>
/// <para>
/// The window is closed from the newest sample backwards, and the rate is scaled
/// from the span actually covered, because samples do not arrive on the exact
/// second. One sample is not a rate: it reads zero rather than a guess.
/// </para>
/// </summary>
public sealed class TrafficRate
{
    private readonly List<FrameSample> _samples = [];
    private readonly TimeSpan _window;

    public TrafficRate(TimeSpan? window = null) => _window = window ?? TimeSpan.FromMinutes(1);

    public void Sample(DateTime at, long inFrames, long outFrames)
    {
        // A counter that went backwards means the node restarted; the old
        // readings describe a different run and would turn into a spike.
        if (_samples.Count > 0 && (inFrames < _samples[^1].In || outFrames < _samples[^1].Out))
        {
            _samples.Clear();
        }

        _samples.Add(new FrameSample(at, inFrames, outFrames));

        DateTime oldest = at - _window;
        int drop = _samples.FindIndex(s => s.At >= oldest);
        if (drop > 0)
        {
            _samples.RemoveRange(0, drop);
        }
    }

    public double FramesInPerMinute => RatePerMinute(s => s.In);

    public double FramesOutPerMinute => RatePerMinute(s => s.Out);

    private double RatePerMinute(Func<FrameSample, long> counter)
    {
        if (_samples.Count < 2)
        {
            return 0;
        }

        TimeSpan span = _samples[^1].At - _samples[0].At;
        if (span <= TimeSpan.Zero)
        {
            return 0;
        }

        long delta = counter(_samples[^1]) - counter(_samples[0]);
        return delta / span.TotalMinutes;
    }
}

/// <summary>How much of the activity list to show.</summary>
public enum ActivityFilter
{
    All,
    WarningAndWorse,
    Errors,
}

/// <summary>One line of the activity list, as the dashboard shows it.</summary>
public sealed record ActivityEntry(DateTime At, int Severity, string Text)
{
    public const int Info = 0;
    public const int Warning = 1;
    public const int Error = 2;
}

/// <summary>
/// A finished row: the time has already been turned into text.
/// <para>
/// A row may carry one action, named and keyed the way the palette and the
/// Setup menu name a screen. A fault a sysop can fix from here says how; a row
/// with nothing to do leaves both empty and draws no button.
/// </para>
/// </summary>
public sealed record ActivityRow(
    string Time,
    string Severity,
    string Text,
    int Level,
    string ActionLabel = "",
    string ActionKey = "",
    string Title = "")
{
    /// <summary>True when the row can say how to get at the cause.</summary>
    public bool HasAction => ActionLabel.Length > 0;

    /// <summary>
    /// True when the row leads with a heading. A fault that is only a sentence
    /// needs none; a condition with a name, such as safe mode, leads with it, so
    /// the row can be found without reading the sentence.
    /// </summary>
    public bool HasTitle => Title.Length > 0;
}

/// <summary>Builds the recent activity list from the node's log.</summary>
public static class RecentActivity
{
    public const int DefaultCap = 200;

    /// <summary>
    /// The newest rows first, filtered by severity, capped.
    /// <para>
    /// Newest first because the question is "what just happened", and capped
    /// because an unbounded list is a memory leak with a scrollbar.
    /// </para>
    /// </summary>
    public static IReadOnlyList<ActivityRow> Render(
        IEnumerable<ActivityEntry> entries,
        ActivityFilter filter = ActivityFilter.All,
        int cap = DefaultCap)
    {
        int floor = filter switch
        {
            ActivityFilter.WarningAndWorse => ActivityEntry.Warning,
            ActivityFilter.Errors => ActivityEntry.Error,
            _ => ActivityEntry.Info,
        };

        return entries
            .Where(e => e.Severity >= floor)
            .OrderByDescending(e => e.At)
            .Take(cap)
            .Select(e => new ActivityRow(
                e.At.ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                SeverityWord(e.Severity),
                e.Text,
                e.Severity))
            .ToList();
    }

    public static string SeverityWord(int severity) => severity switch
    {
        >= ActivityEntry.Error => "error",
        ActivityEntry.Warning => "warning",
        _ => "info",
    };
}

/// <summary>
/// The numbers on the dashboard, already turned into words a person reads.
/// <para>
/// Formatting lives here rather than in the view model so the sentences are
/// covered by tests: "0 of 3 up" and "3 of 3 up" must never look the same on a
/// screen read from across the room.
/// </para>
/// </summary>
public sealed record DashboardSnapshot(
    int PortsUp,
    int PortsTotal,
    int Sessions,
    int Nodes,
    int Routes,
    int Heard,
    int MailHeld,
    int MailPending,
    double FramesInPerMinute,
    double FramesOutPerMinute,
    int Faults,
    string RmsState,
    string HfState)
{
    public static readonly DashboardSnapshot Empty = new(
        0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "not running", "off");

    public string PortsText => PortsTotal == 0
        ? "no ports"
        : $"{PortsUp} of {PortsTotal} up";

    public string SessionsText => Sessions switch
    {
        0 => "no stations connected",
        1 => "1 station connected",
        _ => $"{Sessions} stations connected",
    };

    public string NodesText => Nodes switch
    {
        0 => "no nodes heard",
        1 => "1 node heard",
        _ => $"{Nodes} nodes heard",
    };

    public string RoutesText => Routes == 0 ? "no routes" : $"{Routes} routes";

    public string MailText => (MailHeld, MailPending) switch
    {
        (0, 0) => "no mail held",
        (var held, 0) => $"{held} held",
        (0, var pending) => $"{pending} waiting to go",
        var (held, pending) => $"{held} held, {pending} waiting",
    };

    public string TrafficText =>
        $"in {RateText(FramesInPerMinute)}, out {RateText(FramesOutPerMinute)}";

    public string FaultsText => FaultsWord(Faults);

    /// <summary>
    /// The fault count in words, for a caller that holds its own list of faults
    /// rather than a snapshot: the Dashboard shows the rows, so the count and the
    /// rows must come from the same place.
    /// </summary>
    public static string FaultsWord(int faults) => faults switch
    {
        0 => "nothing to fix",
        1 => "1 fault",
        _ => $"{faults} faults",
    };

    public bool IsHealthy => Faults == 0 && PortsTotal > 0 && PortsUp == PortsTotal;

    /// <summary>
    /// A rate in words: per second while it is fast enough to read that way,
    /// per minute when it is a trickle, and "idle" when it is nothing.
    /// </summary>
    public static string RateText(double perMinute)
    {
        if (perMinute <= 0)
        {
            return "idle";
        }

        double perSecond = perMinute / 60.0;
        return perSecond >= 1
            ? perSecond.ToString("0.0", CultureInfo.InvariantCulture) + "/s"
            : Math.Round(perMinute).ToString("0", CultureInfo.InvariantCulture) + "/min";
    }
}
