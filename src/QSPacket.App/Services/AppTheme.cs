using System.Text.Json;
using Avalonia;
using Avalonia.Media;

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
/// Reads, writes and applies the window palette. It lives in
/// <c>theme.json</c>, beside the configuration.
/// </summary>
public static class AppTheme
{
    public const string FileName = "theme.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string PathFor(string configPath) =>
        Path.Combine(Path.GetDirectoryName(configPath) ?? ".", FileName);

    /// <summary>
    /// The saved palette, or the defaults when there is none. A file that cannot
    /// be read is not allowed to stop the application starting: the defaults are
    /// always usable.
    /// </summary>
    public static ThemePalette Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return ThemePalette.Default;

            return JsonSerializer.Deserialize<ThemePalette>(File.ReadAllText(path))
                   ?? ThemePalette.Default;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return ThemePalette.Default;
        }
    }

    public static void Save(string path, ThemePalette palette)
    {
        string? folder = Path.GetDirectoryName(path);
        if (folder is not null) Directory.CreateDirectory(folder);

        File.WriteAllText(path, JsonSerializer.Serialize(palette, Json));
    }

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
            if (Color.TryParse(entry.Hex, out Color colour))
                application.Resources[entry.Key] = new SolidColorBrush(colour);
        }
    }
}
