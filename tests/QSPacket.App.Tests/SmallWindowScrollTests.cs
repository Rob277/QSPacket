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

            // The content keeps at least its base layout and is scrolled, not
            // squeezed below the size the panels were designed for.
            Assert.True(
                scroll.Extent.Width >= 1200,
                $"content width {scroll.Extent.Width} is below the 1200 base layout");
            Assert.True(
                scroll.Extent.Height >= 780,
                $"content height {scroll.Extent.Height} is below the 780 base layout");

            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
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
