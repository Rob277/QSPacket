using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The sidebar says which entries open a window of their own, and a second
/// click on one brings that window forward instead of stacking a copy.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class SidebarWindowTests
{
    /// <summary>Every entry that opens a window, and only those, carries the mark.</summary>
    [Fact]
    public Task Only_entries_that_open_a_window_carry_the_mark() => RunUi(async () =>
    {
        var vm = NewModel();

        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        try
        {
            var navs = window.GetVisualDescendants()
                .OfType<Button>()
                .Where(button => button.Classes.Contains("nav"))
                .ToList();

            var marked = navs.Where(button => Label(button).EndsWith('↗')).ToList();

            Assert.Equal(
                new[] { "Mailbox", "Forwarding", "Statistics", "Map", "Log", "Setup", "About" },
                marked.Select(button => Label(button)[..^2]).OrderBy(label => label).ToArray());

            foreach (var button in marked)
            {
                string label = Label(button)[..^2];
                Assert.Equal($"{label} (opens in a window)", AutomationProperties.GetName(button));
            }

            // The three workspaces change this window, so they carry neither.
            var workspaces = navs.Where(button => !marked.Contains(button)).ToList();
            Assert.Equal(3, workspaces.Count);

            foreach (var button in workspaces)
            {
                Assert.DoesNotContain('↗', Label(button));
                Assert.DoesNotContain("(opens in a window)", AutomationProperties.GetName(button));
            }
        }
        finally
        {
            CloseOwned(window);
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// The windows that open without a running node: a second click finds the
    /// window already open and brings it forward, so there is never a copy.
    /// The mailbox needs a running BBS and is not in this list.
    /// </summary>
    [Fact]
    public Task A_second_click_opens_no_second_window() => RunUi(async () =>
    {
        var vm = NewModel();

        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        vm.WindowRequested += (_, which) => window.ShowRequestedWindow(which);

        try
        {
            ClickTwice(vm.OpenSetupMenuCommand.Execute, window);
            Assert.Single(window.OwnedWindows.OfType<SetupMenuWindow>());

            ClickTwice(vm.ShowAboutCommand.Execute, window);
            Assert.Single(window.OwnedWindows.OfType<AboutWindow>());

            ClickTwice(vm.OpenLogCommand.Execute, window);
            Assert.Single(window.OwnedWindows.OfType<LogWindow>());

            ClickTwice(vm.OpenMapCommand.Execute, window);
            Assert.Single(window.OwnedWindows.OfType<MapWindow>());

            ClickTwice(vm.OpenStatisticsCommand.Execute, window);
            Assert.Single(window.OwnedWindows.OfType<StatisticsWindow>());
        }
        finally
        {
            CloseOwned(window);
            await vm.DisposeAsync();
        }
    });

    /// <summary>Closes the windows the entries opened, then their owner.</summary>
    private static void CloseOwned(Window window)
    {
        foreach (var owned in window.OwnedWindows.ToList()) owned.Close();
        window.Close();
    }

    private static void ClickTwice(Action<object?> click, Window window)
    {
        click(null);
        Settle(window);
        click(null);
        Settle(window);
    }

    private static string Label(Button button) =>
        button.Content as string
        ?? string.Concat(button.GetVisualDescendants().OfType<TextBlock>().Select(text => text.Text));

    private static MainWindowViewModel NewModel() => new()
    {
        ConfigPath = Path.Combine(
            Path.GetTempPath(), "qspacket-sidebar-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
    };

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
