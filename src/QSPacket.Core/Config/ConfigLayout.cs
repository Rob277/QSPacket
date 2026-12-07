namespace QSPacket.Core.Config;

/// <summary>What a single line of the source file represents.</summary>
public enum LayoutEntryKind
{
    /// <summary>A comment, blank line, or directive QSPacket does not model.</summary>
    Preserved,

    /// <summary>A global KEY=VALUE directive QSPacket understands.</summary>
    GlobalDirective,

    /// <summary>The literal <c>PORT</c> line opening a port block.</summary>
    PortStart,

    /// <summary>A KEY=VALUE directive inside a port block.</summary>
    PortDirective,

    /// <summary>The literal <c>ENDPORT</c> line closing a port block.</summary>
    PortEnd,

    /// <summary>An <c>APPLICATION n,CALL,ALIAS</c> line.</summary>
    Application,
}

/// <summary>
/// One entry in the ordered record of how the source file was structured.
/// <para>
/// The writer walks this list in order. When a modelled value still matches what
/// was originally read, the original raw text is emitted verbatim — which means
/// a load-then-save cycle with no edits reproduces the file exactly, including
/// trailing comments and unusual spacing. When a value has changed, the
/// canonical form is emitted instead.
/// </para>
/// </summary>
public sealed class LayoutEntry
{
    public required LayoutEntryKind Kind { get; init; }

    /// <summary>1-based line number in the source file. 0 for newly added entries.</summary>
    public required int LineNumber { get; init; }

    /// <summary>The directive name, for directive entries.</summary>
    public string? Key { get; init; }

    /// <summary>
    /// The original line text, emitted verbatim when the value is unchanged.
    /// Null for entries added after reading (the setup wizard's new settings).
    /// </summary>
    public string? RawText { get; init; }

    /// <summary>
    /// The value as originally parsed. Compared against the current modelled
    /// value to decide between verbatim and canonical output.
    /// </summary>
    public string? OriginalValue { get; init; }

    /// <summary>Owning port, for port-scoped entries.</summary>
    public int? PortNum { get; init; }

    /// <summary>Owning application, for application entries.</summary>
    public int? ApplNum { get; init; }

    /// <summary>True for blank lines and comment-only lines.</summary>
    public bool IsCommentOrBlank { get; init; }

    public override string ToString() =>
        $"[{LineNumber}] {Kind} {Key ?? RawText}";
}

/// <summary>
/// The ordered structural record of a config file. Held on
/// <see cref="QspacketConfig.Layout"/> and consumed by the writer.
/// </summary>
public sealed class ConfigLayout
{
    public List<LayoutEntry> Entries { get; } = [];

    /// <summary>The line ending style detected in the source file.</summary>
    public string NewLine { get; set; } = Environment.NewLine;

    /// <summary>True when the source file ended with a trailing newline.</summary>
    public bool EndsWithNewLine { get; set; } = true;

    public void Add(LayoutEntry entry) => Entries.Add(entry);

    /// <summary>Directive entries for a given port, in source order.</summary>
    public IEnumerable<LayoutEntry> ForPort(int portNum) =>
        Entries.Where(e => e.PortNum == portNum);

    /// <summary>True when this key was already present in the source file.</summary>
    public bool ContainsGlobalKey(string key) =>
        Entries.Any(e => e.Kind == LayoutEntryKind.GlobalDirective
                      && string.Equals(e.Key, key, StringComparison.OrdinalIgnoreCase));
}
