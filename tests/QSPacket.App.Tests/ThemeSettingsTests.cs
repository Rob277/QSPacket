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
        Assert.Equal("#4FA3D1", palette.Accent);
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
}
