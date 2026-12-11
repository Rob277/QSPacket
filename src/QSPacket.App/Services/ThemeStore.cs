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

        // Red on black, for a shack lit by a red lamp or a night watch where
        // white light costs the operator's dark adaptation. Text is a warm
        // off-white-red rather than pure red, because a page of saturated red
        // at 12 point is hard to read for long. The up shade is amber so a
        // healthy lamp stays distinct from the red of a fault.
        new("Night", new ThemePalette
        {
            Surface = "#0A0405",
            Panel = "#160A0C",
            Border = "#5A2A2C",
            Text = "#F2B0A8",
            Muted = "#C08079",
            Accent = "#FF7A5C",
            Up = "#FFA552",
            Down = "#FF6B6B",
            Warn = "#FFC46B",
        }),

        // The opposite trade: no subtlety at all, for a bright room, a small
        // screen or a sysop who needs the difference between a lamp that is on
        // and one that is off to be unmistakable. Black, white, and one strong
        // colour per meaning.
        new("Shack", new ThemePalette
        {
            Surface = "#000000",
            Panel = "#0A0A0A",
            Border = "#7A7A7A",
            Text = "#FFFFFF",
            Muted = "#C8C8C8",
            Accent = "#FFD400",
            Up = "#00E676",
            Down = "#FF5252",
            Warn = "#FFC400",
        }),

        // Paper: dark ink on a warm white page, for a bright room, a projector
        // or a sysop who reads better on light backgrounds. The surface is warm
        // rather than pure white, because a white window at full brightness is
        // the glare this preset exists to avoid. Every shade is a dark version
        // of the same meaning, so the lamps keep their meaning: green is up, red
        // is down, amber is a warning.
        new("Paper", new ThemePalette
        {
            Surface = "#FBF9F5",
            Panel = "#FFFFFF",
            Border = "#C9C3B8",
            Text = "#1C2024",
            Muted = "#5C6266",
            Accent = "#1F6FB2",
            Up = "#1E7A45",
            Down = "#B3261E",
            Warn = "#8A5A00",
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
