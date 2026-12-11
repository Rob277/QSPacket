using QSPacket.Core.Config;

namespace QSPacket.App.ViewModels;

/// <summary>One line of the readiness checklist: a thing the node needs, and whether it has it.</summary>
public sealed record ReadinessRow(string Title, string Sentence, bool IsMet)
{
    /// <summary>"Done" or "To do", in a word a new sysop reads at once.</summary>
    public string StateWord => IsMet ? "Done" : "To do";

    /// <summary>
    /// A palette key. Quiet when the check passes and the text colour when it
    /// does not: a missing call sign is a step not taken, not a fault, so it
    /// wears no red and no amber.
    /// </summary>
    public string StateBrush => IsMet ? "MutedText" : "MainText";
}

/// <summary>
/// The two things a node needs before it can go on the air.
/// <para>
/// The lines are taken from the same notes the console and the Warnings table
/// use, by id, so the checklist cannot disagree with them: if the note says the
/// node has no call sign, this says the same in the same words.
/// </para>
/// <para>
/// Only these two decide whether the node can start. A missing assistant model,
/// an exposed telnet port and an old licence database are worth a note, but the
/// node runs without them.
/// </para>
/// </summary>
public static class NodeReadiness
{
    public static IReadOnlyList<ReadinessRow> Build(QspacketConfig config)
    {
        IReadOnlyList<ConfigNote> notes = ConfigNotes.Build(config, safeMode: false, modelMissing: false);

        return
        [
            Row(notes, "no-callsign", "A call sign", "The node has a call sign."),
            Row(notes, "no-ports", "A radio port", "At least one radio port is configured."),
        ];
    }

    private static ReadinessRow Row(
        IReadOnlyList<ConfigNote> notes, string id, string title, string done) =>
        notes.FirstOrDefault(note => note.Id == id) is { } missing
            ? new ReadinessRow(title, missing.Text, false)
            : new ReadinessRow(title, done, true);
}
