using QSPacket.Core.Notice;
using QSPacket.Core.Settings;

namespace QSPacket.Core.Shell;

/// <summary>
/// How the window is arranged, as the sysop left it.
/// <para>
/// Kept beside the configuration rather than inside it: a panel width or a text
/// size describes the screen on this machine, and a config copied to another
/// shack should not arrive with someone else's idea of a roomy console.
/// </para>
/// </summary>
public sealed class ShellState
{
    public bool LeftCollapsed { get; set; }

    public bool RightCollapsed { get; set; }

    public double LeftWidth { get; set; } = ShellLimits.DefaultLeftWidth;

    public double RightWidth { get; set; } = ShellLimits.DefaultRightWidth;

    /// <summary>The mailbox's message list, which the sysop can drag.</summary>
    public double MailListWidth { get; set; } = ShellLimits.DefaultMailListWidth;

    /// <summary>Percent of the normal size: 100 is as shipped.</summary>
    public int TextScalePercent { get; set; } = 100;

    /// <summary>Which notices are allowed to interrupt. Kept with the layout:
    /// both answer "how do I want this machine to behave", not what the node is.</summary>
    public NoticeSettings Notices { get; set; } = new();

    public ShellState Copy() => new()
    {
        LeftCollapsed = LeftCollapsed,
        RightCollapsed = RightCollapsed,
        LeftWidth = LeftWidth,
        RightWidth = RightWidth,
        MailListWidth = MailListWidth,
        TextScalePercent = TextScalePercent,
        Notices = Notices.Copy(),
    };
}

/// <summary>
/// The sizes a saved layout is allowed to ask for.
/// <para>
/// A hand-edited or half-written file must not be able to open the window with
/// a panel wider than the screen or a text size nobody can undo from the menu,
/// so every value from disk goes through here before it is used.
/// </para>
/// </summary>
public static class ShellLimits
{
    /// <summary>
    /// The size the window's layout is designed for. It is the one number the
    /// window floor and the content's minimum both come from, in layout units:
    /// the text size multiplies it and nothing else repeats it.
    /// </summary>
    public const double BaseWindowWidth = 1200;

    public const double BaseWindowHeight = 780;

    public const double DefaultLeftWidth = 260;
    public const double DefaultRightWidth = 340;

    public const double DefaultMailListWidth = 380;

    public const double MinLeftWidth = 180;
    public const double MaxLeftWidth = 520;

    public const double MinRightWidth = 240;
    public const double MaxRightWidth = 600;

    public const double MinMailListWidth = 300;
    public const double MaxMailListWidth = 620;

    public const int MinScale = 80;
    public const int MaxScale = 160;
    public const int ScaleStep = 10;

    public static double ClampLeftWidth(double width) => ClampWidth(width, MinLeftWidth, MaxLeftWidth);

    public static double ClampRightWidth(double width) => ClampWidth(width, MinRightWidth, MaxRightWidth);

    public static double ClampMailListWidth(double width) =>
        ClampWidth(width, MinMailListWidth, MaxMailListWidth);

    /// <summary>A width that is not a number falls back to the shipped one.</summary>
    public static double ClampWidth(double width, double min, double max) =>
        double.IsNaN(width) || double.IsInfinity(width)
            ? min
            : Math.Clamp(width, min, max);

    /// <summary>Steps snap to 10 percent, so Smaller and Larger always meet again.</summary>
    public static int ClampScale(int percent)
    {
        if (percent == 0) return 100;

        int clamped = Math.Clamp(percent, MinScale, MaxScale);

        return (int)(Math.Round(clamped / (double)ScaleStep, MidpointRounding.AwayFromZero) * ScaleStep);
    }

    /// <summary>The state with every value brought inside the limits.</summary>
    public static ShellState Normalise(ShellState? state)
    {
        state ??= new ShellState();

        return new ShellState
        {
            LeftCollapsed = state.LeftCollapsed,
            RightCollapsed = state.RightCollapsed,
            LeftWidth = ClampLeftWidth(state.LeftWidth),
            RightWidth = ClampRightWidth(state.RightWidth),
            MailListWidth = ClampMailListWidth(state.MailListWidth),
            TextScalePercent = ClampScale(state.TextScalePercent),
            Notices = (state.Notices ?? new NoticeSettings()).Copy(),
        };
    }
}

/// <summary>
/// The saved layout, in the <c>shell</c> section of <c>qspacket.settings.json</c>
/// beside the configuration.
/// </summary>
public static class ShellStore
{
    public static string PathFor(string configPath) => AppSettings.PathFor(configPath);

    /// <summary>
    /// The saved layout, inside the limits. A file that cannot be read is not
    /// allowed to stop the window opening: the shipped layout is always usable.
    /// </summary>
    public static ShellState Load(string path) =>
        ShellLimits.Normalise(AppSettings.Read<ShellState>(path, AppSettings.ShellSection));

    public static void Save(string path, ShellState state) =>
        AppSettings.Write(path, AppSettings.ShellSection, ShellLimits.Normalise(state));
}
