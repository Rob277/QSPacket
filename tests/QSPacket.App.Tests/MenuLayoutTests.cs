using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The menus are edited by hand, so a rule that lives only in a comment drifts.
/// These tests read the window's own XAML and hold the three promises the menus
/// make: one letter per entry, a way into every Setup section, and an ellipsis
/// only where something is asked for before the action runs.
/// </summary>
public class MenuLayoutTests
{
    /// <summary>
    /// Entries that end in an ellipsis because they ask for a file, a choice or
    /// a confirmation before the action happens. An entry that merely opens a
    /// window does not belong here: it takes no more input, so it carries no
    /// ellipsis.
    /// </summary>
    private static readonly string[] EllipsisAllowed =
    [
        "Reload Configuration…",   // shows the diff and asks before applying
        "Save Diagnostics…",      // asks for a path
        "Save Console Log…",      // asks for a path
        "Back Up Node Data…",     // asks for a path
        "Restore Node Data…",     // asks for a path and a confirmation
        "Connect to a station…",  // asks for the station and port
        "Send a file (YAPP)…",    // asks for a file
    ];

    [Fact]
    public void Every_menu_letter_is_unique_within_its_menu()
    {
        var errors = new List<string>();

        foreach (var group in Entries().GroupBy(entry => entry.Menu))
        {
            foreach (var clash in group
                         .Where(entry => entry.Letter is not null)
                         .GroupBy(entry => char.ToUpperInvariant(entry.Letter!.Value))
                         .Where(letters => letters.Count() > 1))
            {
                errors.Add(
                    $"{group.Key}: '{clash.Key}' is used by " +
                    string.Join(" and ", clash.Select(entry => entry.Header)));
            }
        }

        Assert.True(errors.Count == 0, string.Join(Environment.NewLine, errors));
    }

    [Fact]
    public void Every_entry_that_is_not_a_binding_has_a_letter()
    {
        foreach (var entry in Entries().Where(entry => !entry.IsBinding && entry.Letter is null))
            Assert.Fail($"The menu entry '{entry.Header}' has no letter to press.");
    }

    [Fact]
    public void Exactly_the_known_headers_are_bindings()
    {
        // Seven computed headers: the text size parent and its three steps, the
        // two notices toggles that name their own state, and the sidebar entry
        // that says whether it will hide or show. The panel lines went with the
        // side panels: the workspaces replaced them. A new binding means a new
        // menu entry whose letter nothing checks, so it has to be counted.
        Assert.Equal(7, Entries().Count(entry => entry.IsBinding));
    }

    [Fact]
    public void Every_setup_section_has_a_menu_path()
    {
        List<string> sections = SetupSections();

        Assert.NotEmpty(sections);

        var routes = MenuText()
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Contains("OpenSetupSectionCommand", StringComparison.Ordinal))
            .Select(line => Parameter(line, "CommandParameter"))
            .Where(parameter => parameter.Length > 0)
            .ToList();

        foreach (string section in sections)
        {
            Assert.True(
                routes.Any(route => route.Equals(section, StringComparison.OrdinalIgnoreCase)),
                $"No Setup menu entry opens the {section} section.");
        }

        foreach (string route in routes)
        {
            Assert.True(
                sections.Any(section => section.Equals(route, StringComparison.OrdinalIgnoreCase)),
                $"The Setup menu names a section the window does not have: {route}.");
        }
    }

    [Fact]
    public void An_ellipsis_means_an_action_asks_for_something_first()
    {
        var unexpected = Entries()
            .Where(entry => !entry.IsBinding && entry.Header.EndsWith('…'))
            .Select(entry => entry.Header.Replace("_", ""))
            .Where(header => !EllipsisAllowed.Contains(header))
            .ToList();

        Assert.True(
            unexpected.Count == 0,
            "These entries open a window or act at once, so they carry no ellipsis: " +
            string.Join(", ", unexpected));
    }

    // ------------------------------------------------------------------ parse

    private sealed record MenuEntry(string Menu, string Header, bool IsBinding, char? Letter);

    private static List<MenuEntry> Entries()
    {
        var entries = new List<MenuEntry>();
        string? menu = null;

        foreach (string raw in File.ReadAllLines(WindowPath()))
        {
            string line = raw.TrimEnd();
            string text = line.Trim();

            if (text.StartsWith("</Menu>", StringComparison.Ordinal)) break;
            if (!text.StartsWith("<MenuItem ", StringComparison.Ordinal)) continue;

            int indent = line.Length - line.TrimStart().Length;

            // A top-level menu is the first level inside <Menu>; its children
            // carry a larger indent, at any depth.
            if (indent == 12)
            {
                menu = Header(text);
                continue;
            }

            if (menu is null) continue;

            string header = Header(text);
            bool binding = header.Contains("Binding", StringComparison.Ordinal);

            entries.Add(new MenuEntry(
                menu,
                header,
                binding,
                binding ? null : Mnemonic(header)));
        }

        return entries;
    }

    private static string Header(string line)
    {
        int at = line.IndexOf("Header=\"", StringComparison.Ordinal);
        if (at < 0) return "";

        int start = at + "Header=\"".Length;
        int end = line.IndexOf('"', start);
        return end < 0 ? "" : line[start..end];
    }

    private static string Parameter(string line, string name)
    {
        int at = line.IndexOf(name + "=\"", StringComparison.Ordinal);
        if (at < 0) return "";

        int start = at + name.Length + 2;
        int end = line.IndexOf('"', start);
        return end < 0 ? "" : line[start..end];
    }

    /// <summary>The letter after the first underscore, or null when there is none.</summary>
    private static char? Mnemonic(string header)
    {
        int underscore = header.IndexOf('_');
        if (underscore < 0 || underscore + 1 >= header.Length) return null;

        char letter = header[underscore + 1];
        return char.IsLetter(letter) ? letter : null;
    }

    /// <summary>The section names the Setup window shows, from its own XAML.</summary>
    private static List<string> SetupSections()
    {
        string path = Path.Combine(
            RepoRoot(), "src", "QSPacket.App", "Views", "SetupMenuWindow.axaml");

        Assert.True(File.Exists(path), $"Expected the Setup window at {path}.");

        var sections = new List<string>();

        foreach (string line in File.ReadLines(path))
        {
            string text = line.Trim();
            if (!text.StartsWith("<ListBoxItem Content=\"", StringComparison.Ordinal)) continue;

            int start = text.IndexOf('"') + 1;
            int end = text.IndexOf('"', start);
            sections.Add(text[start..end]);
        }

        return sections;
    }

    private static string MenuText() => File.ReadAllText(WindowPath());

    private static string WindowPath() =>
        Path.Combine(RepoRoot(), "src", "QSPacket.App", "Views", "MainWindow.axaml");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "QSPacket.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        return dir!.FullName;
    }
}
