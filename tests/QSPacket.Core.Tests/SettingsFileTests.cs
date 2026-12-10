using System.Text.Json;
using QSPacket.Core.Config;
using QSPacket.Core.Settings;
using QSPacket.Core.Shell;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// One settings file beside the configuration, and the one-time move out of
/// the three files older versions wrote.
/// </summary>
public class SettingsFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-settings-" + Guid.NewGuid().ToString("N"));

    private string Config => Path.Combine(_dir, "qspacket.cfg");

    private string Settings => AppSettings.PathIn(_dir);

    public void Dispose()
    {
        try { if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
    }

    [Fact]
    public void No_file_and_no_old_files_means_the_shipped_settings()
    {
        Assert.False(AppSettings.MigrateLegacy(Config));

        Assert.False(File.Exists(Settings));

        ShellState layout = ShellStore.Load(ShellStore.PathFor(Config));
        Assert.Equal(ShellLimits.DefaultLeftWidth, layout.LeftWidth);
        Assert.Equal(100, layout.TextScalePercent);

        Assert.Empty(new ConfigNoteStore(_dir).Dismissed());
    }

    [Fact]
    public void The_three_old_files_are_moved_in_and_deleted()
    {
        Directory.CreateDirectory(_dir);

        File.WriteAllText(
            Path.Combine(_dir, "shell.json"),
            "{ \"LeftCollapsed\": true, \"TextScalePercent\": 120 }");

        File.WriteAllText(
            Path.Combine(_dir, "theme.json"),
            "{ \"Accent\": \"#123456\", \"Surface\": \"#101010\" }");

        File.WriteAllText(
            Path.Combine(_dir, "qspacket.notes.json"),
            "[\"no-ports\",\"no-callsign\"]");

        Assert.True(AppSettings.MigrateLegacy(Config));

        Assert.True(File.Exists(Settings));
        Assert.False(File.Exists(Path.Combine(_dir, "shell.json")));
        Assert.False(File.Exists(Path.Combine(_dir, "theme.json")));
        Assert.False(File.Exists(Path.Combine(_dir, "qspacket.notes.json")));

        ShellState layout = ShellStore.Load(Settings);
        Assert.True(layout.LeftCollapsed);
        Assert.Equal(120, layout.TextScalePercent);

        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Settings));
        Assert.Equal("#123456", document.RootElement.GetProperty("theme").GetProperty("Accent").GetString());

        Assert.Equal(
            ["no-callsign", "no-ports"],
            new ConfigNoteStore(_dir).Dismissed().OrderBy(id => id, StringComparer.Ordinal));
    }

    /// <summary>A second start must not move an old file back over a newer choice.</summary>
    [Fact]
    public void A_section_already_in_the_new_file_wins()
    {
        Directory.CreateDirectory(_dir);

        File.WriteAllText(Settings, "{ \"theme\": { \"Accent\": \"#00FF00\" } }");
        File.WriteAllText(Path.Combine(_dir, "theme.json"), "{ \"Accent\": \"#FF0000\" }");

        AppSettings.MigrateLegacy(Config);

        // The section already there was kept, and the leftover file was removed.
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(Settings));
        Assert.Equal("#00FF00", document.RootElement.GetProperty("theme").GetProperty("Accent").GetString());
        Assert.False(File.Exists(Path.Combine(_dir, "theme.json")));
    }

    [Fact]
    public void Writing_one_section_keeps_the_others()
    {
        ShellStore.Save(Settings, new ShellState { LeftWidth = 500 });
        new ConfigNoteStore(_dir).Dismiss("no-ports");
        ShellStore.Save(Settings, new ShellState { LeftWidth = 300, TextScalePercent = 130 });

        Assert.Contains("no-ports", new ConfigNoteStore(_dir).Dismissed());
        Assert.Equal(300, ShellStore.Load(Settings).LeftWidth);
        Assert.Equal(130, ShellStore.Load(Settings).TextScalePercent);
    }

    /// <summary>A bad file must not stop the node, and must not be overwritten.</summary>
    [Fact]
    public void A_bad_file_reads_as_the_defaults_and_is_kept()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Settings, "not json at all");
        File.WriteAllText(Path.Combine(_dir, "shell.json"), "{ \"LeftCollapsed\": true }");

        Assert.Equal(ShellLimits.DefaultLeftWidth, ShellStore.Load(Settings).LeftWidth);
        Assert.Empty(new ConfigNoteStore(_dir).Dismissed());
        Assert.False(new ConfigNoteStore(_dir).Dismiss("no-ports"));

        Assert.False(AppSettings.MigrateLegacy(Config));

        // The old file and the bad one are both still there to be looked at.
        Assert.True(File.Exists(Path.Combine(_dir, "shell.json")));
        Assert.Equal("not json at all", File.ReadAllText(Settings));
    }
}
