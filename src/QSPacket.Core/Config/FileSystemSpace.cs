namespace QSPacket.Core.Config;

/// <summary>
/// Free space on the filesystem that actually holds a directory.
/// <para>
/// The models folder is not always on the root filesystem. A Pi often keeps
/// its weights on a USB stick or an SSD mounted at <c>/mnt/...</c> while the SD
/// card stays the root, and measuring the root would report the card's free
/// space and cheerfully start a download that fills the stick. The mount point
/// that actually contains the directory is used instead — the longest matching
/// one, because <c>/</c> matches everything and nested mounts are normal.
/// </para>
/// </summary>
public static class FileSystemSpace
{
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// Free bytes on the filesystem holding <paramref name="directory"/>, or -1
    /// when it cannot be determined. The directory need not exist yet.
    /// </summary>
    public static long AvailableBytes(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory)) return -1;

        string full;
        try
        {
            full = Path.GetFullPath(directory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
        {
            return -1;
        }

        string? mount;

        try
        {
            mount = PickMount(full, DriveInfo.GetDrives().Select(d => d.Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return -1;
        }

        if (mount is null) return -1;

        try
        {
            return new DriveInfo(mount).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException)
        {
            // Unknown is not "full": refusing a download because a filesystem
            // would not report itself would be worse than letting the write
            // fail with a real error.
            return -1;
        }
    }

    /// <summary>
    /// The mount point that contains <paramref name="path"/>: the longest of
    /// the supplied mounts that the path lies under, or null when none does.
    /// </summary>
    public static string? PickMount(string path, IEnumerable<string> mountPoints)
    {
        if (string.IsNullOrWhiteSpace(path) || mountPoints is null) return null;

        string? best = null;

        foreach (string mount in mountPoints)
        {
            if (!IsWithinMount(path, mount)) continue;
            if (best is null || mount.Length > best.Length) best = mount;
        }

        return best;
    }

    /// <summary>
    /// True when <paramref name="path"/> is the mount point itself or lies
    /// beneath it.
    /// <para>
    /// The boundary is checked rather than a plain prefix: <c>/mnt/usb2/models</c>
    /// starts with <c>/mnt/usb</c> but is on a different filesystem. Both slash
    /// styles are accepted so a path recorded on one platform can be reasoned
    /// about on another.
    /// </para>
    /// </summary>
    public static bool IsWithinMount(string path, string mountPoint)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(mountPoint)) return false;

        string mount = mountPoint.TrimEnd('/', '\\');
        if (mount.Length == 0) mount = mountPoint[..1]; // the root, "/" or "\"

        if (!path.StartsWith(mount, PathComparison)) return false;
        if (path.Length == mount.Length) return true;

        char next = path[mount.Length];
        if (next == '/' || next == '\\') return true;

        // The root mount is a single separator, so the next character is the
        // first directory name with nothing between them.
        return mount.Length == 1;
    }
}
