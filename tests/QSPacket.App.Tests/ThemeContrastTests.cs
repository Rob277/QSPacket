using QSPacket.App.Services;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Every palette has to stay readable. The numbers are WCAG contrast ratios,
/// measured against the surface each shade is drawn on. Text a sysop reads is
/// held to 4.5, and the quiet shades to 3, which is the floor for large or
/// secondary text.
/// </summary>
public sealed class ThemeContrastTests
{
    private const double BodyText = 4.5;
    private const double QuietText = 3.0;

    public static TheoryData<string> Presets =>
        new(ThemePresets.All.Select(preset => preset.Name));

    private static ThemePalette Palette(string name) =>
        ThemePresets.All.First(preset => preset.Name == name).Palette;

    private static void Check(string name, double ratio, double floor, string what) =>
        Assert.True(ratio >= floor,
            $"{name}: {what} has a contrast of {ratio:0.0}:1, below the {floor:0.0}:1 floor");

    [Theory]
    [MemberData(nameof(Presets))]
    public void BodyTextReadsOnTheSurfaceAndThePanel(string name)
    {
        var palette = Palette(name);

        Check(name, ThemePalette.ContrastOf(palette.Text, palette.Surface), BodyText, "text on surface");
        Check(name, ThemePalette.ContrastOf(palette.Text, palette.Panel), BodyText, "text on panel");
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void MutedAndWarningTextReadWhereTheyAreDrawn(string name)
    {
        var palette = Palette(name);

        Check(name, ThemePalette.ContrastOf(palette.Muted, palette.Panel), QuietText, "muted on panel");
        Check(name, ThemePalette.ContrastOf(palette.Warn, palette.Surface), BodyText, "warning on surface");
        Check(name, ThemePalette.ContrastOf(palette.Down, palette.Surface), BodyText, "error on surface");
        Check(name, ThemePalette.ContrastOf(palette.Accent, palette.Surface), QuietText, "accent on surface");
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void TheDerivedQuietShadesAreLiftedToBeSeen(string name)
    {
        var palette = Palette(name);
        var derived = palette.Derived();

        var surface = palette.Derived().Count > 0
            ? ParseHex(palette.Surface)
            : ParseHex("#000000");

        Check(name, ThemePalette.Contrast(derived["GhostBrush"], surface), QuietText,
            "the ghost shade (timestamps, stat notes)");
        Check(name, ThemePalette.Contrast(derived["DisabledBrush"], surface), QuietText,
            "the disabled shade");
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void ButtonTextReadsOnTheAccent(string name)
    {
        var palette = Palette(name);
        var derived = palette.Derived();

        Check(name, ThemePalette.Contrast(derived["AccentTextBrush"], ParseHex(palette.Accent)),
            BodyText, "button text on the accent");
    }

    /// <summary>
    /// A field's edge has to read on the page behind it, on a card, on a raised
    /// row and against the field's own fill. One shade, four backgrounds.
    /// </summary>
    [Theory]
    [MemberData(nameof(Presets))]
    public void TheFieldEdgeReadsOnEverySurfaceItSitsOn(string name)
    {
        var palette = Palette(name);
        var derived = palette.Derived();

        var edge = derived["ControlBorderBrush"];

        Check(name, ThemePalette.Contrast(edge, ParseHex(palette.Surface)), QuietText,
            "the field edge on the canvas");
        Check(name, ThemePalette.Contrast(edge, derived["CardBrush"]), QuietText,
            "the field edge on a card");
        Check(name, ThemePalette.Contrast(edge, derived["HoverBrush"]), QuietText,
            "the field edge on a raised row");
        Check(name, ThemePalette.Contrast(edge, derived["InsetBrush"]), QuietText,
            "the field edge on the field's own fill");
    }

    /// <summary>
    /// The themes added for the shack: one for a dark room, one for a bright
    /// one. Named here so a rename cannot quietly drop them from the list.
    /// </summary>
    [Fact]
    public void TheNightAndShackThemesAreOffered()
    {
        Assert.Contains(ThemePresets.All, preset => preset.Name == "Night");
        Assert.Contains(ThemePresets.All, preset => preset.Name == "Shack");
    }

    /// <summary>
    /// Paper is the light theme, and the only one: its surface must stay lighter
    /// than its text, so a later edit cannot turn it into a seventh dark palette.
    /// The rest of the checks above run over it like every other preset.
    /// </summary>
    [Fact]
    public void ThePaperThemeIsTheLightOne()
    {
        var paper = Assert.Single(ThemePresets.All, preset => preset.Name == "Paper").Palette;

        Assert.True(ThemePalette.ContrastOf(paper.Surface, paper.Text) >= BodyText,
            "Paper: text on surface is below the body-text floor");

        Assert.True(paper.Derived()["GhostBrush"].R < 160,
            "Paper: the ghost shade must be dark ink, not a faded light grey");
    }

    private static Avalonia.Media.Color ParseHex(string hex) =>
        Avalonia.Media.Color.TryParse(hex, out var colour)
            ? colour
            : throw new InvalidOperationException($"{hex} is not a colour");
}
