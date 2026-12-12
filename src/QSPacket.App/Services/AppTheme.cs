using Avalonia;
using Avalonia.Media;
using QSPacket.Core.Settings;

namespace QSPacket.App.Services;

/// <summary>One editable colour in the palette.</summary>
public sealed record ThemeEntry(string Label, string Key, string Hex);

/// <summary>
/// The window palette, as the sysop set it.
/// <para>
/// The colours are kept apart from the node configuration: they change how the
/// console looks, not how the node behaves, and a config file copied between
/// machines should not repaint someone else's screen.
/// </para>
/// </summary>
public sealed class ThemePalette
{
    public string Accent { get; set; } = "#4FA3D1";
    public string Surface { get; set; } = "#1B1D21";
    public string Panel { get; set; } = "#23262B";
    public string Border { get; set; } = "#34383F";
    public string Text { get; set; } = "#D8DBE0";
    public string Muted { get; set; } = "#8A9199";
    public string Up { get; set; } = "#5FB878";
    public string Down { get; set; } = "#D16B6B";
    public string Warn { get; set; } = "#D1A85F";

    /// <summary>The palette the application ships with.</summary>
    public static ThemePalette Default => new();

    /// <summary>Every colour, with the label the setup menu shows it under.</summary>
    public IReadOnlyList<ThemeEntry> Entries() =>
    [
        new("Accent", "AccentBrush", Accent),
        new("Surface", "SurfaceBrush", Surface),
        new("Panel", "PanelBrush", Panel),
        new("Border", "BorderBrush", Border),
        new("Text", "TextBrush", Text),
        new("Muted", "MutedBrush", Muted),
        new("Up", "UpBrush", Up),
        new("Down", "DownBrush", Down),
        new("Warning", "WarnBrush", Warn),
    ];

    /// <summary>
    /// The shades the window needs but the sysop does not choose. They follow
    /// the nine above, so changing the accent or the surface repaints cards,
    /// insets, selected tabs and hairlines without nine more swatches to set.
    /// </summary>
    public IReadOnlyDictionary<string, Color> Derived()
    {
        Color surface = Parse(Surface, "#1B1D21");
        Color panel = Parse(Panel, "#23262B");
        Color border = Parse(Border, "#34383F");
        Color text = Parse(Text, "#D8DBE0");
        Color muted = Parse(Muted, "#8A9199");
        Color accent = Parse(Accent, "#4FA3D1");

        Color card = Mix(surface, panel, 0.5);
        Color inset = Mix(surface, Colors.Black, 0.25);
        Color raised = Mix(panel, text, 0.08);

        return new Dictionary<string, Color>
        {
            // A card sits on the surface and has to read as distinct from it.
            ["CardBrush"] = card,

            // Fields and headers are recessed into the panel they belong to.
            ["InsetBrush"] = inset,

            // The edge of something that can be used, such as a field. It reads
            // on the page, on a card, on a raised row and against the field's
            // own fill, so a field does not become a hole or lose its edge.
            ["ControlBorderBrush"] = AtLeastOn(
                Mix(border, text, 0.35), 3.0, surface, card, raised, inset),

            // A selected tab is the surface tinted with the accent.
            ["SelectedBrush"] = Mix(surface, accent, 0.35),
            ["SelectedHoverBrush"] = Mix(surface, accent, 0.48),
            ["ActiveTileBrush"] = Mix(panel, accent, 0.10),

            ["HoverBrush"] = Mix(panel, text, 0.08),
            ["LineBrush"] = Mix(surface, border, 0.55),

            // Quiet text is still text. The ghost and disabled shades are
            // lifted until they can be read on the surface: a few shades of
            // difference is none at all on a dim screen in a dark room.
            ["GhostBrush"] = AtLeast(Mix(surface, muted, 0.72), surface, 4.0),
            ["DisabledBrush"] = AtLeast(Mix(muted, surface, 0.45), surface, 3.0),

            // Text on an accent button has to stay readable whatever the
            // accent is, so it takes the opposite of the accent's brightness.
            ["AccentTextBrush"] = AtLeast(
                Luminance(accent) > 0.5
                    ? Mix(accent, Colors.Black, 0.85)
                    : Mix(accent, Colors.White, 0.85),
                accent, 4.5),
        };
    }

    /// <summary>A colour from the file, or the shipped one when it cannot be read.</summary>
    private static Color Parse(string hex, string fallback) =>
        Color.TryParse(hex, out Color colour) ? colour : Color.Parse(fallback);

    /// <summary><paramref name="to"/> mixed into <paramref name="from"/> by amount 0..1.</summary>
    private static Color Mix(Color from, Color to, double amount)
    {
        static byte Channel(byte a, byte b, double t) =>
            (byte)Math.Clamp(Math.Round(a + (b - a) * t), 0, 255);

        return Color.FromRgb(
            Channel(from.R, to.R, amount),
            Channel(from.G, to.G, amount),
            Channel(from.B, to.B, amount));
    }

    /// <summary>Perceived brightness, 0 for black and 1 for white.</summary>
    private static double Luminance(Color colour) =>
        (0.2126 * colour.R + 0.7152 * colour.G + 0.0722 * colour.B) / 255.0;

    /// <summary>
    /// The WCAG contrast ratio of two colours: 1 for identical colours, 21 for
    /// black on white. 4.5 is the usual floor for body text.
    /// </summary>
    public static double Contrast(Color a, Color b)
    {
        double la = RelativeLuminance(a), lb = RelativeLuminance(b);
        double high = Math.Max(la, lb), low = Math.Min(la, lb);

        return (high + 0.05) / (low + 0.05);
    }

    /// <summary>Contrast of two colours written as hex, for the tests and the docs.</summary>
    public static double ContrastOf(string a, string b) =>
        Contrast(Parse(a, "#000000"), Parse(b, "#FFFFFF"));

    /// <summary>
    /// Moves a colour away from its background until it reads. The palette keeps
    /// the sysop's choices; only a shade that could not be seen is moved, and
    /// only as far as it has to be. "Away" is toward white on a dark surface and
    /// toward black on a light one, because a light theme lifted toward white
    /// would fade instead of stand out.
    /// </summary>
    private static Color AtLeast(Color colour, Color background, double target)
    {
        Color away = Luminance(background) > 0.5 ? Colors.Black : Colors.White;

        for (int step = 0; step < 12 && Contrast(colour, background) < target; step++)
            colour = Mix(colour, away, 0.08);

        return colour;
    }

    /// <summary>
    /// Raises a colour until it reads on every background it can be drawn on.
    /// The hardest background decides, so one call covers them all.
    /// </summary>
    private static Color AtLeastOn(Color colour, double target, params Color[] backgrounds)
    {
        for (int step = 0; step < 12; step++)
        {
            Color worst = backgrounds[0];

            foreach (Color background in backgrounds)
            {
                if (Contrast(colour, background) < Contrast(colour, worst)) worst = background;
            }

            if (Contrast(colour, worst) >= target) break;

            Color away = Luminance(worst) > 0.5 ? Colors.Black : Colors.White;
            colour = Mix(colour, away, 0.08);
        }

        return colour;
    }

    /// <summary>WCAG's luminance: channels are linearised before weighting.</summary>
    private static double RelativeLuminance(Color colour)
    {
        static double Channel(byte value)
        {
            double c = value / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(colour.R) + 0.7152 * Channel(colour.G) + 0.0722 * Channel(colour.B);
    }

    /// <summary>Writes one colour by its resource key, e.g. AccentBrush.</summary>
    public void Set(string key, string hex)
    {
        switch (key)
        {
            case "AccentBrush": Accent = hex; break;
            case "SurfaceBrush": Surface = hex; break;
            case "PanelBrush": Panel = hex; break;
            case "BorderBrush": Border = hex; break;
            case "TextBrush": Text = hex; break;
            case "MutedBrush": Muted = hex; break;
            case "UpBrush": Up = hex; break;
            case "DownBrush": Down = hex; break;
            case "WarnBrush": Warn = hex; break;
        }
    }
}

/// <summary>
/// Reads, writes and applies the window palette. It lives in the
/// <c>theme</c> section of <c>qspacket.settings.json</c> beside the
/// configuration.
/// </summary>
public static class AppTheme
{
    public static string PathFor(string configPath) => AppSettings.PathFor(configPath);

    /// <summary>
    /// The saved palette, or the defaults when there is none. A file that cannot
    /// be read is not allowed to stop the application starting: the defaults are
    /// always usable.
    /// </summary>
    public static ThemePalette Load(string path) =>
        AppSettings.Read<ThemePalette>(path, AppSettings.ThemeSection) ?? ThemePalette.Default;

    public static void Save(string path, ThemePalette palette) =>
        AppSettings.Write(path, AppSettings.ThemeSection, palette);

    /// <summary>
    /// Puts the palette in the application's own resources. Every window reads
    /// its colours from there, so a change reaches all of them at once, including
    /// the ones already open.
    /// </summary>
    public static void Apply(Application? application, ThemePalette palette)
    {
        if (application is null) return;

        foreach (var entry in palette.Entries())
        {
            if (!Color.TryParse(entry.Hex, out Color colour)) continue;

            application.Resources[entry.Key] = new SolidColorBrush(colour);

            // The colour behind each brush is set too. A style, a lamp or a
            // drawing that asks for the colour rather than the brush must
            // follow the palette as well, or it keeps the shipped shade.
            application.Resources[entry.Key.Replace("Brush", "Color")] = colour;
        }

        // The shades that follow the palette are rebuilt on every apply, so a
        // colour the sysop changes reaches the cards and tab highlights too.
        foreach (var (key, colour) in palette.Derived())
        {
            application.Resources[key] = new SolidColorBrush(colour);
            application.Resources[key.Replace("Brush", "Color")] = colour;
        }
    }
}
