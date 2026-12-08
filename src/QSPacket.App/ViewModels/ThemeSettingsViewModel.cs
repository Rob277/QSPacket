using System.Collections.ObjectModel;
using System.Reflection;
using Avalonia;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.App.Services;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The Theme tab: one row per colour in the window palette.
/// <para>
/// A change is previewed as soon as it is made, so the sysop sees the effect on
/// the window they are looking at. Nothing is written until the setup menu is
/// applied, and Cancel puts the saved palette back.
/// </para>
/// </summary>
public sealed partial class ThemeSettingsViewModel : ObservableObject
{
    private readonly string _path;
    private readonly string _storePath;
    private ThemePalette _saved;

    /// <summary>The sysop's own themes. The built-in ones are never written here.</summary>
    private readonly List<NamedTheme> _ownThemes;

    /// <summary>Set while the theme list is being rebuilt, so nothing is loaded.</summary>
    private bool _selecting;

    public ThemeSettingsViewModel(MainWindowViewModel main)
    {
        _path = AppTheme.PathFor(main.ConfigPath);
        _storePath = ThemeStore.PathFor(main.ConfigPath);
        _saved = AppTheme.Load(_path);
        _ownThemes = ThemeStore.Load(_storePath);

        foreach (var entry in _saved.Entries())
            Colors.Add(new ThemeColorRow(this, entry));

        foreach (var preset in ThemePresets.All) Themes.Add(preset);
        foreach (var theme in _ownThemes.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
            Themes.Add(theme);
    }

    public ObservableCollection<ThemeColorRow> Colors { get; } = [];

    /// <summary>
    /// The themes that can be loaded: the built-in ones first, then the sysop's
    /// own, alphabetically.
    /// </summary>
    public ObservableCollection<NamedTheme> Themes { get; } = [];

    /// <summary>Set when a theme is chosen; choosing one loads its colours.</summary>
    [ObservableProperty] private NamedTheme? _selectedTheme;

    /// <summary>The name to save the current colours under.</summary>
    [ObservableProperty] private string _newThemeName = "";

    /// <summary>What just happened, in one line.</summary>
    [ObservableProperty] private string _status = "";

    partial void OnSelectedThemeChanged(NamedTheme? value)
    {
        if (_selecting || value is null) return;

        foreach (var row in Colors)
        {
            var entry = value.Palette.Entries().FirstOrDefault(e => e.Key == row.Key);
            if (entry is not null && Color.TryParse(entry.Hex, out Color colour))
                row.SetColor(colour);
        }

        Preview();
        Status = $"Loaded '{value.Name}'.";
    }

    /// <summary>
    /// Saves the colours on screen under the typed name. It does not change the
    /// palette in use: Apply or OK does that, so Cancel still means nothing was
    /// changed.
    /// </summary>
    [RelayCommand]
    private void SaveTheme()
    {
        string name = NewThemeName.Trim();

        if (name.Length == 0)
        {
            Status = "Give the theme a name first.";
            return;
        }

        if (ThemePresets.All.Any(preset => preset.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
        {
            Status = $"'{name}' is a built-in theme. Choose another name.";
            return;
        }

        _ownThemes.RemoveAll(theme => theme.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var saved = new NamedTheme(name, Current);
        _ownThemes.Add(saved);

        try
        {
            ThemeStore.Save(_storePath, _ownThemes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not save the theme: {ex.Message}";
            return;
        }

        RefreshThemes(saved);
        NewThemeName = "";
        Status = $"Saved '{name}'. Press Apply or OK to make it the current theme.";
    }

    private void RefreshThemes(NamedTheme? select)
    {
        _selecting = true;
        try
        {
            Themes.Clear();
            foreach (var preset in ThemePresets.All) Themes.Add(preset);
            foreach (var theme in _ownThemes.OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase))
                Themes.Add(theme);

            SelectedTheme = select;
        }
        finally
        {
            _selecting = false;
        }
    }

    /// <summary>Where the palette is kept, shown so a sysop can back it up.</summary>
    public string Path => _path;

    /// <summary>The palette as it currently stands on screen.</summary>
    public ThemePalette Current
    {
        get
        {
            var palette = ThemePalette.Default;
            foreach (var row in Colors) palette.Set(row.Key, row.Hex);
            return palette;
        }
    }

    /// <summary>
    /// Applies the palette to every open window. A colour set from outside the
    /// UI thread still has to take effect there, where the resources live.
    /// </summary>
    internal void Preview()
    {
        if (Application.Current is not { } application) return;

        var palette = Current;

        if (Dispatcher.UIThread.CheckAccess())
        {
            AppTheme.Apply(application, palette);
            return;
        }

        Dispatcher.UIThread.Post(() => AppTheme.Apply(application, palette));
    }

    /// <summary>Puts the palette back to the one last saved.</summary>
    public void Revert()
    {
        var saved = _saved.Entries();

        foreach (var row in Colors)
        {
            var entry = saved.FirstOrDefault(e => e.Key == row.Key);
            if (entry is not null && Color.TryParse(entry.Hex, out Color colour))
                row.SetColor(colour);
        }

        Preview();
    }

    /// <summary>Writes the palette; called when the setup menu is applied.</summary>
    public void Save()
    {
        _saved = Current;
        AppTheme.Save(_path, _saved);
    }

    [RelayCommand]
    private void ResetToDefaults()
    {
        var defaults = ThemePalette.Default.Entries();

        foreach (var row in Colors)
        {
            var entry = defaults.FirstOrDefault(e => e.Key == row.Key);
            if (entry is not null && Color.TryParse(entry.Hex, out Color colour))
                row.SetColor(colour);
        }

        Preview();
    }
}

/// <summary>One colour in the theme editor: its label, its colour and its hex.</summary>
public sealed partial class ThemeColorRow : ObservableObject
{
    private readonly ThemeSettingsViewModel _owner;

    /// <summary>Set while the colour is being set from code, so nothing is previewed.</summary>
    private bool _setting;

    public ThemeColorRow(ThemeSettingsViewModel owner, ThemeEntry entry)
    {
        _owner = owner;
        Label = entry.Label;
        Key = entry.Key;

        if (Color.TryParse(entry.Hex, out Color colour))
            _color = colour;
    }

    public string Label { get; }

    /// <summary>The resource key this colour fills, e.g. AccentBrush.</summary>
    public string Key { get; }

    [ObservableProperty] private Color _color = Avalonia.Media.Colors.Gray;

    /// <summary>
    /// The colour's name, when it is one of the standard colours. Empty for a
    /// shade of the sysop's own, which has no name to show.
    /// </summary>
    public string Name =>
        KnownColors.TryGetValue(Color.ToUInt32(), out string? name) ? name : "";

    /// <summary>The standard colours, by value, so a picked one can be named.</summary>
    private static readonly IReadOnlyDictionary<uint, string> KnownColors = BuildKnownColors();

    private static Dictionary<uint, string> BuildKnownColors()
    {
        var map = new Dictionary<uint, string>();

        foreach (var property in typeof(Avalonia.Media.Colors)
                     .GetProperties(BindingFlags.Public | BindingFlags.Static))
        {
            if (property.PropertyType != typeof(Color)) continue;
            if (property.GetValue(null) is not Color colour) continue;

            // The first name wins: several names share a value (Gray and Grey).
            map.TryAdd(colour.ToUInt32(), property.Name);
        }

        return map;
    }

    /// <summary>
    /// The colour as text, for the palette file and for exact entry. Unusable
    /// text is refused and the last good colour is put back, so a half-typed hex
    /// never leaves the window in a strange state.
    /// </summary>
    public string Hex
    {
        get => $"#{Color.R:X2}{Color.G:X2}{Color.B:X2}";
        set
        {
            if (!Color.TryParse(value.Trim(), out Color parsed))
            {
                OnPropertyChanged();
                return;
            }

            Color = parsed;
        }
    }

    partial void OnColorChanged(Color value)
    {
        OnPropertyChanged(nameof(Hex));
        OnPropertyChanged(nameof(Name));

        if (_setting) return;

        _owner.Preview();
    }

    /// <summary>Sets the colour without previewing, for a reset or a revert.</summary>
    public void SetColor(Color colour)
    {
        _setting = true;
        try
        {
            Color = colour;
        }
        finally
        {
            _setting = false;
        }
    }
}
