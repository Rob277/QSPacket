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
/// The Test buttons as they are presented. The view-model tests cover what a
/// test does; these cover the wiring, which is the part that would otherwise
/// leave a button that looks right and does nothing: the row's own Test port
/// has to reach the window's command with that row as its argument.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class SetupTestWindowTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    /// <summary>Opens Setup on a tab, with one port configured.</summary>
    private static (SetupMenuWindow Window, SetupMenuViewModel Setup, MainWindowViewModel Main)
        ShowTab(string header)
    {
        var main = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-setup-ui-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        main.Config.Ports.Add(new PortConfig { PortNum = 1, Id = "TEST", Type = "INTERNAL" });

        var setup = new SetupMenuViewModel(main) { SelectedPort = null };
        setup.SelectedPort = setup.Ports.Single();

        var window = new SetupMenuWindow { DataContext = setup };
        window.Show();

        var tabs = window.GetVisualDescendants().OfType<TabControl>().First();
        tabs.SelectedItem = tabs.Items
            .OfType<TabItem>()
            .Single(tab => (string?)tab.Header == header);

        Dispatcher.UIThread.RunJobs();

        return (window, setup, main);
    }

    private static Button VisibleButton(Window window, string content) =>
        window.GetVisualDescendants()
            .OfType<Button>()
            .Single(button => (string?)button.Content == content && button.IsEffectivelyVisible);

    [Fact]
    public Task The_ports_tab_tests_the_port_it_is_showing() => RunUi(async () =>
    {
        var (window, setup, main) = ShowTab("Ports");

        try
        {
            Button test = VisibleButton(window, "Test port");

            Assert.Same(setup.Ports.Single(), test.CommandParameter);

            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)test.Command!)
                .ExecuteAsync(test.CommandParameter);

            Assert.Contains("Opened:", setup.Ports.Single().TestResult);

            // The result is on screen under the settings, not only in the model.
            Assert.Contains(
                window.GetVisualDescendants().OfType<TextBlock>(),
                block => block.IsEffectivelyVisible && block.Text == setup.Ports.Single().TestResult);
        }
        finally
        {
            window.Close();
            await main.DisposeAsync();
        }
    });

    [Fact]
    public Task The_network_tab_offers_a_login_test_next_to_the_password() => RunUi(async () =>
    {
        var (window, setup, main) = ShowTab("Network");

        try
        {
            Button test = VisibleButton(window, "Test login");

            Assert.NotNull(test.Command);

            // With no password the test explains itself instead of dialling.
            await ((CommunityToolkit.Mvvm.Input.IAsyncRelayCommand)test.Command!)
                .ExecuteAsync(null);

            Assert.Contains("Enter the Winlink account password", setup.CmsTestResult);
        }
        finally
        {
            window.Close();
            await main.DisposeAsync();
        }
    });
}
