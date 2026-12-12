using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Writes one headless picture a reviewer can open, and refuses a blank one.
/// <para>
/// A render that fails halfway still returns a frame, so saving it as proof is
/// how an empty image got committed once. Counting the colours catches that: a
/// real window has hundreds, a blank one has almost none.
/// </para>
/// </summary>
internal static class HeadlessCapture
{
    private const int MinimumColours = 24;

    /// <summary>The repository's capture folder, found from the test binary upwards.</summary>
    public static string Folder()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);

        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "QSPacket.sln")))
            folder = folder.Parent;

        return Path.Combine(folder?.FullName ?? AppContext.BaseDirectory,
            "docs", "ui-redesign", "captures");
    }

    /// <summary>Lays the window out, saves it, and fails on a blank frame.</summary>
    public static void Save(Window window, string name)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        string folder = Folder();
        Directory.CreateDirectory(folder);

        using var frame = window.CaptureRenderedFrame();

        Assert.True(frame is not null, $"the window did not render at all for {name}");

        string path = Path.Combine(folder, name + ".png");
        frame!.Save(path);

        AssertHasContent(frame, name);
    }

    private static void AssertHasContent(Avalonia.Media.Imaging.WriteableBitmap frame, string name)
    {
        using var locked = frame.Lock();

        int stride = locked.RowBytes;
        var colours = new HashSet<int>();
        var pixels = new byte[stride * locked.Size.Height];

        System.Runtime.InteropServices.Marshal.Copy(locked.Address, pixels, 0, pixels.Length);

        for (int y = 0; y < locked.Size.Height; y++)
        for (int x = 0; x < locked.Size.Width * 4; x += 4)
            colours.Add(BitConverter.ToInt32(pixels, y * stride + x));

        Assert.True(
            colours.Count >= MinimumColours,
            $"{name} rendered {colours.Count} colour(s): the picture is blank.");
    }
}
