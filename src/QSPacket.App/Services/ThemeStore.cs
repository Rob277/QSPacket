using System.Text.Json;

namespace QSPacket.App.Services;

/// <summary>A palette the sysop can pick by name.</summary>
public sealed record NamedTheme(string Name, ThemePalette Palette)
{
    public override string ToString() => Name;
}

/// <summary>
/// The themes that ship with the application, so the editor has something to
/// offer before anything has been saved.
/// </summary>
public static class ThemePresets
{
    public static IReadOnlyList<NamedTheme> All { get; } =
    [
        new("Default", ThemePalette.Default),

        new("Midnight", new ThemePalette
        {
            Surface = "#0B0D10",
            Panel = "#131720",
            Border = "#232B38",
            Text = "#C7D2E0",
            Muted = "#79859A",
            Accent = "#5A8FE0",
            Up = "#5FB878",
            Down = "#D16B6B",
            Warn = "#D8B15F",
        }),

        new("Amber", new ThemePalette
        {
            Surface = "#17130E",
            Panel = "#201A12",
            Border = "#3A3024",
            Text = "#E8D9BE",
            Muted = "#A08B6A",
            Accent = "#D8A657",
            Up = "#8FB573",
            Down = "#C97B6B",
            Warn = "#E0B96B",
        }),

        new("Phosphor", new ThemePalette
        {
            Surface = "#0C1411",
            Panel = "#12201A",
            Border = "#1F332A",
            Text = "#CFEFDF",
            Muted = "#6F9585",
            Accent = "#57D68D",
            Up = "#57D68D",
            Down = "#D1786B",
            Warn = "#D1C25F",
        }),
    ];
}

/// <summary>
/// The sysop's saved themes, in <c>themes.json</c> beside the configuration.
/// <para>
/// Kept apart from <c>theme.json</c>: that file is the one palette in use, while
/// this is the shelf of ones to choose from.
/// </para>
/// </summary>
public static class ThemeStore
{
    public const string FileName = "themes.json";

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string PathFor(string configPath) =>
        Path.Combine(Path.GetDirectoryName(configPath) ?? ".", FileName);

    /// <summary>
    /// The saved themes, or an empty shelf. A file that cannot be read is not
    /// allowed to stop the editor opening.
    /// </summary>
    public static List<NamedTheme> Load(string path)
    {
        try
        {
            if (!File.Exists(path)) return [];

            return JsonSerializer.Deserialize<List<NamedTheme>>(File.ReadAllText(path)) ?? [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public static void Save(string path, IEnumerable<NamedTheme> themes)
    {
        string? folder = Path.GetDirectoryName(path);
        if (folder is not null) Directory.CreateDirectory(folder);

        File.WriteAllText(path, JsonSerializer.Serialize(themes.ToList(), Json));
    }
}
