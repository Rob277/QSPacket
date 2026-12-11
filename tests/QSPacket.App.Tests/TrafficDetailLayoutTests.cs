using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Packet.Ax25;
using Packet.Core;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The selected frame's detail sits beside the table when the window has room,
/// and under it when it does not.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class TrafficDetailLayoutTests
{
    [Fact]
    public Task The_detail_is_beside_a_wide_table_and_below_a_narrow_one() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-detail-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
        };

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
            vm.ShowNetworkCommand.Execute(null);
            vm.State.SelectTableCommand.Execute("6");

            var frame = Ax25Frame.Ui(
                Callsign.Parse("APRS"),
                Callsign.Parse("W1ABC-7"),
                "hi"u8,
                Ax25Pid.NoLayer3,
                isCommand: true,
                pollFinal: false,
                digipeaters: []);

            vm.Monitor.Record(1, transmitted: true, frame.ToBytes());
            vm.Monitor.SelectedLine = vm.Monitor.Lines[0];

            Settle(window);

            var detail = window.FindControl<Border>("FrameDetail");
            var table = window.FindControl<Grid>("MonitorTable");

            Assert.NotNull(detail);
            Assert.NotNull(table);
            Assert.True(detail!.IsVisible, "a selected frame must show its detail");

            Point wideDetail = TopLeft(detail, window);
            Point wideTable = TopLeft(table!, window);

            Assert.True(
                wideDetail.X >= wideTable.X + 100,
                $"the detail sits at x {wideDetail.X:0.#}, table at {wideTable.X:0.#}");

            // Below the wide threshold the detail goes under the table.
            window.MinWidth = 640;
            window.Width = 880;
            Settle(window);

            Assert.True(vm.WindowWidth < MainWindowViewModel.WideDetailWidth);

            Point narrowDetail = TopLeft(detail, window);
            Point narrowTable = TopLeft(table!, window);

            Assert.True(
                narrowDetail.Y >= narrowTable.Y + 100,
                $"the detail sits at y {narrowDetail.Y:0.#}, table at {narrowTable.Y:0.#}");
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static Point TopLeft(Control control, Window window) =>
        control.TranslatePoint(new Point(0, 0), window) ?? new Point(-1, -1);

    private static void Settle(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task RunUi(Func<Task> body)
    {
        // The drawing-free headless app: this test reads placement, not pixels,
        // and a Skia session that outlives its frames disturbs the later tests.
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }
}
