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
    public string Accent { get; set; } = "#55C7AD";
    public string Surface { get; set; } = "#14191F";
    public string Panel { get; set; } = "#191F26";
    public string Border { get; set; } = "#303C47";
    public string Text { get; set; } = "#E8EEF3";
    public string Muted { get; set; } = "#A3AFBA";
    public string Up { get; set; } = "#5FC998";
    public string Down { get; set; } = "#E47777";
    public string Warn { get; set; } = "#E6B45D";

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
        Color surface = Parse(Surface, "#14191F");
        Color panel = Parse(Panel, "#191F26");
        Color border = Parse(Border, "#303C47");
        Color text = Parse(Text, "#E8EEF3");
        Color muted = Parse(Muted, "#A3AFBA");
        Color accent = Parse(Accent, "#55C7AD");

        return new Dictionary<string, Color>
        {
            // A card sits on the surface and has to read as distinct from it.
            ["CardBrush"] = Mix(surface, panel, 0.5),

            // Fields and headers are recessed into the panel they belong to.
            // A dark page can take a quarter of the way to black; a light one
            // takes far less, or the recess becomes a grey slab on a white
            // page.
            ["InsetBrush"] = Mix(surface, Colors.Black, Luminance(surface) > 0.5 ? 0.06 : 0.25),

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
            // 5:1, not 4.5: the accent is a fill, and a fill that is only just
            // readable is the one thing a primary button cannot be.
            ["AccentTextBrush"] = TextOn(accent),
        };
    }

    /// <summary>
    /// The shared interface tokens: the names the views ask for, whatever the
    /// palette is called.
    /// <para>
    /// A token is a name for a job, not an extra colour to set. Every preset
    /// gets all of them, worked out from the nine colours the sysop can edit,
    /// so a light, red or high-contrast theme cannot be missing one and fall
    /// back to a dark shade.
    /// </para>
    /// </summary>
    public static IReadOnlyList<string> TokenKeys { get; } =
    [
        "AppBackground", "NavSurface", "PrimarySurface", "RaisedSurface",
        "SubtleSeparator", "ControlBorder", "MainText", "MutedText",
        "AccentTeal", "OnPrimaryText", "SelectionIndicator", "FocusRing",
        "InfoBlue", "WarningAmber", "FaultRed",
    ];

    /// <summary>
    /// Raises a colour until it reads on every background it can be drawn on.
    /// <para>
    /// A field edge sits on the canvas, on a card, on a raised row and against
    /// the recessed fill of the field itself, and a shade that passes on one of
    /// them can still vanish on another. The hardest background decides, so one
    /// call covers them all.
    /// </para>
    /// </summary>
    private static Color AtLeastOn(Color colour, double target, params Color[] backgrounds)
    {
        for (int step = 0; step < 30; step++)
        {
            Color hardest = backgrounds.OrderBy(b => Contrast(colour, b)).First();
            if (Contrast(colour, hardest) >= target) break;

            colour = Mix(colour, Luminance(hardest) > 0.5 ? Colors.Black : Colors.White, 0.04);
        }

        return colour;
    }

    /// <summary>
    /// Text drawn on a filled accent: 85% of the way to the opposite brightness,
    /// then further only when that is not enough.
    /// <para>
    /// A light blue accent needs near-white text, and stepping 2% at a time never
    /// quite gets there because of rounding, so the last stretch is solved. The
    /// accent itself does not move.
    /// </para>
    /// </summary>
    private static Color TextOn(Color accent, double target = 5.0)
    {
        Color away = Luminance(accent) > 0.5 ? Colors.Black : Colors.White;
        Color start = Mix(accent, away, 0.85);
        if (Contrast(start, accent) >= target) return start;

        double low = 0.85, high = 1.0;
        for (int step = 0; step < 24; step++)
        {
            double middle = (low + high) / 2;
            if (Contrast(Mix(accent, away, middle), accent) >= target) high = middle;
            else low = middle;
        }

        return Mix(accent, away, high);
    }

    /// <summary>
    /// The old role keys, each answered by the token that now owns the job.
    /// <para>
    /// A view that asks for <c>TextBrush</c> and one that asks for
    /// <c>MainTextBrush</c> mean the same thing, so they must get the same
    /// colour. Keeping the old names as aliases lets the views move one at a
    /// time without a shade that only one of the two names follows.
    /// </para>
    /// <para>
    /// Border answers as <c>CardBorder</c>: the sysop's Border swatch draws
    /// card edges, and <c>ControlBorder</c> is the stronger edge of something
    /// that can be used, which is a different job.
    /// </para>
    /// </summary>
    public static IReadOnlyDictionary<string, string> Aliases { get; } =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TextBrush"] = "MainText",
            ["MutedBrush"] = "MutedText",
            ["SurfaceBrush"] = "AppBackground",
            ["PanelBrush"] = "NavSurface",
            ["CardBrush"] = "PrimarySurface",
            ["HoverBrush"] = "RaisedSurface",
            ["LineBrush"] = "SubtleSeparator",
            ["AccentBrush"] = "AccentTeal",
            ["AccentTextBrush"] = "OnPrimaryText",
            ["WarnBrush"] = "WarningAmber",
            ["DownBrush"] = "FaultRed",
            ["UpBrush"] = "Healthy",
            ["InsetBrush"] = "RecessedSurface",
            ["GhostBrush"] = "HintText",
            ["SelectedBrush"] = "SelectedSurface",
            ["BorderBrush"] = "CardBorder",
        };

    /// <summary>
    /// The colour behind each old role key, taken from the token that owns the
    /// job. The window publishes these; a test reads them, so the promise that
    /// “TextBrush is MainText” is checked rather than assumed.
    /// </summary>
    public IReadOnlyDictionary<string, Color> AliasColours()
    {
        IReadOnlyDictionary<string, Color> tokens = Tokens();
        var colours = new Dictionary<string, Color>(StringComparer.Ordinal);

        foreach (var (alias, token) in Aliases)
        {
            if (tokens.TryGetValue(token, out Color colour)) colours[alias] = colour;
        }

        return colours;
    }

    /// <summary>The information blue the focus ring and links are built from.</summary>
    private static readonly Color InformationBlue = Color.Parse("#78AEE8");

    /// <summary>The selected-row bar in the shipped dark palette.</summary>
    private static readonly Color SelectionStart = Color.Parse("#8A98A6");

    /// <summary>
    /// Every shared token for this palette, with the contrast each one needs.
    /// <para>
    /// Text and links are raised to 4.5:1 on the background; the border of a
    /// field, the focus ring and the selected-row bar are raised to 3:1 on the
    /// surface they sit on. The selection bar is then kept clearly dimmer than
    /// the accent, so a selected row can never read as a healthy marker.
    /// </para>
    /// </summary>
    public IReadOnlyDictionary<string, Color> Tokens()
    {
        Color surface = Parse(Surface, "#14191F");
        Color panel = Parse(Panel, "#191F26");
        Color border = Parse(Border, "#303C47");
        Color text = Parse(Text, "#E8EEF3");
        Color muted = Parse(Muted, "#A3AFBA");
        Color accent = Parse(Accent, "#55C7AD");

        Color card = Mix(surface, panel, 0.5);
        Color raised = Mix(panel, text, 0.08);

        // The shades below already follow the palette; the tokens name them so
        // a view can ask for the job rather than for the recipe.
        IReadOnlyDictionary<string, Color> derived = Derived();

        Color selection = AtLeast(SelectionStart, raised, 3.0);
        double limiter = Contrast(accent, raised) * 0.9;
        for (int step = 0; step < 12 && Contrast(selection, raised) >= limiter; step++)
            selection = Mix(selection, raised, 0.05);

        return new Dictionary<string, Color>
        {
            ["AppBackground"] = surface,
            ["NavSurface"] = panel,
            ["PrimarySurface"] = card,
            ["RaisedSurface"] = raised,
            ["SubtleSeparator"] = Mix(surface, border, 0.55),
            // A field's edge sits against the card outside it and against its
            // own recessed fill inside it, so it has to read on both.
            ["ControlBorder"] = AtLeastOn(
                Mix(border, text, 0.35), 3.0, surface, card, raised, derived["InsetBrush"]),
            ["MainText"] = text,
            ["MutedText"] = AtLeast(muted, surface, 4.5),
            ["AccentTeal"] = accent,
            ["OnPrimaryText"] = TextOn(accent),
            ["SelectionIndicator"] = selection,
            ["FocusRing"] = AtLeast(InformationBlue, surface, 3.5),
            ["InfoBlue"] = AtLeast(InformationBlue, surface, 4.5),
            ["WarningAmber"] = Parse(Warn, "#E6B45D"),
            ["FaultRed"] = Parse(Down, "#E47777"),

            // A healthy marker is a dot, so it needs the 3:1 a non-text shape
            // needs. It stays apart from the accent: the accent is a button
            // fill, and a filled button must not read as a healthy service.
            ["Healthy"] = AtLeastOn(Parse(Up, "#5FC998"), 3.0, surface, card, raised),

            // Fields, cards and selected rows, by the job they do.
            ["RecessedSurface"] = derived["InsetBrush"],
            ["HintText"] = derived["GhostBrush"],
            ["SelectedSurface"] = derived["SelectedBrush"],

            // A card edge is decoration: it groups, and it says nothing about
            // whether something can be used. It has no contrast floor.
            ["CardBorder"] = border,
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
    public bool IsLight => Luminance(Parse(Surface, "#14191F")) > 0.5;

    /// <summary>
    /// The framework's own controls ask their theme for a few dozen colours by
    /// name. These answer those names with this palette's tokens, so a plain
    /// button, field, list, scroll bar or colour picker belongs to the window
    /// instead of to the theme it shipped with.
    /// </summary>
    public IReadOnlyDictionary<string, Color> FrameworkBrushes()
    {
        IReadOnlyDictionary<string, Color> token = Tokens();
        Color selectedHover = Derived()["SelectedHoverBrush"];

        return new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            // A plain button is a raised shape with an edge that can be used.
            ["ButtonBackground"] = token["PrimarySurface"],
            ["ButtonBackgroundPointerOver"] = token["RaisedSurface"],
            ["ButtonBackgroundPressed"] = token["RaisedSurface"],
            ["ButtonBackgroundDisabled"] = token["NavSurface"],
            ["ButtonForeground"] = token["MainText"],
            ["ButtonForegroundPointerOver"] = token["MainText"],
            ["ButtonForegroundPressed"] = token["MainText"],
            ["ButtonForegroundDisabled"] = token["HintText"],
            ["ButtonBorderBrush"] = token["ControlBorder"],
            ["ButtonBorderBrushPointerOver"] = token["ControlBorder"],
            ["ButtonBorderBrushPressed"] = token["ControlBorder"],

            // An accent button carries the accent, and its word the opposite
            // shade, exactly as the class in the styles does.
            ["AccentButtonBackground"] = token["AccentTeal"],
            ["AccentButtonBackgroundPointerOver"] = token["AccentTeal"],
            ["AccentButtonBackgroundPressed"] = token["AccentTeal"],
            ["AccentButtonForeground"] = token["OnPrimaryText"],
            ["AccentButtonForegroundPointerOver"] = token["OnPrimaryText"],
            ["AccentButtonForegroundPressed"] = token["OnPrimaryText"],
            ["AccentButtonBorderBrush"] = token["AccentTeal"],

            // A field is recessed into the card it sits on.
            ["TextControlBackground"] = token["RecessedSurface"],
            ["TextControlBackgroundPointerOver"] = token["RecessedSurface"],
            ["TextControlBackgroundFocused"] = token["RecessedSurface"],
            ["TextControlBackgroundDisabled"] = token["NavSurface"],
            ["TextControlBorderBrush"] = token["ControlBorder"],
            ["TextControlBorderBrushPointerOver"] = token["ControlBorder"],
            ["TextControlBorderBrushFocused"] = token["FocusRing"],
            ["TextControlBorderBrushDisabled"] = token["ControlBorder"],
            ["TextControlForeground"] = token["MainText"],
            ["TextControlForegroundPointerOver"] = token["MainText"],
            ["TextControlForegroundFocused"] = token["MainText"],
            ["TextControlForegroundDisabled"] = token["HintText"],
            ["TextControlPlaceholderForeground"] = token["HintText"],
            ["TextControlSelectionHighlightColor"] = token["SelectedSurface"],
            ["TextControlButtonForeground"] = token["MainText"],

            // A drop-down is a field until it opens, and a card when it does.
            ["ComboBoxBackground"] = token["RecessedSurface"],
            ["ComboBoxBackgroundPointerOver"] = token["RaisedSurface"],
            ["ComboBoxBackgroundPressed"] = token["RaisedSurface"],
            ["ComboBoxBackgroundDisabled"] = token["NavSurface"],
            ["ComboBoxBackgroundUnfocused"] = token["RecessedSurface"],
            ["ComboBoxBorderBrush"] = token["ControlBorder"],
            ["ComboBoxBorderBrushPointerOver"] = token["ControlBorder"],
            ["ComboBoxBorderBrushPressed"] = token["ControlBorder"],
            ["ComboBoxBorderBrushDisabled"] = token["ControlBorder"],
            ["ComboBoxForeground"] = token["MainText"],
            ["ComboBoxForegroundFocused"] = token["MainText"],
            ["ComboBoxForegroundFocusedPressed"] = token["MainText"],
            ["ComboBoxForegroundDisabled"] = token["HintText"],
            ["ComboBoxPlaceHolderForeground"] = token["HintText"],
            ["ComboBoxDropDownBackground"] = token["PrimarySurface"],
            ["ComboBoxDropDownBorderBrush"] = token["ControlBorder"],
            ["ComboBoxDropDownGlyphForeground"] = token["MutedText"],
            ["ComboBoxItemBackgroundPointerOver"] = token["RaisedSurface"],
            ["ComboBoxItemBackgroundSelected"] = token["SelectedSurface"],
            ["ComboBoxItemBackgroundSelectedPointerOver"] = selectedHover,
            ["ComboBoxItemForeground"] = token["MainText"],
            ["ComboBoxItemForegroundSelected"] = token["MainText"],

            // A tick is an accent fill with a word cut out of it.
            ["CheckBoxCheckBackgroundFillChecked"] = token["AccentTeal"],
            ["CheckBoxCheckBackgroundFillCheckedPointerOver"] = token["AccentTeal"],
            ["CheckBoxCheckBackgroundFillCheckedPressed"] = token["AccentTeal"],
            ["CheckBoxCheckGlyphForegroundChecked"] = token["OnPrimaryText"],
            ["CheckBoxCheckBackgroundFillUnchecked"] = token["RecessedSurface"],
            ["CheckBoxCheckBackgroundFillUncheckedPointerOver"] = token["RecessedSurface"],
            ["CheckBoxCheckBackgroundStrokeUnchecked"] = token["ControlBorder"],
            ["CheckBoxCheckBackgroundStrokeUncheckedPointerOver"] = token["ControlBorder"],
            ["CheckBoxForegroundUnchecked"] = token["MainText"],
            ["CheckBoxForegroundChecked"] = token["MainText"],

            // A scroll bar is a quiet strip until it is used.
            ["ScrollBarTrackFill"] = token["NavSurface"],
            ["ScrollBarThumbFillPointerOver"] = token["MutedText"],
            ["ScrollBarThumbFillPressed"] = token["MainText"],

            // Tables: a header band, a hairline, and a selected row in the same
            // tint as a selected tab.
            ["DataGridRowBackgroundBrush"] = Colors.Transparent,
            ["DataGridCellBackgroundBrush"] = Colors.Transparent,
            ["DataGridColumnHeaderBackgroundBrush"] = token["NavSurface"],
            ["DataGridColumnHeaderForegroundBrush"] = token["MutedText"],
            ["DataGridRowHoveredBackgroundColor"] = token["RaisedSurface"],
            ["DataGridRowSelectedBackgroundBrush"] = token["SelectedSurface"],
            ["DataGridRowSelectedHoveredBackgroundBrush"] = selectedHover,
            ["DataGridRowSelectedUnfocusedBackgroundBrush"] = token["SelectedSurface"],
            ["DataGridRowSelectedHoveredUnfocusedBackgroundBrush"] = selectedHover,
            ["DataGridGridLinesBrush"] = token["SubtleSeparator"],
            ["DataGridCellFocusVisualPrimaryBrush"] = token["FocusRing"],
            ["DataGridRowInvalidBrush"] = token["FaultRed"],
            ["DataGridCellInvalidBrush"] = token["FaultRed"],
        };
    }

    /// <summary>
    /// The few framework names that hold a colour rather than a brush. They
    /// are kept apart because a brush written into a colour key stops the
    /// control drawing at all.
    /// </summary>
    public IReadOnlyDictionary<string, Color> FrameworkColours()
    {
        IReadOnlyDictionary<string, Color> token = Tokens();

        return new Dictionary<string, Color>(StringComparer.Ordinal)
        {
            ["ScrollBarThumbBackgroundColor"] = token["MutedText"],
            ["ScrollBarPanningThumbBackgroundColor"] = token["MutedText"],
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

        // The shared tokens land under their own names, so a view asks for a
        // job ("the edge of a field") and every theme answers it.
        IReadOnlyDictionary<string, Color> tokens = palette.Tokens();

        foreach (var (key, colour) in tokens)
        {
            application.Resources[key + "Brush"] = new SolidColorBrush(colour);
            application.Resources[key + "Color"] = colour;
        }

        // The old role keys answer with the token's colour, so a view that still
        // names the role and one that names the job cannot drift apart. This
        // runs last: an alias must not undo a token that was raised for contrast.
        foreach (var (alias, colour) in palette.AliasColours())
        {
            application.Resources[alias] = new SolidColorBrush(colour);
            application.Resources[alias.Replace("Brush", "Color")] = colour;
        }

        // The controls the framework draws itself take the palette too. The
        // variant decides which of Fluent's own shades are left underneath,
        // and these names cover what the palette must own: a dark field on a
        // light page, a scroll bar in the system colour, a selected row in a
        // stray accent.
        application.RequestedThemeVariant = palette.IsLight ? ThemeVariant.Light : ThemeVariant.Dark;

        foreach (var (key, colour) in palette.FrameworkBrushes())
            application.Resources[key] = new SolidColorBrush(colour);

        foreach (var (key, colour) in palette.FrameworkColours())
            application.Resources[key] = colour;
    }
}
