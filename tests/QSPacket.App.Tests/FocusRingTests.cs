using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Keyboard focus must be drawn in the focus ring shade, not in the Fluent
/// accent or the palette's healthy colour: a sysop needs to see where the
/// keyboard is without reading it as a state.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class FocusRingTests
{
    [Fact]
    public Task TheFocusedCommandBoxDrawsTheFocusRing() => RunUi(() =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-focus-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var vm = new MainWindowViewModel();
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        vm.ShowConsoleCommand.Execute(null);
        Settle(window);

        TextBox box = window.GetVisualDescendants().OfType<TextBox>()
            .First(candidate => candidate.IsEffectivelyVisible);

        Assert.True(box.Focus(NavigationMethod.Tab), "the command box did not take focus");
        Settle(window);

        Border edge = box.GetVisualDescendants().OfType<Border>()
            .First(candidate => candidate.Name == "PART_BorderElement");

        // The token lives in the style's resources until AppTheme copies it into
        // the application's, so the window is the place to ask.
        var expected = (window.FindResource("FocusRingBrush") as ISolidColorBrush)?.Color;
        var actual = (edge.BorderBrush as ISolidColorBrush)?.Color;

        Assert.NotNull(expected);
        Assert.Equal(expected, actual);

        window.Close();
        vm.DisposeAsync().AsTask().Wait();
        MainWindowViewModel.ConfigPathOverride = null;
        return Task.CompletedTask;
    });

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
