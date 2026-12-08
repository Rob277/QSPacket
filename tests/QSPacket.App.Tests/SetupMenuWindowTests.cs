using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Services;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The setup window as it is actually presented. The view-model tests cover the
/// decisions; these cover the binding and the theme — that the catalogue reaches
/// the screen, that an installed model loses its Install button, that nothing on
/// the Page fetches anything while it is merely shown, and that a selected tab
/// is highlighted rather than underlined.
/// <para>
/// Avalonia is started once per assembly by the session in
/// <see cref="TestAppBuilder"/>'s application, and each test body runs on its
/// dispatcher. The application under test is the real one, so the styles and
/// compiled bindings are the ones that ship.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class SetupMenuWindowTests
{
    /// <summary>
    /// Runs one test body in its own headless Avalonia session.
    /// <para>
    /// A session shared across the class kept its dispatcher, application and
    /// windows alive between tests, and a window left behind by an earlier test
    /// surfaced later as a cross-thread ownership error that only appeared in a
    /// full run. Starting and disposing a session per test keeps each one on
    /// its own thread with nothing carried over.
    /// </para>
    /// </summary>
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "qspacket-models-ui-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public Task TheCatalogueReachesTheScreen() => RunUi(async () =>
    {
        string root = NewRoot();

        try
        {
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            var (window, main) = ShowModelsTab(Path.Combine(root, "qspacket.cfg"));

            try
            {
                List<string> texts = Texts(window);

                // Every tier heading, every catalogue entry, and the folder
                // being described are on the page.
                foreach (var heading in new[]
                         {
                             "Raspberry Pi 4 and comparable boards (2–4 GB)",
                             "Raspberry Pi 5, or a Pi 4 with 8 GB",
                             "Desktop, or a remote endpoint",
                         })
                {
                    Assert.Contains(heading, texts);
                }

                foreach (var entry in ModelCatalog.Entries)
                {
                    Assert.Contains(entry.DisplayName, texts);
                }

                Assert.Contains(texts, text => text.Contains(modelsFolder));

                // Nothing has been fetched or written by merely looking.
                Assert.False(Directory.Exists(modelsFolder));
                Assert.Equal(
                    ModelCatalog.Entries.Count,
                    texts.Count(text => text == "Not installed"));
                Assert.Equal(ModelCatalog.Entries.Count, InstallButtons(window).Count);
            }
            finally
            {
                window.Close();
                await main.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task AnInstalledModelLosesItsInstallButton() => RunUi(async () =>
    {
        string root = NewRoot();

        try
        {
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            Directory.CreateDirectory(modelsFolder);

            var entry = ModelCatalog.Entries[0];
            File.WriteAllBytes(Path.Combine(modelsFolder, entry.FileName), [1, 2, 3]);

            var (window, main) = ShowModelsTab(Path.Combine(root, "qspacket.cfg"));

            try
            {
                List<string> texts = Texts(window);

                Assert.Contains("Installed", texts);
                Assert.Equal(
                    ModelCatalog.Entries.Count - 1,
                    texts.Count(text => text == "Not installed"));
                Assert.Equal(ModelCatalog.Entries.Count - 1, InstallButtons(window).Count);
            }
            finally
            {
                window.Close();
                await main.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    });

    [Fact]
    public Task TheSelectedTabIsHighlightedInsteadOfUnderlined() => RunUi(async () =>
    {
        string root = NewRoot();

        try
        {
            var (window, main) = ShowModelsTab(Path.Combine(root, "qspacket.cfg"));

            try
            {
                var selected = window.GetVisualDescendants()
                    .OfType<TabItem>()
                    .First(tab => tab.IsSelected);

                var pipe = selected.GetVisualDescendants()
                    .OfType<Border>()
                    .Single(border => border.Name == "PART_SelectedPipe");

                var layout = selected.GetVisualDescendants()
                    .OfType<Border>()
                    .Single(border => border.Name == "PART_LayoutRoot");

                // The theme's selection bar is not drawn, and is filled with
                // nothing in this palette.
                Assert.False(pipe.IsVisible);
                Assert.True(pipe.Background is SolidColorBrush { Color.A: 0 });

                // The tab itself carries the highlight instead.
                Assert.Equal(
                    Color.Parse("#2E4A5C"),
                    Assert.IsType<SolidColorBrush>(layout.Background).Color);
            }
            finally
            {
                window.Close();
                await main.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    });

    /// <summary>
    /// The Theme tab repaints the window it is open in: the palette goes into the
    /// application's resources, and every colour on screen reads from there.
    /// </summary>
    [Fact]
    public Task TheThemeEditorRepaintsTheOpenWindow() => RunUi(async () =>
    {
        string root = NewRoot();

        try
        {
            string configPath = Path.Combine(root, "qspacket.cfg");
            var (window, main) = ShowTab(configPath, "Theme");

            try
            {
                var setup = (SetupMenuViewModel)window.DataContext!;

                // The colour picker comes from its own package: without its theme
                // it has no template and draws nothing at all.
                var picker = window.GetVisualDescendants().OfType<ColorPicker>().First();
                Assert.NotNull(picker.Template);
                Assert.True(picker.Bounds.Width > 0);

                // Accent buttons take the palette's accent, not the system one.
                var ok = window.GetVisualDescendants()
                    .OfType<Button>()
                    .Single(button => button.Classes.Contains("accent"));

                var presenter = ok.GetVisualDescendants()
                    .OfType<ContentPresenter>()
                    .Single(part => part.Name == "PART_ContentPresenter");

                Assert.Equal(
                    Color.Parse(ThemePalette.Default.Accent),
                    Assert.IsType<SolidColorBrush>(presenter.Background).Color);

                var accent = setup.Theme.Colors.Single(row => row.Key == "AccentBrush");

                accent.Color = Color.Parse("#FF0000");
                Dispatcher.UIThread.RunJobs();

                Assert.True(window.TryFindResource("AccentBrush", out object? brush));
                Assert.Equal(
                    Color.Parse("#FF0000"),
                    Assert.IsType<SolidColorBrush>(brush).Color);

                // Apply writes the palette beside the configuration.
                setup.Theme.Save();
                Assert.True(File.Exists(AppTheme.PathFor(configPath)));

                // Cancel puts the saved palette back on screen.
                accent.Color = Color.Parse("#00FF00");
                setup.Theme.Revert();
                Dispatcher.UIThread.RunJobs();

                Assert.True(window.TryFindResource("AccentBrush", out object? restored));
                Assert.Equal(
                    Color.Parse("#FF0000"),
                    Assert.IsType<SolidColorBrush>(restored).Color);
            }
            finally
            {
                window.Close();
                await main.DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    });

    /// <summary>Shows the setup menu with the Models tab selected, as a sysop would see it.</summary>
    private static (SetupMenuWindow Window, MainWindowViewModel Main) ShowModelsTab(string configPath) =>
        ShowTab(configPath, "Models");

    /// <summary>Shows the setup menu with one tab selected, as a sysop would see it.</summary>
    private static (SetupMenuWindow Window, MainWindowViewModel Main) ShowTab(
        string configPath, string header)
    {
        var main = new MainWindowViewModel { ConfigPath = configPath };
        var window = new SetupMenuWindow { DataContext = new SetupMenuViewModel(main) };

        window.Show();

        var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
        tabs.SelectedItem = tabs.Items
            .OfType<TabItem>()
            .Single(tab => (string?)tab.Header == header);

        Dispatcher.UIThread.RunJobs();

        return (window, main);
    }

    private static List<string> Texts(Window window) =>
        window.GetVisualDescendants()
            .OfType<TextBlock>()
            .Where(block => block.IsEffectivelyVisible && block.Text is { Length: > 0 })
            .Select(block => block.Text!)
            .ToList();

    private static List<Button> InstallButtons(Window window) =>
        window.GetVisualDescendants()
            .OfType<Button>()
            .Where(button => (string?)button.Content == "Install…" && button.IsEffectivelyVisible)
            .ToList();
}
