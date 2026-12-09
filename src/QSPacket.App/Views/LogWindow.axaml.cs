using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

/// <summary>
/// The log window. The view model reads the file; this part only owns the tick
/// and the two buttons that reach outside the window.
/// </summary>
public partial class LogWindow : Window
{
    private readonly DispatcherTimer _timer;

    public LogWindow()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            if (DataContext is LogWindowViewModel { Follow: true } vm) vm.Refresh();
        };

        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    private void OnRefreshClick(object? sender, RoutedEventArgs e) =>
        (DataContext as LogWindowViewModel)?.Refresh();

    private void OnOpenFolderClick(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LogWindowViewModel vm) return;

        try
        {
            // Showing the folder is more useful than opening a log in an editor:
            // the file is one of several the sysop may be asked to send.
            string? folder = Path.GetDirectoryName(vm.LogPath);

            if (folder is not null) Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
        }
        catch
        {
            // A machine with no file manager: the path is on screen anyway.
        }
    }
}
