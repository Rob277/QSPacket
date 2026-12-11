namespace QSPacket.Core.Notice;

/// <summary>What the one button on a suggestion does.</summary>
public enum AssistantAction
{
    /// <summary>Open the port's details on the dashboard.</summary>
    ShowPort,

    /// <summary>Open the log.</summary>
    ShowLog,

    /// <summary>Put one change in the confirmation bar. Nothing is written until it is confirmed.</summary>
    ProposeChange,

    /// <summary>A sentence only. No button, because there is nothing the window can open.</summary>
    Explain,
}

/// <summary>One port as the rules see it: state, reason, and the link that failed.</summary>
public sealed record AssistantPortFact(
    int PortNum, string Id, bool IsUp, string Reason, string FailedLink, int? TxDelay = null);

/// <summary>What the whole node looks like to the rules.</summary>
public sealed record AssistantNodeFact(
    TimeSpan SilentFor,
    int PortsUp,
    IReadOnlyList<DateTimeOffset>? ConnectFailures = null,
    bool LicenceCheckWithNoRecords = false);

/// <summary>
/// One suggestion: a sentence a person reads, and at most one button. The id is
/// stable for the condition, so the hourly guard can hold the same one back.
/// </summary>
public sealed record AssistantSuggestion(
    string Id,
    string Text,
    AssistantAction Action,
    int PortNum,
    string Directive = "",
    string OldValue = "",
    string NewValue = "")
{
    public string ActionLabel => Action switch
    {
        AssistantAction.ShowPort => "Show port",
        AssistantAction.ShowLog => "Show log",
        AssistantAction.Explain => "",
        _ => "Propose change",
    };
}

/// <summary>
/// Fixed rules over facts the node already has, so the assistant can speak
/// first without guessing.
/// <para>
/// No model is called here and nothing is changed: every rule reads a value the
/// node already recorded and writes one sentence. The rules only speak when the
/// state would matter to a sysop — a port down for a minute, a port flapping, or
/// a node that has not sent a frame for an hour — and each one is capped to once
/// an hour, so a fault that stays true does not talk every second.
/// </para>
/// <para>
/// The first reading of a port is a baseline, not news: starting the node with a
/// port already down must not look like a new fault.
/// </para>
/// </summary>
public sealed class AssistantRules
{
    /// <summary>How long a port must stay down before it is worth a sentence.</summary>
    public const int DownMinutes = 1;

    /// <summary>How many times a port must go down, within the window, to be flapping.</summary>
    public const int FlapCount = 3;

    public const int FlapWindowMinutes = 10;

    /// <summary>How long the same suggestion stays quiet.</summary>
    public const int RepeatMinutes = 60;

    /// <summary>How quiet the node must be before the silent-hour rule speaks.</summary>
    public const int SilentMinutes = 60;

    /// <summary>How many failed connects, within the window, are worth a sentence.</summary>
    public const int FailedConnectCount = 5;

    public const int FailedConnectWindowMinutes = 10;

    private readonly Dictionary<int, DateTimeOffset> _downSince = [];
    private readonly Dictionary<int, List<DateTimeOffset>> _downTimes = [];
    private readonly Dictionary<int, bool> _wasUp = [];
    private readonly Dictionary<string, DateTimeOffset> _shown = new(StringComparer.Ordinal);

    /// <summary>
    /// Returns the suggestions worth showing now. Call it on the same one-second
    /// tick as the rest of the dashboard readings.
    /// </summary>
    public IReadOnlyList<AssistantSuggestion> Evaluate(
        IReadOnlyList<AssistantPortFact> ports,
        AssistantNodeFact node,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(ports);

        var found = new List<AssistantSuggestion>();

        foreach (var port in ports)
        {
            // A port with TXDELAY 0 starts sending the moment it keys up. The
            // usual value at 1200 baud is 300 ms, and that is the single change
            // a rule may propose. Nothing is written: the suggestion goes into
            // the confirmation bar and waits for a yes. State does not matter
            // here, so this is checked before the up/down work.
            if (port.TxDelay == 0)
            {
                Add(found, now, $"port-txdelay-{port.PortNum}", new AssistantSuggestion(
                    $"port-txdelay-{port.PortNum}",
                    $"Port {Name(port)} has TXDELAY 0: the modem goes on the air with no key-up delay, " +
                    "so the start of each frame can be lost. The usual value at 1200 baud is 300.",
                    AssistantAction.ProposeChange,
                    port.PortNum,
                    "TXDELAY",
                    "0",
                    "300"));
            }

            bool firstReading = !_wasUp.TryGetValue(port.PortNum, out bool wasUp);
            _wasUp[port.PortNum] = port.IsUp;

            if (port.IsUp)
            {
                _downSince.Remove(port.PortNum);
                continue;
            }

            // A port already down at the first reading has no start time: count
            // from now, not from the beginning of time, and take no earlier
            // transition as a flap.
            if (!_downSince.ContainsKey(port.PortNum)) _downSince[port.PortNum] = now;

            if (!firstReading && wasUp) RecordDown(port.PortNum, now);

            DateTimeOffset since = _downSince[port.PortNum];
            double minutesDown = (now - since).TotalMinutes;

            if (minutesDown >= DownMinutes)
            {
                Add(found, now, $"port-down-{port.PortNum}", new AssistantSuggestion(
                    $"port-down-{port.PortNum}",
                    DownText(port, (int)minutesDown),
                    AssistantAction.ShowPort,
                    port.PortNum));
            }

            int recent = RecentDowns(port.PortNum, now);
            if (recent >= FlapCount)
            {
                Add(found, now, $"port-flap-{port.PortNum}", new AssistantSuggestion(
                    $"port-flap-{port.PortNum}",
                    $"Port {Name(port)} has gone down {recent} times in ten minutes. " +
                    "That usually means a cable that is not seated, or a modem program that keeps restarting.",
                    AssistantAction.ShowLog,
                    port.PortNum));
            }
        }

        int recentFailures = 0;

        if (node.ConnectFailures is { } failures)
        {
            TimeSpan window = TimeSpan.FromMinutes(FailedConnectWindowMinutes);

            foreach (var at in failures)
            {
                TimeSpan age = now - at;

                if (age >= TimeSpan.Zero && age <= window) recentFailures++;
            }
        }

        if (recentFailures >= FailedConnectCount)
        {
            Add(found, now, "connect-failures", new AssistantSuggestion(
                "connect-failures",
                $"{recentFailures} calls could not connect in the last ten minutes. That points at the modem " +
                "program or the far end, not at this node: check that it is running and that the port it " +
                "listens on is the one in Setup.",
                AssistantAction.ShowLog,
                0));
        }

        if (node.LicenceCheckWithNoRecords)
        {
            Add(found, now, "licence-empty", new AssistantSuggestion(
                "licence-empty",
                "A licence check was asked for while the licence database has no records, so no callsign " +
                "can be verified. Import a database in Setup → Callsigns; until then every lookup will fail.",
                AssistantAction.Explain,
                0));
        }

        if (node.PortsUp > 0 && node.SilentFor.TotalMinutes >= SilentMinutes)
        {
            Add(found, now, "silent-node", new AssistantSuggestion(
                "silent-node",
                "No port has sent a frame for an hour. If stations should be hearing this node, " +
                "check the audio level and the PTT line first: Setup has a Test PTT button for each soundcard port.",
                AssistantAction.ShowLog,
                0));
        }

        return found;
    }

    /// <summary>The sentence for a port that has been down for a while.</summary>
    public static string DownText(AssistantPortFact port, int minutes)
    {
        string reason = port.Reason.Trim().Length > 0
            ? port.Reason.Trim()
            : "the node gave no reason";

        string chain = port.FailedLink.Trim().Length > 0
            ? $" The link that failed is {port.FailedLink.Trim()}."
            : "";

        string time = minutes < 2 ? "a minute" : $"{minutes} minutes";

        return $"Port {Name(port)} has been down for {time}: {reason}.{chain}";
    }

    private static string Name(AssistantPortFact port) =>
        port.Id.Trim().Length > 0 ? port.Id.Trim() : port.PortNum.ToString();

    /// <summary>Adds one suggestion unless the same one spoke within the hour.</summary>
    private void Add(
        List<AssistantSuggestion> found, DateTimeOffset now, string id, AssistantSuggestion suggestion)
    {
        if (_shown.TryGetValue(id, out var when) &&
            (now - when).TotalMinutes < RepeatMinutes)
            return;

        _shown[id] = now;
        found.Add(suggestion);
    }

    private void RecordDown(int portNum, DateTimeOffset now)
    {
        if (!_downTimes.TryGetValue(portNum, out var times))
        {
            times = [];
            _downTimes[portNum] = times;
        }

        times.Add(now);

        DateTimeOffset cutoff = now.AddMinutes(-FlapWindowMinutes);
        times.RemoveAll(time => time < cutoff);
    }

    private int RecentDowns(int portNum, DateTimeOffset now)
    {
        if (!_downTimes.TryGetValue(portNum, out var times)) return 0;

        DateTimeOffset cutoff = now.AddMinutes(-FlapWindowMinutes);
        times.RemoveAll(time => time < cutoff);

        return times.Count;
    }
}
