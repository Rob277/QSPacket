using Avalonia;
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
/// A visual guard with real ports, because the card was never seen with any
/// until a failure showed up. The node runs a loopback port and a serial TNC on
/// a COM port this machine does not have, so the card shows a fault chain, its
/// advice, the sparkline and the actions, and the console shows a long line.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public class PortCardRealDataTests
{
    [Fact]
    public Task The_card_and_the_console_fit_their_panels_with_real_ports() => RunUi(async () =>
    {
        string dir = Path.Combine(Path.GetTempPath(), "qspacket-guard-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "qspacket.cfg");

        var config = new QspacketConfig { NodeCall = "N0CAL", NodeAlias = "SHOT" };

        config.Ports.Add(new PortConfig
        {
            PortNum = 1, Id = "vhf", Type = "KISS", Protocol = "KISS",
            ComPort = "COM254", BaudRate = 9600, Band = PortBand.VhfUhf,
        });

        config.Ports.Add(new PortConfig
        {
            PortNum = 2, Id = "loop", Type = "INTERNAL", Band = PortBand.NonRadio,
        });

        await File.WriteAllTextAsync(path, new ConfigParser().Serialize(config));

        var vm = new MainWindowViewModel { ConfigPath = path };
        await vm.StartAsync();

        // No await after this point: the headless dispatcher stops when the
        // delegate yields, so the port open is waited for with a sleep.
        for (int i = 0; i < 60 && vm.State.Ports.Count < 2; i++)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(50);
        }

        var window = new MainWindow { DataContext = vm };
        window.Show();

        try
        {
            window.Width = 1200;
            window.Height = 780;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var texts = window.GetVisualDescendants().OfType<TextBlock>().ToList();

            // The chain and the advice sit inside the 260-wide left card. If the
            // minimum did not hold they would run past it, as the console did.
            var chain = texts.FirstOrDefault(t => t.Text?.StartsWith("Node up · Port") == true);
            Assert.NotNull(chain);
            Assert.True(chain!.Bounds.Width <= 261, $"chain is {chain.Bounds.Width} wide");

            Assert.Contains(texts, t => t.Text?.Contains("cable is seated") == true);

            var tryAgain = window.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b => b.Content as string == "Try again");
            Assert.NotNull(tryAgain);
            Assert.True(tryAgain!.IsVisible);
            Assert.True(tryAgain.IsEnabled);

            // The long serial error wraps; before the fix its end was cut off
            // by a NoWrap style with horizontal scrolling turned off.
            var consoleLine = window.GetVisualDescendants().OfType<SelectableTextBlock>()
                .First(t => t.Classes.Contains("console") && t.Text!.Contains("Could not open serial port"));

            Assert.True(consoleLine.Bounds.Height > 25, $"line height {consoleLine.Bounds.Height}");

            // At the 130% start window the same line must still wrap, and the
            // scaled content must not grow past the window: it once did, and
            // the right panel was drawn outside it.
            while (vm.UiScale < 1.3) vm.ZoomInCommand.Execute(null);
            window.Width = vm.StartWindowWidth;
            window.Height = vm.StartWindowHeight;
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            var root = window.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.Equal(root.Viewport.Width, root.Extent.Width, 1);
            Assert.Equal(root.Viewport.Height, root.Extent.Height, 1);

            var wrapped = window.GetVisualDescendants().OfType<SelectableTextBlock>()
                .First(t => t.Classes.Contains("console") && t.Text!.Contains("Could not open serial port"));
            Assert.True(wrapped.Bounds.Height > 25, $"line height {wrapped.Bounds.Height} at 130%");
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}

/// <summary>Skia, so text has real widths and a collapsed line cannot pass.</summary>
public static class RealDataAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<QSPacket.App.App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
