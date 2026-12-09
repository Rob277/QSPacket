namespace QSPacket.Core.Node;

/// <summary>
/// Remembers that the node is running, so the next start can tell a clean exit
/// from a crash.
/// <para>
/// The file is written before the node starts and deleted when it stops in the
/// ordinary way. A file that is still there means the last run did not get that
/// far: a power cut, a kill, or a crash. The next start uses that to begin in
/// safe mode, with every network service off, before the same fault can happen
/// again.
/// </para>
/// </summary>
public static class SafeModeMarker
{
    /// <summary>The file that says a node was running.</summary>
    public const string FileName = "qspacket.running";

    /// <summary>Where the marker lives, beside the configuration.</summary>
    public static string PathIn(string directory) => Path.Combine(directory, FileName);

    /// <summary>True when the last run did not stop cleanly.</summary>
    public static bool IsSet(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return false;

        try { return File.Exists(PathIn(directory)); }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Records that a node is starting. A failure here never stops the node.</summary>
    public static void Set(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;

        try
        {
            Directory.CreateDirectory(directory);
            File.WriteAllText(PathIn(directory), DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A read-only folder is a fault the sysop will see elsewhere; it is
            // not a reason to refuse to start the node.
        }
    }

    /// <summary>Removes the marker, on an orderly stop.</summary>
    public static void Clear(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return;

        try
        {
            if (File.Exists(PathIn(directory))) File.Delete(PathIn(directory));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The marker stays, so the next start is cautious. That is the safe
            // way round to fail.
        }
    }
}
