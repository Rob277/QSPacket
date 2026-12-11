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
        var vm = NewModel();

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

            // The output pane is the scroller: the page is exactly the window.
            var scroll = ConsoleScroll(window);

            Assert.True(vm.Console.IsFollowingNewest, "a console at its tail must follow new lines");

            // The sysop scrolls up to read something.
            scroll.Offset = new Vector(0, 0);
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

            Assert.Equal(0, ConsoleScroll(window).Offset.Y, 1);
            Assert.Equal(2, vm.Console.NewLineCount);

            // The control goes back to the tail and clears the wait.
            vm.Console.JumpToNewestCommand.Execute(null);
            Settle(window);

            Assert.False(vm.Console.HasNewLines);
            Assert.True(vm.Console.IsFollowingNewest);
            Assert.True(ConsoleScroll(window).Offset.Y > 0);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// The output scrolls inside its pane. With 500 lines the command line
    /// stays where it is, a second arrival does not move it, and the page
    /// itself does not scroll: the workspace takes the window's height.
    /// </summary>
    [Fact]
    public Task Five_hundred_lines_stay_inside_the_pane() => RunUi(async () =>
    {
        var vm = NewModel();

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

            for (int i = 0; i < 500; i++) vm.AppendLine(ConsoleLineKind.Info, $"line {i}");
            Settle(window);

            var commandBox = window.FindControl<TextBox>("CommandBox");
            Assert.NotNull(commandBox);

            Point? before = commandBox!.TranslatePoint(new Point(0, 0), window);

            Assert.True(ConsoleScroll(window).Extent.Height > ConsoleScroll(window).Viewport.Height,
                "the output pane must scroll its own lines");

            var page = window.FindControl<ScrollViewer>("RootScroll");
            Assert.NotNull(page);
            Assert.Equal(page!.Viewport.Height, page.Extent.Height, 1);

            for (int i = 0; i < 20; i++) vm.AppendLine(ConsoleLineKind.Info, $"later {i}");
            Settle(window);

            Point? after = commandBox.TranslatePoint(new Point(0, 0), window);

            Assert.Equal(before!.Value.Y, after!.Value.Y, 0.5);
            Assert.True(vm.Console.IsFollowingNewest);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static MainWindowViewModel NewModel() => new()
    {
        ConfigPath = Path.Combine(
            Path.GetTempPath(), "qspacket-pin-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
    };

    private static ScrollViewer ConsoleScroll(Window window)
    {
        var output = window.FindControl<ListBox>("ConsoleOutput");
        Assert.NotNull(output);

        var scroll = output!.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        Assert.NotNull(scroll);

        return scroll!;
    }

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
