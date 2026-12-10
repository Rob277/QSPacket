namespace QSPacket.Core.Ports;

/// <summary>
/// Finds the Dire Wolf program.
/// <para>
/// A packaged build can carry its own copy, so an offline install works with no
/// setting to fill in. The setting still wins when the sysop names a path: a
/// node that points at its own build must keep using it. Only when nothing is
/// configured, or the default name "direwolf" is, is the bundled copy looked
/// for — first beside the application, then in a <c>direwolf</c> folder beside
/// it, and finally the bare name, which a PATH install answers.
/// </para>
/// </summary>
public static class DireWolfLocator
{
    /// <summary>The name a bare Dire Wolf install answers to.</summary>
    public const string DefaultName = "direwolf";

    /// <summary>The folder a package puts its copy in.</summary>
    public const string FolderName = "direwolf";

    /// <param name="configured">The <c>DIREWOLFPATH</c> value, possibly empty.</param>
    /// <param name="appDirectory">Where the application lives; defaults to its own folder.</param>
    /// <param name="exists">
    /// The file test. Given so a test can answer without touching a disk.
    /// </param>
    public static string Resolve(
        string? configured,
        string? appDirectory = null,
        Func<string, bool>? exists = null)
    {
        string want = (configured ?? "").Trim();

        // A named path is the sysop's decision, so it is used as given.
        if (want.Length > 0 && !want.Equals(DefaultName, StringComparison.OrdinalIgnoreCase))
            return want;

        appDirectory ??= AppContext.BaseDirectory;
        exists ??= File.Exists;

        if (appDirectory.Length > 0)
        {
            foreach (string candidate in new[]
                     {
                         Path.Combine(appDirectory, FileName),
                         Path.Combine(appDirectory, FolderName, FileName),
                     })
            {
                if (exists(candidate)) return candidate;
            }
        }

        return want.Length > 0 ? want : DefaultName;
    }

    /// <summary>
    /// The program's file name. Windows is the only platform a package carries
    /// it on today, so the suffix is also the test for a bundled copy.
    /// </summary>
    public static string FileName =>
        OperatingSystem.IsWindows() ? DefaultName + ".exe" : DefaultName;
}
