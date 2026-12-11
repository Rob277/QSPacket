namespace QSPacket.Core.Config;

/// <summary>
/// One port-timing directive, explained in the words a new sysop needs.
/// <para>
/// The four timing values are the ones most often copied from another node
/// without knowing what they do. The sentence is written once here, so the
/// tooltip, the wizard and the notes banner cannot say different things.
/// </para>
/// </summary>
public sealed record PortTiming(string Directive, string Label, string Meaning, string Usual);

/// <summary>
/// The timing directives, their plain-English meanings, and the note that
/// explains them when a port sets them.
/// </summary>
public static class PortTimings
{
    /// <summary>The four, in the order the editor shows them.</summary>
    public static IReadOnlyList<PortTiming> All { get; } =
    [
        new("TXDELAY", "TX delay",
            "how long the radio takes to switch from listening to talking. Too low and the far end " +
            "misses the start of each packet.",
            "300 ms"),

        new("TXTAIL", "TX tail",
            "how long the transmitter stays keyed after the last frame, so the far end hears the end " +
            "of it and can answer.",
            "10 ms"),

        new("SLOTTIME", "Slot time",
            "the step the node waits before trying again when the channel is busy. A larger step " +
            "means fewer collisions on a busy channel, and a slower one on a quiet channel.",
            "100 ms"),

        new("PERSIST", "Persistence",
            "how willing the node is to transmit when the channel looks free, from 0 to 255. A higher " +
            "number tries sooner; too high and stations collide.",
            "63"),
    ];

    /// <summary>The entry for a directive, or null when it is not one of the four.</summary>
    public static PortTiming? For(string directive) =>
        All.FirstOrDefault(timing => timing.Directive.Equals(directive, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The tooltip: the label, what it does, and the value most nodes start
    /// with. Empty for a directive that is not one of the four.
    /// </summary>
    public static string Explain(string directive) =>
        For(directive) is { } timing
            ? $"{timing.Label}: {timing.Meaning} The usual starting value is {timing.Usual}."
            : "";

    /// <summary>
    /// One note per port that sets any of the four, naming the values and what
    /// they do. A port with no timing lines gets no note: there is nothing to
    /// explain and nothing to change.
    /// </summary>
    public static IReadOnlyList<ConfigNote> Notes(QspacketConfig config)
    {
        var notes = new List<ConfigNote>();

        foreach (var port in config.Ports)
        {
            var set = new List<(PortTiming Timing, string Value)>();

            Add(set, port.TxDelay, "TXDELAY");
            Add(set, port.TxTail, "TXTAIL");
            Add(set, port.SlotTime, "SLOTTIME");
            Add(set, port.Persist, "PERSIST");

            if (set.Count == 0) continue;

            string name = port.Id.Trim().Length > 0 ? $" ({port.Id.Trim()})" : "";
            string values = string.Join(", ", set.Select(entry => $"{entry.Timing.Directive}={entry.Value}"));
            string meanings = string.Join(" ", set.Select(entry => $"{entry.Timing.Label} is {entry.Timing.Meaning}"));

            notes.Add(new ConfigNote(
                $"port-timing-{port.PortNum}",
                NoteSeverity.Info,
                $"Port {port.PortNum}{name} sets {values}. {meanings} " +
                "The same explanation is on each field in Setup."));
        }

        return notes;
    }

    /// <summary>Adds "TXDELAY=300 ms" and its meaning when the port sets the value.</summary>
    private static void Add(List<(PortTiming Timing, string Value)> set, int? value, string directive)
    {
        if (value is not { } number || For(directive) is not { } timing) return;

        string unit = timing.Directive == "PERSIST" ? "" : " ms";

        set.Add((timing, $"{number}{unit}"));
    }
}
