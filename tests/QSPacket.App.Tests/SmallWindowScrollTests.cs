using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// At a large text size the content can be bigger than the screen. Then the
/// window must keep the content's full size and scroll, not arrange it smaller
/// than the design and cut the panels off.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public class SmallWindowScrollTests
{
    [Fact]
    public Task A_large_text_size_in_a_small_window_scrolls_instead_of_cutting() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-small-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            while (vm.UiScale < 1.25) vm.ZoomInCommand.Execute(null);

            // About 1093x614: a 1366x768 laptop at 125% display scaling. The
            // open handler lowers the floor to the work area, so do it here.
            window.MinWidth = 1093;
            window.MinHeight = 614;
            window.Width = 1093;
            window.Height = 614;

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First();

            Assert.Equal(ScrollBarVisibility.Auto, scroll.HorizontalScrollBarVisibility);
            Assert.Equal(ScrollBarVisibility.Auto, scroll.VerticalScrollBarVisibility);

            // The content is exactly the base layout times the text size, not
            // merely close to it: 1200x780 at 130% is 1560x1014.
            double expectedWidth = 1200 * vm.UiScale;
            double expectedHeight = 780 * vm.UiScale;

            Assert.Equal(expectedWidth, scroll.Extent.Width, 1);
            Assert.Equal(expectedHeight, scroll.Extent.Height, 1);

            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.True(scroll.Extent.Width > scroll.Viewport.Width);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// At a larger text size the start window must hold the whole width. The
    /// transform measures its child with the window's full width and then
    /// scales it, so without a maximum the content used the extra room and its
    /// right edge, the right panel, was drawn outside the window.
    /// </summary>
    [Fact]
    public Task A_large_text_size_in_the_start_window_fits_without_sideways_scroll() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-start-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            while (vm.UiScale < 1.3) vm.ZoomInCommand.Execute(null);

            window.Width = vm.StartWindowWidth;
            window.Height = vm.StartWindowHeight;

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First();

            Assert.Equal(scroll.Viewport.Width, scroll.Extent.Width, 1);
            Assert.Equal(scroll.Viewport.Height, scroll.Extent.Height, 1);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// The window opens at the design size at 100%, and grows with the text
    /// size, from the same base value the content minimum uses.
    /// </summary>
    [Fact]
    public Task The_window_opens_at_the_design_size_and_grows_with_the_text_size() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-open-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(1200, window.Width, 1);
            Assert.Equal(780, window.Height, 1);

            vm.ZoomInCommand.Execute(null);
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();

            Assert.Equal(vm.StartWindowWidth, window.Width, 1);
            Assert.Equal(vm.StartWindowHeight, window.Height, 1);
            Assert.True(vm.StartWindowWidth > 1200);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// A window with room must still fill it: no scroll bars, and the content
    /// at the window's own size rather than stuck at the base layout.
    /// </summary>
    [Fact]
    public Task A_large_window_at_100_percent_stretches_to_fill() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-large-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            window.Width = 1600;
            window.Height = 950;

            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var scroll = window.GetVisualDescendants().OfType<ScrollViewer>().First();

            Assert.Equal(1600, scroll.Viewport.Width, 1);
            Assert.Equal(950, scroll.Viewport.Height, 1);
            Assert.Equal(scroll.Viewport.Width, scroll.Extent.Width, 1);
            Assert.Equal(scroll.Viewport.Height, scroll.Extent.Height, 1);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
