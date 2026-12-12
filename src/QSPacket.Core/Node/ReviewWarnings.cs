using QSPacket.Core.Config;

namespace QSPacket.Core.Node;

/// <summary>
/// The configuration warnings that Attention does not carry one row each:
/// exposure of a service, and a missing assistant model. They are grouped into
/// one row so six sentences cannot push a fault off the three-row cap.
/// <para>
/// The count is by the note's stable id, never by its wording, so a better
/// sentence cannot change the number.
/// </para>
/// </summary>
public static class ReviewWarnings
{
    /// <summary>The note ids this row stands for.</summary>
    public static readonly IReadOnlySet<string> Ids =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "telnet-exposed",
            "snmp-exposed",
            "web-status-exposed",
            "rms-telnet-exposed",
            "ardop-exposed",
            "no-model",
        };

    public static int Count(IReadOnlyList<ConfigNote> notes) =>
        notes.Count(note => Ids.Contains(note.Id));

    /// <summary>The sentence, in the singular when it is one warning.</summary>
    public static string Text(int count) => count switch
    {
        1 => "1 configuration warning needs review",
        _ => $"{count} configuration warnings need review",
    };

    /// <summary>
    /// The row, or null when there is nothing to review. It carries the one
    /// action that opens the table where every one of them is listed.
    /// </summary>
    public static ActivityRow? Row(IReadOnlyList<ConfigNote> notes)
    {
        int count = Count(notes);

        return count == 0
            ? null
            : new ActivityRow(
                "", "warning", Text(count), ActivityEntry.Warning,
                "Show warnings", "table:5");
    }
}
