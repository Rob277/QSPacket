using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Notices item sits at the right end of the status bar. The count makes it
/// wider and the list makes it narrower, so it is checked at both shapes: the
/// item must stay inside the window with its own padding.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class StatusBarLayoutTests
{
    [Fact]
    public Task The_notices_item_stays_inside_the_window() => RunUi(async () =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-bar-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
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
            DateTimeOffset now = DateTimeOffset.Now;

            vm.Notices.Sample(NoticeSample.Empty, now);
            vm.Notices.Sample(new NoticeSample(1, "W1ABC-7", [], [], []), now.AddSeconds(1));
            Settle(window);

            Assert.True(vm.Notices.HasUnread);
            Inside(window, "the count is showing");

            vm.Notices.ToggleListCommand.Execute(null);
            Settle(window);

            Assert.False(vm.Notices.HasUnread);
            Inside(window, "the list is open");
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
            MainWindowViewModel.ConfigPathOverride = null;
        }
    });

    private static void Inside(Window window, string when)
    {
        Button button = window.GetVisualDescendants().OfType<Button>()
            .First(candidate => AutomationProperties.GetName(candidate).StartsWith("Notices", StringComparison.Ordinal));

        Point? topLeft = button.TranslatePoint(new Point(0, 0), window);
        Assert.NotNull(topLeft);

        double right = topLeft!.Value.X + button.Bounds.Width;

        Assert.True(right <= window.Bounds.Width - 2,
            $"the Notices item runs past the window edge when {when}: right {right:0.#} of {window.Bounds.Width:0.#}");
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
