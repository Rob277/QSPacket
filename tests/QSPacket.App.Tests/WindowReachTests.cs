using System.Reflection;
using System.Windows.Input;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Shell;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Every window the sidebar's TOOLS group, the Setup menu or the About entry
/// opens must be reachable three ways: a menu entry, a command binding that
/// resolves, and an entry in the command palette. A menu entry whose binding
/// broke would look right and do nothing.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class WindowReachTests
{
    /// <summary>One way into a window: the menu's command, its parameter, and the palette key.</summary>
    private sealed record Reach(string Command, string? Parameter, string Key);

    private static readonly Reach[] Windows =
    [
        new("ShowMailboxCommand", null, "mailbox"),
        new("OpenForwardingCommand", null, "forwarding"),
        new("OpenStatisticsCommand", null, "statistics"),
        new("OpenMapCommand", null, "map"),
        new("OpenLogCommand", null, "log"),
        new("OpenSetupMenuCommand", null, "setup"),
        new("OpenSetupWizardCommand", null, "wizard"),
        new("OpenApplicationsCommand", null, "applications"),
        new("OpenSetupSectionCommand", "station", "setup:station"),
        new("OpenSetupSectionCommand", "start", "setup:start"),
        new("OpenSetupSectionCommand", "ports", "setup:ports"),
        new("OpenSetupSectionCommand", "beacons", "setup:beacons"),
        new("OpenSetupSectionCommand", "network", "setup:network"),
        new("OpenSetupSectionCommand", "callsigns", "setup:callsigns"),
        new("OpenSetupSectionCommand", "models", "setup:models"),
        new("OpenSetupSectionCommand", "theme", "setup:theme"),
        new("ShowAboutCommand", null, "about"),
    ];

    [Fact]
    public Task Every_window_has_a_bound_menu_entry_and_a_palette_entry() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-reach-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow { DataContext = vm, Width = vm.StartWindowWidth, Height = vm.StartWindowHeight };
        window.Show();
        Settle(window);

        try
        {
            // The markup in file order and the loaded menu in depth-first order
            // name the same entries, so an entry can be paired with its control.
            List<Markup> markup = MenuMarkup();
            List<MenuItem> loaded = MenuEntries(window);

            Assert.Equal(markup.Count, loaded.Count);

            foreach (Reach reach in Windows)
            {
                int index = markup.FindIndex(entry =>
                    entry.Command == reach.Command && entry.Parameter == (reach.Parameter ?? ""));

                Assert.True(index >= 0,
                    $"No menu entry binds {reach.Command} with parameter '{reach.Parameter}'.");
                Assert.NotNull(loaded[index].Command);

                ICommand? command = CommandOf(vm, reach.Command);
                Assert.NotNull(command);

                PaletteItem screen = Assert.Single(CommandPalette.Catalogue, item => item.Key == reach.Key);
                Assert.Equal(PaletteKind.Screen, screen.Kind);
            }

            // No menu entry that names a command is left unbound.
            for (int i = 0; i < markup.Count; i++)
            {
                if (markup[i].Command is null) continue;
                Assert.True(loaded[i].Command is not null,
                    $"The menu entry '{markup[i].Header}' binds {markup[i].Command}, and it did not resolve.");
            }
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// The Setup menu lists one entry per section, and each entry names a section
    /// the Setup window has. The palette must name the same sections.
    /// </summary>
    [Fact]
    public void Every_setup_route_in_the_menu_is_a_palette_key()
    {
        var routes = MenuMarkup()
            .Where(entry => entry.Command == "OpenSetupSectionCommand" && entry.Parameter.Length > 0)
            .Select(entry => entry.Parameter)
            .ToList();

        Assert.NotEmpty(routes);

        foreach (string route in routes)
            Assert.Contains(CommandPalette.Catalogue, item => item.Key == "setup:" + route);
    }

    private sealed record Markup(string Header, string? Command, string Parameter);

    /// <summary>
    /// Every MenuItem element in the window's markup, in file order. An element
    /// can span several lines, so each one is read whole before its attributes.
    /// </summary>
    private static List<Markup> MenuMarkup()
    {
        string all = File.ReadAllText(RepoPath("src", "QSPacket.App", "Views", "MainWindow.axaml"));
        int end = all.IndexOf("</Menu>", StringComparison.Ordinal);
        string menu = end < 0 ? all : all[..end];

        var entries = new List<Markup>();

        foreach (System.Text.RegularExpressions.Match match in
                 System.Text.RegularExpressions.Regex.Matches(menu, "<MenuItem\\b[^>]*>",
                     System.Text.RegularExpressions.RegexOptions.Singleline))
        {
            string element = System.Text.RegularExpressions.Regex.Replace(match.Value, "\\s+", " ");
            string command = Attribute(element, "Command");

            entries.Add(new Markup(
                Attribute(element, "Header"),
                command.Length == 0 ? null : CommandName(command),
                Attribute(element, "CommandParameter")));
        }

        return entries;
    }

    /// <summary>The command's own name, out of the binding text.</summary>
    private static string CommandName(string attribute)
    {
        int start = attribute.IndexOf('{');
        if (start < 0) return attribute;

        string inner = attribute[(start + 1)..].Trim();
        if (inner.StartsWith("Binding ", StringComparison.Ordinal)) inner = inner["Binding ".Length..];

        int end = inner.IndexOfAny([' ', '}']);
        return end < 0 ? inner : inner[..end];
    }

    private static string Attribute(string line, string name)
    {
        int at = line.IndexOf(name + "=\"", StringComparison.Ordinal);
        if (at < 0) return "";

        int start = at + name.Length + 2;
        int end = line.IndexOf('"', start);
        return end < 0 ? "" : line[start..end];
    }

    private static List<MenuItem> MenuEntries(Window window)
    {
        var menu = window.GetVisualDescendants().OfType<Menu>().FirstOrDefault();
        Assert.NotNull(menu);

        var entries = new List<MenuItem>();
        Collect(menu.Items, entries);
        return entries;
    }

    private static void Collect(ItemCollection items, List<MenuItem> entries)
    {
        foreach (object? item in items)
        {
            if (item is not MenuItem menuItem) continue;

            entries.Add(menuItem);
            Collect(menuItem.Items, entries);
        }
    }

    /// <summary>The command the view model exposes, or null when the name is wrong.</summary>
    private static ICommand? CommandOf(MainWindowViewModel vm, string name)
    {
        PropertyInfo? property = typeof(MainWindowViewModel).GetProperty(name);
        Assert.NotNull(property);
        return property!.GetValue(vm) as ICommand;
    }

    private static string RepoPath(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "QSPacket.sln"))) dir = dir.Parent;

        Assert.NotNull(dir);
        return Path.Combine(dir!.FullName, Path.Combine(parts));
    }

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
