using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.Services;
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

    /// <summary>
    /// A tick box draws its own box rather than a border on the control, so the
    /// ring has to be on that box. Checked in every preset, because a theme
    /// that misses the ring is exactly the case this guards.
    /// </summary>
    [Fact]
    public Task TheFocusedTickBoxDrawsTheFocusRingInEveryPreset() => RunUi(() =>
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
        vm.ShowNetworkCommand.Execute(null);
        Settle(window);

        try
        {
            foreach (var preset in ThemePresets.All)
            {
                AppTheme.Apply(Application.Current!, preset.Palette);
                Settle(window);

                CheckBox check = window.GetVisualDescendants().OfType<CheckBox>()
                    .First(candidate => candidate.IsEffectivelyVisible);

                Assert.True(check.Focus(NavigationMethod.Tab), preset.Name + ": the tick box did not take focus");
                Settle(window);

                Border box = check.GetVisualDescendants().OfType<Border>()
                    .First(candidate => candidate.Name == "NormalRectangle");

                var expected = (window.FindResource("FocusRingBrush") as ISolidColorBrush)?.Color;
                var actual = (box.BorderBrush as ISolidColorBrush)?.Color;

                Assert.NotNull(expected);
                Assert.Equal(expected, actual);
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current!, ThemePresets.All.First(theme => theme.Name == "Default").Palette);
            window.Close();
            vm.DisposeAsync().AsTask().Wait();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });

    /// <summary>
    /// A combo box keeps its edge on the template's own border part. This
    /// covers the one in the table toolbar and the Log window's severity box.
    /// </summary>
    [Fact]
    public Task TheFocusedComboBoxDrawsTheFocusRing() => RunUi(() =>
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
        vm.ShowNetworkCommand.Execute(null);
        Settle(window);

        try
        {
            foreach (var preset in ThemePresets.All)
            {
                AppTheme.Apply(Application.Current!, preset.Palette);
                Settle(window);

                ComboBox combo = window.GetVisualDescendants().OfType<ComboBox>()
                    .First(candidate => candidate.IsEffectivelyVisible);

                Assert.True(combo.Focus(NavigationMethod.Tab), preset.Name + ": the combo box did not take focus");
                Settle(window);

                Border edge = combo.GetVisualDescendants().OfType<Border>()
                    .First(candidate => candidate.Name == "Background");

                var expected = (window.FindResource("FocusRingBrush") as ISolidColorBrush)?.Color;
                var actual = (edge.BorderBrush as ISolidColorBrush)?.Color;

                Assert.NotNull(expected);
                Assert.Equal(expected, actual);
            }
        }
        finally
        {
            AppTheme.Apply(Application.Current!, ThemePresets.All.First(theme => theme.Name == "Default").Palette);
            window.Close();
            vm.DisposeAsync().AsTask().Wait();
            MainWindowViewModel.ConfigPathOverride = null;
        }

        return Task.CompletedTask;
    });

    /// <summary>
    /// The Log window opens on its own in the app, so it is opened on its own
    /// here: two live windows in one headless session hit a renderer fault.
    /// </summary>
    [Fact]
    public Task TheLogWindowComboBoxDrawsTheFocusRing() => RunUi(() =>
    {
        string logPath = Path.Combine(
            Path.GetTempPath(), "qspacket-focus-log-" + Guid.NewGuid().ToString("N"), "qspacket.cfg");
        Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);

        var log = new LogWindow { DataContext = new LogWindowViewModel(logPath) };
        log.Show();
        Settle(log);

        ComboBox severity = log.GetVisualDescendants().OfType<ComboBox>()
            .First(candidate => candidate.IsEffectivelyVisible);

        Assert.True(severity.Focus(NavigationMethod.Tab), "the Log severity box did not take focus");
        Settle(log);

        Border edge = severity.GetVisualDescendants().OfType<Border>()
            .First(candidate => candidate.Name == "Background");

        var expected = (log.FindResource("FocusRingBrush") as ISolidColorBrush)?.Color;
        var actual = (edge.BorderBrush as ISolidColorBrush)?.Color;

        Assert.NotNull(expected);
        Assert.Equal(expected, actual);

        log.Close();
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
