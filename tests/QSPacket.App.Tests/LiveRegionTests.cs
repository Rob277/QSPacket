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
/// The status bar carries one live element and no other. It is always in the
/// tree, it is never collapsed, and only its automation name changes: a screen
/// reader hears a change of state there, and nothing else in the window claims
/// to be a live region.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class LiveRegionTests
{
    [Fact]
    public Task One_live_element_stays_in_the_status_bar() => RunUi(async () =>
    {
        (MainWindow window, MainWindowViewModel vm) = Open();

        try
        {
            TextBlock element = window.FindControl<TextBlock>("LiveAnnouncement")!;

            Assert.NotNull(element);
            Assert.True(element.IsEffectivelyVisible, "the live element must not be collapsed");
            Assert.Equal("", AutomationProperties.GetName(element));
            Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(element));

            // Nothing else in the window is a live region, and none is Assertive.
            var live = window.GetVisualDescendants()
                .OfType<Control>()
                .Where(control => AutomationProperties.GetLiveSetting(control) != AutomationLiveSetting.Off)
                .ToList();

            Assert.Same(element, Assert.Single(live));

            // The one name changes; the element stays where it is.
            vm.StatusBar.LiveName = "Port 1 down";
            Settle(window);

            Assert.Equal("Port 1 down", AutomationProperties.GetName(element));
            Assert.True(element.IsEffectivelyVisible);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static (MainWindow Window, MainWindowViewModel Model) Open()
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-live-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);

        return (window, vm);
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
