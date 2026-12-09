using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Packet.Ax25;
using Packet.Core;
using QSPacket.App.ViewModels;
using QSPacket.App.Views;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The console and the monitor as they are drawn. The view-model tests cover
/// the text; these cover the part the review said was dead code: that a line's
/// kind really reaches the style classes that colour it.
/// </summary>
[Collection(AvaloniaUiCollection.Name)]
public sealed class ConsoleTraceWindowTests
{
    private static async Task RunUi(Func<Task> body)
    {
        using var session = HeadlessUnitTestSession.StartNew(typeof(TestAppBuilder));
        await session.Dispatch(body, CancellationToken.None);
    }

    /// <summary>The drawn row for an item, after a layout pass.</summary>
    private static ListBoxItem Row(ListBox list, int index)
    {
        list.ScrollIntoView(list.ItemsSource!.Cast<object>().ElementAt(index));
        list.UpdateLayout();
        Dispatcher.UIThread.RunJobs();

        return Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
    }

    [Fact]
    public Task A_console_line_carries_the_class_for_its_kind() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        vm.AppendLine(ConsoleLineKind.Warning, "port 1 is down");
        vm.AppendLine(ConsoleLineKind.Command, "PORTS");
        vm.AppendLine(ConsoleLineKind.Info, "ready");

        var console = Assert.IsType<ListBox>(window.FindControl<ListBox>("ConsoleOutput"));

        Assert.Contains("warning", Text(console, 0).Classes);
        Assert.Contains("command", Text(console, 1).Classes);
        Assert.Contains("info", Text(console, 2).Classes);

        // The class has to reach the style, or the console is still one colour.
        Assert.Equal(WarnColour(), Painted(Text(console, 0)));
        Assert.Equal(AccentColour(), Painted(Text(console, 1)));
        Assert.NotEqual(AccentColour(), Painted(Text(console, 0)));

        window.Close();
        await Task.CompletedTask;
    });

    [Fact]
    public Task A_monitor_frame_carries_the_class_for_its_direction_and_type() => RunUi(async () =>
    {
        var vm = new MainWindowViewModel();
        var window = new MainWindow { DataContext = vm };
        window.Show();

        var ui = Ax25Frame.Ui(
            Callsign.Parse("APRS"),
            Callsign.Parse("W1ABC-7"),
            "hi"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        vm.Monitor.Record(1, transmitted: true, ui.ToBytes());

        byte[] information = ui.ToBytes();
        information[14] = 0x00;
        Assert.True(Ax25Frame.TryParse(information, Ax25ParseOptions.Lenient, out var parsed));
        Assert.Equal(Ax25FrameType.I, parsed.FrameType);

        vm.Monitor.Record(1, transmitted: false, information);

        var monitor = Assert.IsType<ListBox>(window.FindControl<ListBox>("MonitorOutput"));

        var sentUi = Text(monitor, 0).Classes;
        Assert.Contains("tx", sentUi);
        Assert.DoesNotContain("iframe", sentUi);

        var receivedI = Text(monitor, 1).Classes;
        Assert.DoesNotContain("tx", receivedI);
        Assert.Contains("iframe", receivedI);

        window.Close();
        await Task.CompletedTask;
    });

    private static Color WarnColour() =>
        Assert.IsType<SolidColorBrush>(Application.Current!.Resources["WarnBrush"]).Color;

    private static Color AccentColour() =>
        Assert.IsType<SolidColorBrush>(Application.Current!.Resources["AccentBrush"]).Color;

    private static Color Painted(SelectableTextBlock line) =>
        Assert.IsType<SolidColorBrush>(line.Foreground).Color;

    /// <summary>The line's text control inside its row.</summary>
    private static SelectableTextBlock Text(ListBox list, int index)
    {
        ListBoxItem row = Row(list, index);

        return row.GetVisualDescendants().OfType<SelectableTextBlock>().First();
    }
}
