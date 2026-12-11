using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The main window, built and shown for real, once.
/// <para>
/// The other app tests drive view models, which cannot catch a style, a
/// template or a compiled binding that only fails when the visual tree is
/// built. This one starts the real window with a real view model, lets the
/// dispatcher run, and checks the parts a sysop would miss first: the console,
/// the tile column and the status chips.
/// </para>
/// <para>
/// It shares the exclusive Avalonia collection, because the headless platform
/// is global to the process and a second session while this one lives gives a
/// cross-thread ownership error that only appears in a full run.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class MainWindowSmokeTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    [Fact]
    public Task Setup_deep_links_land_on_their_section() => RunUi(() =>
    {
        var main = new MainWindowViewModel();
        var setup = new SetupMenuViewModel(main);
        var window = new SetupMenuWindow { DataContext = setup };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.Equal("Station", setup.SelectedSection);

        // Setting the section from the view model moves the highlight too: a
        // search hit uses this path, and the list must not point at the old one.
        setup.SelectedSection = "Ports";
        Dispatcher.UIThread.RunJobs();
        var sections = window.FindControl<ListBox>("Sections");
        Assert.NotNull(sections);
        Assert.Equal(2, sections!.SelectedIndex);
        setup.SelectedSection = "Station";

        // The Applications window still asks for "identity".
        window.ShowSection("identity");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Station", setup.SelectedSection);

        window.ShowSection("ports");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Ports", setup.SelectedSection);

        window.ShowSection("Theme");
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Theme", setup.SelectedSection);

        window.Close();
        Dispatcher.UIThread.RunJobs();
        return Task.CompletedTask;
    });

    [Fact]
    public Task The_preset_mode_buttons_are_one_choice() => RunUi(() =>
    {
        var main = new MainWindowViewModel();
        var setup = new SetupMenuViewModel(main);
        var window = new SetupMenuWindow { DataContext = setup };

        window.Show();
        setup.SelectedSection = "Start";
        Dispatcher.UIThread.RunJobs();

        var add = window.FindControl<RadioButton>("PresetAdd");
        var replace = window.FindControl<RadioButton>("PresetReplace");
        Assert.NotNull(add);
        Assert.NotNull(replace);

        // The add button binds to the same value with a not, so one click sets both.
        Assert.True(replace!.IsChecked);
        Assert.False(add!.IsChecked);

        add.IsChecked = true;
        Dispatcher.UIThread.RunJobs();

        Assert.False(setup.ReplaceAllPreset);
        Assert.False(replace.IsChecked);

        window.Close();
        Dispatcher.UIThread.RunJobs();
        return Task.CompletedTask;
    });

    [Fact]
    public Task A_search_hit_behind_advanced_shows_its_field() => RunUi(async () =>
    {
        var main = new MainWindowViewModel();
        var setup = new SetupMenuViewModel(main);
        var window = new SetupMenuWindow { DataContext = setup };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.False(setup.ShowAdvanced);

        var hit = SetupMenuViewModel.Catalogue.Single(hit => hit.Directive == "TELNETPORT");
        window.Reveal(hit);

        // Wait for the answer, not for a guessed number of milliseconds: the
        // reveal scrolls and opens Advanced, and a slow machine must not turn
        // that into a failure.
        await WaitUntilAsync(() => setup.ShowAdvanced);

        Assert.Equal("Network", setup.SelectedSection);
        Assert.True(setup.ShowAdvanced, "the port field is behind Advanced, so Advanced must open");

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task Every_table_header_fits_its_panel_at_the_minimum_width() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm, Width = 960, Height = 600 };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        // The tables live in the Network workspace in this layout.
        vm.ShowNetworkCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        // Tables 0 to 3 are the DataGrids: Nodes, Routes, Links and Heard.
        for (int index = 0; index <= 3; index++)
        {
            vm.State.SelectTableCommand.Execute(index);
            Dispatcher.UIThread.RunJobs();

            var grid = window.GetVisualDescendants().OfType<DataGrid>().First(g => g.IsVisible);

            // The columns get their widths from a layout pass. Wait for that
            // pass to finish instead of sleeping a fixed time.
            await WaitUntilAsync(() => grid.Columns.Count > 0 && grid.Columns.All(c => c.ActualWidth > 0));

            double columns = grid.Columns.Sum(c => c.ActualWidth);

            Assert.True(
                columns <= grid.Bounds.Width + 1,
                $"table {index}: the columns take {columns:F0} px of a {grid.Bounds.Width:F0} px table");
        }

        window.Close();
        Dispatcher.UIThread.RunJobs();
    });

    [Fact]
    public Task Row_actions_wait_for_a_row() => RunUi(() =>
    {
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };

        window.Show();
        vm.ShowNetworkCommand.Execute(null);
        vm.State.SelectTableCommand.Execute("0");
        Dispatcher.UIThread.RunJobs();

        // Nothing is selected in a table that was just opened.
        Button Action(string content) => window.GetVisualDescendants()
            .OfType<Button>()
            .First(button => button.Content as string == content);

        Assert.False(Action("Copy row").IsEnabled);
        Assert.False(Action("Station").IsEnabled);

        window.Close();
        Dispatcher.UIThread.RunJobs();
        return Task.CompletedTask;
    });

    /// <summary>
    /// Pumps the dispatcher until a condition holds, or fails after a generous
    /// second. Used instead of a fixed sleep so a slow machine is not a flake.
    /// </summary>
    private static async Task WaitUntilAsync(Func<bool> condition, int timeoutMs = 2000)
    {
        for (int waited = 0; waited < timeoutMs; waited += 10)
        {
            Dispatcher.UIThread.RunJobs();
            if (condition()) return;
            await Task.Delay(10);
        }

        Dispatcher.UIThread.RunJobs();
        Assert.True(condition(), "the condition did not hold within " + timeoutMs + " ms");
    }

    [Fact]
    public Task The_main_window_builds_shows_and_ticks() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };

        window.Show();
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(50);
        Dispatcher.UIThread.RunJobs();

        Assert.True(window.IsVisible, "the window has to be on screen to lay out");

        // The console list exists and follows its subject: append a line and
        // the list must hold it, which proves the binding, not just the markup.
        var console = window.FindControl<ListBox>("ConsoleOutput");
        Assert.NotNull(console);

        int before = vm.Console.Lines.Count;
        vm.Console.Append(ConsoleLineKind.Info, "smoke test line");
        Dispatcher.UIThread.RunJobs();

        Assert.Equal(before + 1, vm.Console.Lines.Count);
        Assert.Equal(vm.Console.Lines.Count, console!.ItemCount);

        // The Network workspace: one segment for each table view.
        vm.ShowNetworkCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();

        int sections = window.GetVisualDescendants()
            .OfType<Button>()
            .Count(button => button.Classes.Contains("seg"));
        Assert.True(sections >= 7, $"expected the network sections, found {sections}");

        // The sidebar selects a workspace, and the page follows it.
        Assert.True(vm.IsNetworkWorkspace);
        vm.ShowDashboardCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsDashboardWorkspace);

        // The status bar was composed and has its chips.
        Assert.NotNull(vm.StatusBar);
        Assert.NotNull(vm.StatusBar.PortsChip);
        Assert.NotNull(vm.StatusBar.SessionsChip);
        Assert.NotNull(vm.StatusBar.MailChip);

        // A tick with nothing running must not throw: the timers are live in
        // this window and this is the cheapest way to notice a broken tick.
        Dispatcher.UIThread.RunJobs();
        await Task.Delay(1200);
        Dispatcher.UIThread.RunJobs();

        window.Close();
        Dispatcher.UIThread.RunJobs();
        Assert.False(window.IsVisible);
    });
}
