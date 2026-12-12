using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Node;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The status-bar Notices item is the keyboard's way into the list: Enter opens
/// it, Tab walks the entries' own buttons, Escape closes it and puts the
/// keyboard back on the item, and a click elsewhere closes it too.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class NoticesKeyboardTests
{
    [Fact]
    public Task Enter_opens_the_list_and_Tab_walks_the_entries() => RunUi(async () =>
    {
        (MainWindow window, MainWindowViewModel vm) = Open();

        try
        {
            Mail(vm, 1, "W1ABC");
            Mail(vm, 2, "K2DEF");
            Settle(window);

            Button item = Item(window);
            Assert.True(item.Focus(), "the Notices item did not take focus");
            Settle(window);

            window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
            Settle(window);

            Assert.True(vm.Notices.IsOpen, "Enter on the item must open the list");

            // The newest entry's first button has the keyboard; Tab then walks
            // the rest of that entry, and on to the entry below it.
            Assert.Equal("Mailbox", FocusedButton(window)?.Content);

            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle(window);
            Assert.Equal("Dismiss", FocusedButton(window)?.Content);

            window.KeyPress(Key.Tab, RawInputModifiers.None, PhysicalKey.Tab, null);
            Settle(window);
            Assert.Equal("Mailbox", FocusedButton(window)?.Content);
        }
        finally
        {
            await Close(window, vm);
        }
    });

    [Fact]
    public Task Escape_closes_the_list_and_gives_the_keyboard_back() => RunUi(async () =>
    {
        (MainWindow window, MainWindowViewModel vm) = Open();

        try
        {
            Mail(vm, 1, "W1ABC");
            Settle(window);

            Button item = Item(window);
            vm.Notices.ToggleListCommand.Execute(null);
            Settle(window);

            Assert.True(vm.Notices.IsOpen);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Settle(window);

            Assert.False(vm.Notices.IsOpen, "Escape must close the list");
            Assert.True(item.IsFocused, "Escape must put the keyboard back on the item");
        }
        finally
        {
            await Close(window, vm);
        }
    });

    [Fact]
    public Task A_click_elsewhere_closes_the_list() => RunUi(async () =>
    {
        (MainWindow window, MainWindowViewModel vm) = Open();

        try
        {
            Mail(vm, 1, "W1ABC");
            Settle(window);

            vm.Notices.ToggleListCommand.Execute(null);
            Settle(window);

            Assert.True(vm.Notices.IsOpen);

            // The sidebar, well away from the list above the status bar.
            var elsewhere = new Point(120, 200);
            window.MouseDown(elsewhere, MouseButton.Left);
            window.MouseUp(elsewhere, MouseButton.Left);
            Settle(window);

            Assert.False(vm.Notices.IsOpen, "a click elsewhere must close the list");
        }
        finally
        {
            await Close(window, vm);
        }
    });

    private static void Mail(MainWindowViewModel vm, int count, string from)
    {
        DateTimeOffset now = DateTimeOffset.Now;

        vm.Notices.Sample(NoticeSample.Empty, now);
        vm.Notices.Sample(new NoticeSample(count, from, [], [], []), now.AddSeconds(1));
    }

    private static Button Item(MainWindow window) =>
        window.FindControl<Button>("NoticesButton")!;

    private static Button? FocusedButton(MainWindow window) =>
        window.FocusManager?.GetFocusedElement() as Button;

    private static (MainWindow Window, MainWindowViewModel Model) Open()
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-notices-keys-" + Guid.NewGuid().ToString("N"),
                "qspacket.cfg"),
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

    private static async Task Close(MainWindow window, MainWindowViewModel vm)
    {
        window.Close();
        await vm.DisposeAsync();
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
