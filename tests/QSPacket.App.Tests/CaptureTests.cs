using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Renders the new shell to PNG for a visual check.
/// <para>
/// Joins the exclusive collection: a second headless Avalonia session in the
/// same run throws on its first frame, which is the suite hanging by another name.
/// </para>
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class CaptureTests
{
    private static string Temp() =>
        Path.Combine(Path.GetTempPath(), "qspacket-capture-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public Task CaptureTheShell() => RunUi(() =>
    {
        string folder = Temp();
        Directory.CreateDirectory(folder);
        string log = Path.Combine(folder, "capture.txt");
        void Note(string text) => File.AppendAllText(log, text + Environment.NewLine);

        try
        {
            MainWindowViewModel.ConfigPathOverride = Path.Combine(folder, "qspacket.cfg");

            var vm = new MainWindowViewModel();
            var window = new MainWindow
            {
                DataContext = vm,
                Width = vm.StartWindowWidth,
                Height = vm.StartWindowHeight,
            };

            window.Show();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();

            void Shot(string name)
            {
                Dispatcher.UIThread.RunJobs();
                window.UpdateLayout();
                Dispatcher.UIThread.RunJobs();
                window.CaptureRenderedFrame()?.Save(Path.Combine(folder, name + ".png"));
                Note("shot " + name);
            }

            Shot("dashboard-empty");

            // Layout only: two representative rows, so the card design can be checked.
            vm.State.NodeCall = "W1ABC-7";
            vm.State.NodeAlias = "GREEN HILL";
            vm.State.Locator = "FN42AA";
            vm.State.Ports.Add(new PortRow(1, "VHF", "Serial KISS", "AX.25", "UP", "1200 baud",
                0, 1245, 3891, 12, 0, 0, ["G7ABC"])
            {
                LastFrameLine = "last frame 4s ago",
                Spark = " ▁▂▅▂▁▁▃▆▇▂▁",
            });
            vm.State.Ports.Add(new PortRow(2, "HF", "Dire Wolf", "AX.25", "DOWN", "audio device not found",
                0, 194, 820, 3, 0, 0, [])
            {
            });

            Shot("dashboard");

            vm.Console.Append(ConsoleLineKind.Info, "Node started");
            vm.Console.Append(ConsoleLineKind.Info, "Port VHF opened");
            vm.Console.Append(ConsoleLineKind.Info, "Heard N0CALL on port VHF");
            vm.ShowConsoleCommand.Execute(null);
            Shot("console");

            vm.ShowNetworkCommand.Execute(null);
            Shot("network");

            window.Close();
            vm.DisposeAsync().AsTask().Wait();
            MainWindowViewModel.ConfigPathOverride = null;
            Note("done");
        }
        catch (Exception ex)
        {
            Note("ERROR " + ex);
        }

        return Task.CompletedTask;
    });

    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(RealDataAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
