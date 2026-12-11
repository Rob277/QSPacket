namespace QSPacket.Core.Node;

/// <summary>What one check found.</summary>
public enum CheckState
{
    /// <summary>The node is right here, in the sysop's terms.</summary>
    Good,

    /// <summary>Something will not work until the sysop acts.</summary>
    Problem,

    /// <summary>Worth knowing, but not a fault: a switch that is off on purpose.</summary>
    Note,
}

/// <summary>One line of the check: what was looked at and what was found.</summary>
public sealed record CheckItem(CheckState State, string Text)
{
    /// <summary>The word a console reader sees first, so the result reads in one pass.</summary>
    public string Mark => State switch
    {
        CheckState.Good => "ok  ",
        CheckState.Problem => "FAIL",
        _ => "--  ",
    };

    public string Line => $"{Mark} {Text}";
}

/// <summary>One port as the check sees it.</summary>
public sealed record CheckPort(
    int PortNum,
    string Id,
    bool IsUp,
    string Reason,
    string Advice,
    bool IsSoundcard,
    string PttMethod,
    string AudioDevice);

/// <summary>Everything the check may look at. Plain values, so a test needs no node.</summary>
public sealed record CheckFacts(
    string Callsign,
    IReadOnlyList<CheckPort> Ports,
    bool LicenceLoaded,
    int LicenceRecords,
    bool AssistantEnabled,
    bool AssistantModelMissing);

/// <summary>
/// Answers the one question a new sysop cannot answer from a dashboard of
/// counters: "is this node ready?".
/// <para>
/// It reads facts the node already has and writes one line for each. It runs
/// nothing and keys nothing: it opens no port, makes no call and sends no frame,
/// so pressing the button can be undone by simply not reading it. Every line
/// names the place in the window where the fix lives, in the words the window
/// uses there.
/// </para>
/// </summary>
public sealed record CheckReport(IReadOnlyList<CheckItem> Items)
{
    public int Problems => Items.Count(item => item.State == CheckState.Problem);

    /// <summary>Every line with its mark, ready for the console.</summary>
    public IReadOnlyList<string> Lines => Items.Select(item => item.Line).ToList();

    /// <summary>The one sentence under the list.</summary>
    public string Summary => Problems == 0
        ? $"All {Items.Count} checks passed. This node is ready for a station to connect."
        : $"{Problems} of {Items.Count} checks need you: fix the lines marked FAIL, then check again.";

    /// <summary>Builds the report from the facts, worst problems first.</summary>
    public static CheckReport Build(CheckFacts facts)
    {
        ArgumentNullException.ThrowIfNull(facts);

        var items = new List<CheckItem>();

        items.Add(facts.Callsign.Trim().Length > 0
            ? new CheckItem(CheckState.Good, $"Callsign {facts.Callsign.Trim()}.")
            : new CheckItem(CheckState.Problem,
                "No callsign: the node will not go on the air. Setup, Station tab, sets one."));

        AddPorts(items, facts.Ports);
        AddLicence(items, facts);
        AddAssistant(items, facts);
        AddSoundcard(items, facts.Ports);

        // Problems first, then notes, then what is already right. Stable within
        // a severity, so the list reads like a priority.
        return new CheckReport(items.OrderBy(Weight).ToList());
    }

    private static int Weight(CheckItem item) => item.State switch
    {
        CheckState.Problem => 0,
        CheckState.Note => 1,
        _ => 2,
    };

    private static void AddPorts(List<CheckItem> items, IReadOnlyList<CheckPort> ports)
    {
        if (ports.Count == 0)
        {
            items.Add(new CheckItem(CheckState.Problem,
                "No port is configured, so nothing can connect over the air. Setup, Ports tab, adds one."));
            return;
        }

        int up = ports.Count(port => port.IsUp);

        items.Add(up > 0
            ? new CheckItem(CheckState.Good, $"{ports.Count} port(s) configured, {up} up.")
            : new CheckItem(CheckState.Problem,
                $"{ports.Count} port(s) configured, none up."));

        if (up > 0) return;

        // Name the first down port the way the card does, with the advice the
        // fault chain gives, so the console and the card say one thing.
        var first = ports[0];
        string name = first.Id.Trim().Length > 0 ? first.Id.Trim() : first.PortNum.ToString();
        string reason = first.Reason.Trim().Length > 0 ? first.Reason.Trim() : "no reason given";
        string advice = first.Advice.Trim().Length > 0 ? " " + first.Advice.Trim() : "";

        items.Add(new CheckItem(CheckState.Problem,
            $"Port {name} is down: {reason}.{advice}"));
    }

    private static void AddLicence(List<CheckItem> items, CheckFacts facts)
    {
        if (!facts.LicenceLoaded)
        {
            items.Add(new CheckItem(CheckState.Note,
                "No licence database is loaded, so LOOKUP and the licence class stay quiet. " +
                "Setup, Callsigns tab, imports one."));
            return;
        }

        items.Add(facts.LicenceRecords > 0
            ? new CheckItem(CheckState.Good,
                $"Licence database has {facts.LicenceRecords:N0} record(s).")
            : new CheckItem(CheckState.Problem,
                "The licence database is loaded but has no records, so no lookup can answer. " +
                "Setup, Callsigns tab, imports a file."));
    }

    private static void AddAssistant(List<CheckItem> items, CheckFacts facts)
    {
        if (!facts.AssistantEnabled)
        {
            items.Add(new CheckItem(CheckState.Note, "The assistant is off, so it needs no model."));
            return;
        }

        items.Add(facts.AssistantModelMissing
            ? new CheckItem(CheckState.Problem,
                "The assistant is on but its model file is not there, so it will not answer. " +
                "Setup, Models tab, downloads one.")
            : new CheckItem(CheckState.Good, "The assistant is on and its model is there."));
    }

    private static void AddSoundcard(List<CheckItem> items, IReadOnlyList<CheckPort> ports)
    {
        var soundcards = ports.Where(port => port.IsSoundcard).ToList();

        if (soundcards.Count == 0) return;

        int problems = 0;

        foreach (var port in soundcards)
        {
            string name = port.Id.Trim().Length > 0 ? port.Id.Trim() : port.PortNum.ToString();

            if (port.PttMethod.Trim().Length == 0)
            {
                problems++;
                items.Add(new CheckItem(CheckState.Problem,
                    $"Port {name} has no PTT method, so it cannot key the radio. " +
                    "Setup, Ports tab, sets one, and Test PTT checks it."));
            }

            if (port.AudioDevice.Trim().Length == 0)
            {
                problems++;
                items.Add(new CheckItem(CheckState.Problem,
                    $"Port {name} has no audio device named, so Dire Wolf has no sound to use. " +
                    "Setup, Ports tab, names one."));
            }
        }

        if (problems > 0) return;

        items.Add(new CheckItem(CheckState.Good,
            "Every soundcard port has an audio device and a PTT method."));
    }
}
