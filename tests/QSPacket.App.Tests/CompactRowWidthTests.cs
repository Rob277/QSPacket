using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Layout;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// A compact port row sizes its action column from the buttons, and each button
/// from its own label. A short row gives way in RX and the summary, never in a
/// word on a button.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class CompactRowWidthTests
{
    [Fact]
    public Task Action_labels_are_whole_in_a_compact_row() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-row-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

        vm.State.NodeCall = "W1ABC-7";
        vm.State.NodeAlias = "GREEN HILL";
        vm.State.Locator = "FN42AA";

        for (int n = 1; n <= 8; n++)
        {
            bool down = n <= 4;
            vm.State.Ports.Add(new PortRow(
                n, n <= 5 ? "VHF" : "HF", "Dire Wolf", "AX.25",
                down ? "DOWN" : "UP",
                down ? "audio device not found" : "1200 baud",
                0, n * 111, n * 47, 0, 0, 0, []));
        }

        vm.ShowDashboardCommand.Execute(null);
        vm.RefreshDashboard();

        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = 1100,
        };

        window.Show();
        Settle(window);

        try
        {
            var buttons = window.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible)
                .Where(button => button.Content is "Details" or "Traffic" or "Try again")
                .ToList();

            Assert.NotEmpty(buttons);

            foreach (var button in buttons)
            {
                // The label has to fit inside the button's padding, or the
                // content presenter trims it. A few tenths for rounding.
                double needed = button.DesiredSize.Width;
                Assert.True(
                    button.Bounds.Width + 0.5 >= needed,
                    $"{button.Content} is {button.Bounds.Width:0.#} wide but wants {needed:0.#} in a compact row");
            }
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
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
