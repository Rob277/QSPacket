using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;
using Ellipse = Avalonia.Controls.Shapes.Ellipse;

namespace QSPacket.App.Tests;

/// <summary>
/// Safe mode is a fact about this run: every network service stays off until a
/// reload. A sysop has to see it without opening a warning list, so it is in the
/// badge next to the state, with an amber marker.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class SafeModeBadgeTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    [Fact]
    public Task TheBadgeSaysSafeModeWithAnAmberMarker() => RunUi(() =>
    {
        MainWindowViewModel.ConfigPathOverride = Path.Combine(
            Path.GetTempPath(), "qspacket-safemode-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");

        var main = new MainWindowViewModel
        {
            StatusMessage = "Running",
            IsSafeMode = true,
        };

        var window = new MainWindow { DataContext = main, Width = 1200, Height = 780 };

        window.Show();
        Dispatcher.UIThread.RunJobs();

        try
        {
            var text = window.FindControl<TextBlock>("NodeStatusText");
            var lamp = window.FindControl<Ellipse>("SafeModeLamp");

            Assert.NotNull(text);
            Assert.NotNull(lamp);

            Assert.Equal("Running · Safe mode", text!.Text);
            Assert.True(lamp!.IsVisible);

            var amber = (window.FindResource("WarnBrush") as ISolidColorBrush)?.Color;
            var marker = (lamp.Fill as ISolidColorBrush)?.Color;

            Assert.NotNull(amber);
            Assert.Equal(amber, marker);

            // A clean reload clears it, and the word goes with it.
            main.IsSafeMode = false;
            Dispatcher.UIThread.RunJobs();

            Assert.Equal("Running", text.Text);
            Assert.False(lamp.IsVisible);
        }
        finally
        {
            window.Close();
            Dispatcher.UIThread.RunJobs();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });
}
