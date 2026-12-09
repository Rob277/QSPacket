using Avalonia.Controls;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

/// <summary>
/// The forwarding window. The view model does the reading; this part owns the
/// one-second tick so a queue that starts moving is seen to move, and stops it
/// when the window closes.
/// </summary>
public partial class ForwardingWindow : Window
{
    private readonly DispatcherTimer _timer;

    public ForwardingWindow()
    {
        InitializeComponent();

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => (DataContext as ForwardingWindowViewModel)?.Refresh();

        _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }
}
