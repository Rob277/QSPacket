using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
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
        Color inset = Mix(surface, Colors.Black, IsLight ? 0.06 : 0.25);
        Color raised = Mix(panel, text, 0.08);

        return new Dictionary<string, Color>
        {
            // A card sits on the surface and has to read as distinct from it.
            ["CardBrush"] = card,

            // Fields and headers are recessed into the panel they belong to.
            // A dark page can take a quarter of the way to black; a light one
            // takes far less, or the recess becomes a grey slab on white.
            ["InsetBrush"] = IsLight ? Mix(surface, Colors.Black, 0.06) : inset,

            // The edge of something that can be used, such as a field. It reads
            // on the page, on a card, on a raised row and against the field's
            // own fill, so a field does not become a hole or lose its edge.
            ["ControlBorderBrush"] = AtLeastOn(
                Mix(border, text, 0.35), 3.0, surface, card, raised, inset),

            // Keyboard focus has its own shade, so it is never mistaken for a
            // hover or for a selected row. It is a shape, not text: 3.5:1 on
            // every surface a control can sit on is enough to see it.
            ["FocusRingBrush"] = AtLeastOn(
                Parse("#4C8DFF", "#4C8DFF"), 3.5, surface, card, raised),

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

    /// <summary>
    /// True when the page is light, so the framework's own controls have to be
    /// drawn light as well.
    /// <para>
    /// A light page under dark buttons and dark scroll bars is not a theme, it
    /// is a mistake: a field that is nearly black on a warm white card reads as
    /// a hole. The page colour decides, because that is what the sysop sees
    /// most of.
    /// </para>
    /// </summary>
    public bool IsLight => Luminance(Parse(Surface, "#1B1D21")) > 0.5;

    /// <summary>
    /// The framework's own controls ask their theme for their colours by name.
    /// These answer those names from this palette, so a plain button, field,
    /// drop-down, tick box, scroll bar, table and colour picker belong to the
    /// window instead of to the theme it shipped with.
    /// </summary>
    public IReadOnlyDictionary<string, Color> FrameworkBrushes()
    {
        var derived = Derived();

        Color panel = Parse(Panel, "#23262B");
        Color text = Parse(Text, "#D8DBE0");
        Color muted = Parse(Muted, "#8A9199");
        Color accent = Parse(Accent, "#4FA3D1");

        return new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            // A plain button is a raised shape with an edge that can be used.
            ["ButtonBackground"] = derived["CardBrush"],
            ["ButtonBackgroundPointerOver"] = derived["HoverBrush"],
            ["ButtonBackgroundPressed"] = derived["HoverBrush"],
            ["ButtonBackgroundDisabled"] = panel,
            ["ButtonForeground"] = text,
            ["ButtonForegroundPointerOver"] = text,
            ["ButtonForegroundPressed"] = text,
            ["ButtonForegroundDisabled"] = derived["DisabledBrush"],
            ["ButtonBorderBrush"] = derived["ControlBorderBrush"],
            ["ButtonBorderBrushPointerOver"] = derived["ControlBorderBrush"],
            ["ButtonBorderBrushPressed"] = derived["ControlBorderBrush"],
            ["ButtonBorderBrushDisabled"] = derived["LineBrush"],

            // An accent button carries the accent, and its word the shade that
            // reads on it. Paper needs this: its accent is dark, so the light
            // theme's default dark word would disappear into it.
            ["AccentButtonBackground"] = accent,
            ["AccentButtonBackgroundPointerOver"] = accent,
            ["AccentButtonBackgroundPressed"] = accent,
            ["AccentButtonForeground"] = derived["AccentTextBrush"],
            ["AccentButtonForegroundPointerOver"] = derived["AccentTextBrush"],
            ["AccentButtonForegroundPressed"] = derived["AccentTextBrush"],
            ["AccentButtonBorderBrush"] = accent,
            ["AccentButtonBorderBrushPointerOver"] = accent,
            ["AccentButtonBorderBrushPressed"] = accent,

            // A field is recessed into the card it sits on.
            ["TextControlBackground"] = derived["InsetBrush"],
            ["TextControlBackgroundPointerOver"] = derived["InsetBrush"],
            ["TextControlBackgroundFocused"] = derived["InsetBrush"],
            ["TextControlBackgroundDisabled"] = panel,
            ["TextControlBorderBrush"] = derived["ControlBorderBrush"],
            ["TextControlBorderBrushPointerOver"] = derived["ControlBorderBrush"],
            ["TextControlBorderBrushFocused"] = derived["ControlBorderBrush"],
            ["TextControlBorderBrushDisabled"] = derived["ControlBorderBrush"],
            ["TextControlForeground"] = text,
            ["TextControlForegroundPointerOver"] = text,
            ["TextControlForegroundFocused"] = text,
            ["TextControlForegroundDisabled"] = derived["DisabledBrush"],
            ["TextControlPlaceholderForeground"] = derived["GhostBrush"],
            ["TextControlSelectionHighlightColor"] = derived["SelectedBrush"],
            ["TextControlButtonForeground"] = text,

            // A drop-down is a field until it opens, and a card when it does.
            ["ComboBoxBackground"] = derived["InsetBrush"],
            ["ComboBoxBackgroundPointerOver"] = derived["HoverBrush"],
            ["ComboBoxBackgroundPressed"] = derived["HoverBrush"],
            ["ComboBoxBackgroundDisabled"] = panel,
            ["ComboBoxBackgroundUnfocused"] = derived["InsetBrush"],
            ["ComboBoxBorderBrush"] = derived["ControlBorderBrush"],
            ["ComboBoxBorderBrushPointerOver"] = derived["ControlBorderBrush"],
            ["ComboBoxBorderBrushPressed"] = derived["ControlBorderBrush"],
            ["ComboBoxBorderBrushDisabled"] = derived["ControlBorderBrush"],
            ["ComboBoxForeground"] = text,
            ["ComboBoxForegroundFocused"] = text,
            ["ComboBoxForegroundFocusedPressed"] = text,
            ["ComboBoxForegroundDisabled"] = derived["DisabledBrush"],
            ["ComboBoxPlaceHolderForeground"] = derived["GhostBrush"],
            ["ComboBoxDropDownBackground"] = derived["CardBrush"],
            ["ComboBoxDropDownBorderBrush"] = derived["ControlBorderBrush"],
            ["ComboBoxDropDownGlyphForeground"] = muted,
            ["ComboBoxItemBackgroundPointerOver"] = derived["HoverBrush"],
            ["ComboBoxItemBackgroundSelected"] = derived["SelectedBrush"],
            ["ComboBoxItemBackgroundSelectedPointerOver"] = derived["SelectedHoverBrush"],
            ["ComboBoxItemForeground"] = text,
            ["ComboBoxItemForegroundSelected"] = text,

            // A tick is an accent fill with the word cut out of it.
            ["CheckBoxCheckBackgroundFillChecked"] = accent,
            ["CheckBoxCheckBackgroundFillCheckedPointerOver"] = accent,
            ["CheckBoxCheckBackgroundFillCheckedPressed"] = accent,
            ["CheckBoxCheckGlyphForegroundChecked"] = derived["AccentTextBrush"],
            ["CheckBoxCheckBackgroundFillUnchecked"] = derived["InsetBrush"],
            ["CheckBoxCheckBackgroundFillUncheckedPointerOver"] = derived["InsetBrush"],
            ["CheckBoxCheckBackgroundStrokeUnchecked"] = derived["ControlBorderBrush"],
            ["CheckBoxCheckBackgroundStrokeUncheckedPointerOver"] = derived["ControlBorderBrush"],
            ["CheckBoxForegroundUnchecked"] = text,
            ["CheckBoxForegroundChecked"] = text,

            // A radio button draws the same shapes under other names.
            ["RadioButtonForeground"] = text,
            ["RadioButtonBackground"] = derived["InsetBrush"],
            ["RadioButtonBorderBrush"] = derived["ControlBorderBrush"],
            ["RadioButtonOuterEllipseCheckedFill"] = accent,
            ["RadioButtonOuterEllipseCheckedStroke"] = accent,
            ["RadioButtonCheckGlyphFill"] = derived["AccentTextBrush"],

            // A scroll bar is a quiet strip until it is used.
            ["ScrollBarTrackFill"] = panel,
            ["ScrollBarThumbFillPointerOver"] = muted,
            ["ScrollBarThumbFillPressed"] = text,

            // Tables: a header band, a hairline, and a selected row in the same
            // tint as a selected tab.
            ["DataGridRowBackgroundBrush"] = Colors.Transparent,
            ["DataGridCellBackgroundBrush"] = Colors.Transparent,
            ["DataGridColumnHeaderBackgroundBrush"] = panel,
            ["DataGridColumnHeaderForegroundBrush"] = muted,
            ["DataGridRowHoveredBackgroundColor"] = derived["HoverBrush"],
            ["DataGridRowSelectedBackgroundBrush"] = derived["SelectedBrush"],
            ["DataGridRowSelectedHoveredBackgroundBrush"] = derived["SelectedHoverBrush"],
            ["DataGridRowSelectedUnfocusedBackgroundBrush"] = derived["SelectedBrush"],
            ["DataGridRowSelectedHoveredUnfocusedBackgroundBrush"] = derived["SelectedHoverBrush"],
            ["DataGridGridLinesBrush"] = derived["LineBrush"],
            ["DataGridRowInvalidBrush"] = Parse(Down, "#D16B6B"),
            ["DataGridCellInvalidBrush"] = Parse(Down, "#D16B6B"),

            // The colour picker's own field follows the palette as well.
            ["ColorPickerBackground"] = derived["InsetBrush"],
            ["ColorPickerBorderBrush"] = derived["ControlBorderBrush"],
        };
    }

    /// <summary>
    /// The few framework names that hold a colour rather than a brush. They are
    /// kept apart because a brush written into a colour key stops the control
    /// drawing at all.
    /// </summary>
    public IReadOnlyDictionary<string, Color> FrameworkColours()
    {
        Color muted = Parse(Muted, "#8A9199");

        return new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["ScrollBarThumbBackgroundColor"] = muted,
            ["ScrollBarPanningThumbBackgroundColor"] = muted,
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

        // The controls the framework draws itself take the palette too. The
        // variant decides which of Fluent's own shades are left underneath, and
        // these names cover what the palette must own: dark buttons on Paper, a
        // scroll bar in the system colour, a selected row in a stray accent.
        application.RequestedThemeVariant = palette.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;

        foreach (var (key, colour) in palette.FrameworkBrushes())
            application.Resources[key] = new SolidColorBrush(colour);

        foreach (var (key, colour) in palette.FrameworkColours())
            application.Resources[key] = colour;
    }
}
