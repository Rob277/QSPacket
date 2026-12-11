using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Console scroll pinning: at the bottom the newest line is in view; scrolled
/// up the view stays put and says how many lines are waiting. A workspace or
/// tab switch does not throw that position away.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class ConsolePinTests
{
    [Fact]
    public Task Scrolled_up_stays_put_and_counts_the_waiting_lines() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-pin-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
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
            vm.ShowConsoleCommand.Execute(null);
            Settle(window);

            for (int i = 0; i < 120; i++) vm.AppendLine(ConsoleLineKind.Info, $"line {i}");
            Settle(window);

            // The console grows the page, so the page is the scroller.
            var scroll = window.FindControl<ScrollViewer>("RootScroll");
            Assert.NotNull(scroll);

            Assert.True(vm.Console.IsFollowingNewest, "a console at its tail must follow new lines");

            // The sysop scrolls up to read something.
            scroll!.Offset = new Vector(0, 0);
            Settle(window);

            Assert.False(vm.Console.IsFollowingNewest);
            Assert.False(vm.Console.HasNewLines);

            vm.AppendLine(ConsoleLineKind.Info, "one more");
            vm.AppendLine(ConsoleLineKind.Info, "and another");
            Settle(window);

            Assert.True(vm.Console.HasNewLines);
            Assert.Equal("2 new lines ↓", vm.Console.NewLinesText);
            Assert.Equal(0, scroll.Offset.Y, 1);

            // Another workspace and back: the position is kept.
            vm.ShowDashboardCommand.Execute(null);
            Settle(window);
            vm.ShowConsoleCommand.Execute(null);
            Settle(window);

            Assert.Equal(0, scroll!.Offset.Y, 1);
            Assert.Equal(2, vm.Console.NewLineCount);

            // The control goes back to the tail and clears the wait.
            vm.Console.JumpToNewestCommand.Execute(null);
            Settle(window);

            Assert.False(vm.Console.HasNewLines);
            Assert.True(vm.Console.IsFollowingNewest);
            Assert.True(scroll.Offset.Y > 0);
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
