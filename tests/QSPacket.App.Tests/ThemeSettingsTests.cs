using Avalonia.Media;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Theme tab's palette: reading and writing it, and what a colour row does
/// with input it cannot use.
/// </summary>
public class ThemeSettingsTests
{
    private static string TempConfig()
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "qspacket-theme-" + Guid.NewGuid().ToString("N"));

        return Path.Combine(folder, "qspacket.cfg");
    }

    private static ThemeSettingsViewModel Editor(string configPath) =>
        new(new MainWindowViewModel { ConfigPath = configPath });

    [Fact]
    public void NoSavedTheme_MeansTheShippedPalette()
    {
        var palette = AppTheme.Load(AppTheme.PathFor(TempConfig()));

        Assert.Equal(ThemePalette.Default.Accent, palette.Accent);
        Assert.Equal("#55C7AD", palette.Accent);
    }

    [Fact]
    public void ASavedPalette_ComesBackUnchanged()
    {
        string path = AppTheme.PathFor(TempConfig());

        var palette = ThemePalette.Default;
        palette.Accent = "#FF8800";
        palette.Surface = "#101010";

        AppTheme.Save(path, palette);
        var reloaded = AppTheme.Load(path);

        Assert.Equal("#FF8800", reloaded.Accent);
        Assert.Equal("#101010", reloaded.Surface);
    }

    [Fact]
    public void ABrokenThemeFile_DoesNotStopTheApplicationStarting()
    {
        string path = AppTheme.PathFor(TempConfig());
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "this is not json");

        Assert.Equal(ThemePalette.Default.Accent, AppTheme.Load(path).Accent);
    }

    [Fact]
    public void AnUnusableHexIsRefused_AndTheLastColourIsKept()
    {
        var editor = Editor(TempConfig());
        var accent = editor.Colors.Single(row => row.Key == "AccentBrush");

        accent.Hex = "#FF0000";
        Assert.Equal(Color.Parse("#FF0000"), accent.Color);

        accent.Hex = "not a colour";

        Assert.Equal(Color.Parse("#FF0000"), accent.Color);
        Assert.Equal("#FF0000", accent.Hex);
    }

    [Fact]
    public void TheShippedThemesAreOffered()
    {
        var editor = Editor(TempConfig());

        foreach (string name in new[] { "Default", "Midnight", "Amber", "Phosphor" })
            Assert.Contains(editor.Themes, theme => theme.Name == name);
    }

    [Fact]
    public void ChoosingAThemeLoadsItsColours()
    {
        var editor = Editor(TempConfig());
        var accent = editor.Colors.Single(row => row.Key == "AccentBrush");

        editor.SelectedTheme = editor.Themes.Single(theme => theme.Name == "Amber");

        Assert.Equal("#D8A657", accent.Hex);
        Assert.Contains("Amber", editor.Status);
    }

    [Fact]
    public void SavingAThemeStoresItAndOffersItNextTime()
    {
        string config = TempConfig();

        var editor = Editor(config);
        editor.Colors.Single(row => row.Key == "AccentBrush").Hex = "#123456";
        editor.NewThemeName = "Mine";
        editor.SaveThemeCommand.Execute(null);

        Assert.Contains(editor.Themes, theme => theme.Name == "Mine");
        Assert.Equal("Mine", editor.SelectedTheme?.Name);
        Assert.True(File.Exists(ThemeStore.PathFor(config)));

        // A new editor sees the saved theme, with its colours intact.
        var reopened = Editor(config);
        var mine = Assert.Single(reopened.Themes, theme => theme.Name == "Mine");
        Assert.Equal("#123456", mine.Palette.Accent);
    }

    [Fact]
    public void ABuiltInNameCannotBeOverwritten()
    {
        var editor = Editor(TempConfig());
        editor.NewThemeName = "Amber";

        editor.SaveThemeCommand.Execute(null);

        Assert.Contains("built-in", editor.Status);
        Assert.Single(editor.Themes, theme => theme.Name == "Amber");
    }

    [Fact]
    public void AThemeNeedsAName()
    {
        var editor = Editor(TempConfig());
        editor.NewThemeName = "   ";

        editor.SaveThemeCommand.Execute(null);

        Assert.Contains("name", editor.Status, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AStandardColourIsShownByName()
    {
        var editor = Editor(TempConfig());
        var accent = editor.Colors.Single(row => row.Key == "AccentBrush");

        accent.Color = Colors.Red;
        Assert.Equal("Red", accent.Name);

        // A shade of the sysop's own has no name to show.
        accent.Color = Color.Parse("#4FA3D1");
        Assert.Equal("", accent.Name);
    }

    [Fact]
    public void ResetPutsTheShippedPaletteBack()
    {
        var editor = Editor(TempConfig());
        var accent = editor.Colors.Single(row => row.Key == "AccentBrush");
        accent.Hex = "#FF0000";

        editor.ResetToDefaultsCommand.Execute(null);

        Assert.Equal(ThemePalette.Default.Accent, accent.Hex);
    }

    [Fact]
    public void SavingWritesThePaletteBesideTheConfiguration()
    {
        string config = TempConfig();
        var editor = Editor(config);

        editor.Colors.Single(row => row.Key == "BorderBrush").Hex = "#123456";
        editor.Save();

        string path = AppTheme.PathFor(config);
        Assert.True(File.Exists(path));
        Assert.Equal("#123456", AppTheme.Load(path).Border);
    }

    [Fact]
    public void RevertingPutsBackTheLastSavedPalette()
    {
        string config = TempConfig();
        var editor = Editor(config);

        editor.Colors.Single(row => row.Key == "AccentBrush").Hex = "#FF0000";
        editor.Save();

        editor.Colors.Single(row => row.Key == "AccentBrush").Hex = "#00FF00";
        editor.Revert();

        Assert.Equal("#FF0000", editor.Colors.Single(row => row.Key == "AccentBrush").Hex);
    }

    /// <summary>
    /// The shades the window needs but the Theme tab does not list. Every one
    /// has to exist, or a style that asks for it draws nothing.
    /// </summary>
    [Fact]
    public void EveryDerivedShadeExists()
    {
        var derived = ThemePalette.Default.Derived();

        foreach (string key in new[]
                 {
                     "CardBrush", "InsetBrush", "SelectedBrush", "SelectedHoverBrush",
                     "ActiveTileBrush", "HoverBrush", "LineBrush", "GhostBrush",
                     "AccentTextBrush",
                 })
        {
            Assert.True(derived.ContainsKey(key), $"{key} is missing");
        }
    }

    /// <summary>
    /// The whole point of deriving them: a change on the Theme tab has to reach
    /// the parts of the window the tab does not name.
    /// </summary>
    [Fact]
    public void ANewAccent_RepaintsTheSelectedTab()
    {
        var palette = ThemePalette.Default;
        Color before = palette.Derived()["SelectedBrush"];

        palette.Accent = "#D8A657";

        Assert.NotEqual(before, palette.Derived()["SelectedBrush"]);
    }

    [Fact]
    public void ANewSurface_RepaintsTheCardsAndInsets()
    {
        var palette = ThemePalette.Default;
        var before = palette.Derived();

        palette.Surface = "#101418";
        var after = palette.Derived();

        Assert.NotEqual(before["CardBrush"], after["CardBrush"]);
        Assert.NotEqual(before["InsetBrush"], after["InsetBrush"]);
        Assert.NotEqual(before["LineBrush"], after["LineBrush"]);
    }

    /// <summary>
    /// Text on an accent button must not disappear into it, whatever accent the
    /// sysop picks.
    /// </summary>
    [Fact]
    public void TextOnAnAccentButton_TakesTheOppositeBrightness()
    {
        static double Brightness(Color colour) =>
            (0.2126 * colour.R + 0.7152 * colour.G + 0.0722 * colour.B) / 255.0;

        var light = ThemePalette.Default;
        light.Accent = "#4FA3D1";
        Assert.True(Brightness(light.Derived()["AccentTextBrush"]) < Brightness(Color.Parse("#4FA3D1")));

        var dark = ThemePalette.Default;
        dark.Accent = "#203040";
        Assert.True(Brightness(dark.Derived()["AccentTextBrush"]) > Brightness(Color.Parse("#203040")));
    }

    /// <summary>
    /// A palette file that cannot be parsed cannot leave a derived shade black:
    /// each one falls back to the shipped value.
    /// </summary>
    [Fact]
    public void AnUnreadableColour_StillGivesUsableShades()
    {
        var palette = new ThemePalette { Surface = "not a colour", Accent = "nope" };

        var derived = palette.Derived();

        Assert.Equal(ThemePalette.Default.Derived()["InsetBrush"], derived["InsetBrush"]);
        Assert.Equal(ThemePalette.Default.Derived()["SelectedBrush"], derived["SelectedBrush"]);
    }
}
