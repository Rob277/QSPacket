using QSPacket.App.Services;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The token layer holds one value for one job in every shipped theme. These
/// tests check the three promises that makes: an old role key and its token
/// are the same colour, the raised colours stay readable, and every colour the
/// converters ask for by name exists.
/// </summary>
public class TokenAliasTests
{
    public static TheoryData<string> Presets()
    {
        var data = new TheoryData<string>();
        foreach (var preset in ThemePresets.All) data.Add(preset.Name);
        return data;
    }

    private static ThemePalette Palette(string name) =>
        ThemePresets.All.First(p => p.Name == name).Palette;

    [Theory]
    [MemberData(nameof(Presets))]
    public void EveryOldRoleKeyIsTheTokenThatOwnsIt(string preset)
    {
        ThemePalette palette = Palette(preset);
        IReadOnlyDictionary<string, Avalonia.Media.Color> tokens = palette.Tokens();
        IReadOnlyDictionary<string, Avalonia.Media.Color> aliases = palette.AliasColours();

        foreach (var (alias, token) in ThemePalette.Aliases)
        {
            Assert.True(tokens.ContainsKey(token), $"{preset}: the token {token} is missing.");
            Assert.True(aliases.ContainsKey(alias), $"{preset}: {alias} is not published.");
            Assert.Equal(tokens[token], aliases[alias]);
        }

        // Every alias is answered, so no view keeps a colour the tokens ignore.
        Assert.Equal(ThemePalette.Aliases.Count, aliases.Count);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void TheRaisedColoursHoldTheirContrastInEveryPreset(string preset)
    {
        ThemePalette palette = Palette(preset);
        IReadOnlyDictionary<string, Avalonia.Media.Color> tokens = palette.Tokens();

        Avalonia.Media.Color raised = tokens["RaisedSurface"];
        Avalonia.Media.Color surface = tokens["AppBackground"];

        // The field edge sits on the canvas, on a card and on a raised row.
        double border = new[]
        {
            ThemePalette.Contrast(tokens["ControlBorder"], surface),
            ThemePalette.Contrast(tokens["ControlBorder"], tokens["PrimarySurface"]),
            ThemePalette.Contrast(tokens["ControlBorder"], raised),
        }.Min();

        Assert.True(border >= 3.0, $"{preset}: ControlBorder is {border:0.00}:1.");

        // The focus ring and the selected-row bar are drawn on the surface.
        double ring = ThemePalette.Contrast(tokens["FocusRing"], surface);
        Assert.True(ring >= 3.5, $"{preset}: FocusRing is {ring:0.00}:1.");

        double selection = ThemePalette.Contrast(tokens["SelectionIndicator"], raised);
        Assert.True(selection >= 3.0, $"{preset}: SelectionIndicator is {selection:0.00}:1.");

        // Text on the accent is a fill, so it needs the stronger floor.
        double onAccent = ThemePalette.Contrast(tokens["OnPrimaryText"], tokens["AccentTeal"]);
        Assert.True(onAccent >= 5.0, $"{preset}: OnPrimaryText is {onAccent:0.00}:1.");

        // A healthy marker is a shape on a card, so 3:1 is its floor.
        double healthy = ThemePalette.Contrast(tokens["Healthy"], tokens["PrimarySurface"]);
        Assert.True(healthy >= 3.0, $"{preset}: Healthy is {healthy:0.00}:1.");
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void EveryPresetNamesTheCardEdge(string preset)
    {
        // A card edge is decoration, so it has no floor, but it must exist:
        // a missing token would fall back to the shipped dark shade.
        Assert.True(Palette(preset).Tokens().ContainsKey("CardBorder"), preset);
    }

    [Theory]
    [MemberData(nameof(Presets))]
    public void EveryColourTheConvertersAskForResolves(string preset)
    {
        // The converters look these names up by hand, so a theme that lacks one
        // would quietly draw the shipped dark shade instead.
        string[] keys =
        [
            "UpBrush", "DownBrush", "WarnBrush", "MutedBrush",
            "AccentBrush", "TextBrush",
        ];

        ThemePalette palette = Palette(preset);

        var published = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in palette.Entries()) published.Add(entry.Key);
        foreach (var key in palette.Derived().Keys) published.Add(key);
        foreach (var key in palette.Tokens().Keys)
        {
            published.Add(key + "Brush");
            published.Add(key + "Color");
        }

        foreach (string key in keys)
        {
            Assert.True(published.Contains(key), $"{preset}: the converter key {key} does not resolve.");
        }
    }
}
