using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// Ctrl+1, Ctrl+2 and Ctrl+3 switch the workspace. A plain digit does not: in a
/// text box it is text, so a sysop typing a port number or a call sign is never
/// thrown to another screen.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class WorkspaceKeyTests
{
    [Fact]
    public Task Ctrl_and_a_digit_switch_the_workspace() => RunUi(async () =>
    {
        var vm = NewModel();
        var window = Open(vm);

        try
        {
            vm.ShowDashboardCommand.Execute(null);
            Settle(window);

            window.KeyPress(Key.D2, RawInputModifiers.Control, PhysicalKey.Digit2, "2");
            Settle(window);
            Assert.True(vm.IsConsoleWorkspace, "Ctrl+2 must open the Console");

            window.KeyPress(Key.D3, RawInputModifiers.Control, PhysicalKey.Digit3, "3");
            Settle(window);
            Assert.True(vm.IsNetworkWorkspace, "Ctrl+3 must open the Network");

            window.KeyPress(Key.D1, RawInputModifiers.Control, PhysicalKey.Digit1, "1");
            Settle(window);
            Assert.True(vm.IsDashboardWorkspace, "Ctrl+1 must open the Dashboard");

            // The key works with the command box focused, where a sysop usually is.
            vm.ShowConsoleCommand.Execute(null);
            Settle(window);

            TextBox box = window.FindControl<TextBox>("CommandBox")!;
            Assert.True(box.Focus(), "the command box did not take focus");

            window.KeyPress(Key.D3, RawInputModifiers.Control, PhysicalKey.Digit3, "3");
            Settle(window);
            Assert.True(vm.IsNetworkWorkspace);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// The digits typed into the command box are text, not a workspace switch,
    /// and the box keeps them.
    /// </summary>
    [Fact]
    public Task A_digit_in_the_command_box_does_not_switch_the_workspace() => RunUi(async () =>
    {
        var vm = NewModel();
        var window = Open(vm);

        try
        {
            vm.ShowConsoleCommand.Execute(null);
            Settle(window);

            TextBox box = window.FindControl<TextBox>("CommandBox")!;
            Assert.True(box.Focus(), "the command box did not take focus");

            window.KeyTextInput("1");
            window.KeyPress(Key.D1, RawInputModifiers.None, PhysicalKey.Digit1, "1");
            Settle(window);

            Assert.True(vm.IsConsoleWorkspace, "a typed digit must not leave the Console");
            Assert.Equal("1", box.Text);

            window.KeyTextInput("2");
            window.KeyPress(Key.D2, RawInputModifiers.None, PhysicalKey.Digit2, "2");
            Settle(window);

            Assert.True(vm.IsConsoleWorkspace);
            Assert.Equal("12", box.Text);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    /// <summary>
    /// A digit typed into the Network table search narrows the rows. It does not
    /// switch the workspace either.
    /// </summary>
    [Fact]
    public Task A_digit_in_the_table_search_does_not_switch_the_workspace() => RunUi(async () =>
    {
        var vm = NewModel();
        var window = Open(vm);

        try
        {
            vm.ShowNetworkCommand.Execute(null);
            Settle(window);

            TextBox box = window.FindControl<TextBox>("TableSearchBox")!;
            Assert.True(box.IsEffectivelyVisible, "the table search must be on screen");
            Assert.True(box.Focus(), "the table search did not take focus");

            window.KeyTextInput("3");
            window.KeyPress(Key.D3, RawInputModifiers.None, PhysicalKey.Digit3, "3");
            Settle(window);

            Assert.True(vm.IsNetworkWorkspace, "a typed digit must not leave the Network");
            Assert.Equal("3", box.Text);
        }
        finally
        {
            window.Close();
            await vm.DisposeAsync();
        }
    });

    private static MainWindow Open(MainWindowViewModel vm)
    {
        var window = new MainWindow
        {
            DataContext = vm,
            Width = vm.StartWindowWidth,
            Height = vm.StartWindowHeight,
        };

        window.Show();
        Settle(window);
        return window;
    }

    private static MainWindowViewModel NewModel() => new()
    {
        ConfigPath = Path.Combine(
            Path.GetTempPath(), "qspacket-keys-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
    };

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
