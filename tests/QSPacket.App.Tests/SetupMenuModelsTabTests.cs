using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Models tab as it is actually presented. The view-model tests cover the
/// decisions; these cover the binding — that the catalogue reaches the screen,
/// that an installed model loses its Install button, and that nothing on the
/// page fetches anything while it is merely shown.
/// <para>
/// Avalonia is started once per assembly by the session in
/// <see cref="TestAppBuilder"/>'s application, and each test body runs on its
/// dispatcher. The application under test is the real one, so the styles and
/// compiled bindings are the ones that ship.
/// </para>
/// </summary>
public sealed class SetupMenuModelsTabTests
{
    private static readonly HeadlessUnitTestSession Session =
        HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "qspacket-models-ui-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public Task TheCatalogueReachesTheScreen() => Session.Dispatch(async () =>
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
    }, CancellationToken.None);

    [Fact]
    public Task AnInstalledModelLosesItsInstallButton() => Session.Dispatch(async () =>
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
    }, CancellationToken.None);

    /// <summary>Shows the setup menu with the Models tab selected, as a sysop would see it.</summary>
    private static (SetupMenuWindow Window, MainWindowViewModel Main) ShowModelsTab(string configPath)
    {
        var main = new MainWindowViewModel { ConfigPath = configPath };
        var window = new SetupMenuWindow { DataContext = new SetupMenuViewModel(main) };

        window.Show();

        var tabs = window.GetVisualDescendants().OfType<TabControl>().Single();
        tabs.SelectedItem = tabs.Items
            .OfType<TabItem>()
            .Single(tab => (string?)tab.Header == "Models");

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
