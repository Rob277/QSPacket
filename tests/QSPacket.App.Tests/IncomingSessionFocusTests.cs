using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using QSPacket.Core.Notice;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// An incoming station is news, not an interruption. It leaves the workspace
/// alone and the keyboard where the sysop put it, here in the Network search
/// box.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class IncomingSessionFocusTests
{
    [Fact]
    public Task An_incoming_station_keeps_the_workspace_and_the_focus() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel
        {
            ConfigPath = Path.Combine(
                Path.GetTempPath(), "qspacket-inbound-" + Guid.NewGuid().ToString("N"), "qspacket.cfg"),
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
            Settle(window);

            var search = window.FindControl<TextBox>("TableSearchBox");
            Assert.NotNull(search);
            Assert.True(search!.Focus(NavigationMethod.Tab), "the search box did not take focus");

            Settle(window);
            Assert.True(search.IsFocused);

            // The notice sampler needs a first reading before a new station is
            // news, so give it one, then let a station arrive.
            var now = DateTimeOffset.Now;
            vm.Notices.Sample(new NoticeSample(0, "", [], [], []), now);
            vm.Notices.Sample(
                new NoticeSample(0, "", [new NoticeSession("W1ABC-7", 1, false)], [], []),
                now.AddSeconds(1));

            // The console says so too, which is what the window does with a
            // line the node logs while another workspace is open.
            vm.AppendLine(ConsoleLineKind.Info, "W1ABC-7 connected on port 1");
            Settle(window);

            Assert.Contains(vm.Notices.Items, item => item.Text.Contains("W1ABC-7"));
            Assert.Equal(MainWindowViewModel.NetworkWorkspace, vm.SelectedWorkspace);
            Assert.Equal("1 Console", vm.SelectedTerminal?.TabLabel);
            Assert.True(search.IsFocused, "the incoming station took the keyboard");

            // And the line is waiting in the Console badge, not pushed on screen.
            Assert.True(vm.HasUnread);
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
