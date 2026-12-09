using Avalonia.Controls;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

/// <summary>
/// The topology window refreshes itself once a second from the live table.
/// <para>
/// The timer starts when the data context arrives rather than in the
/// constructor, because the window is built before its view model is assigned;
/// a timer started earlier would tick against a null context once and then run
/// for the life of the window doing nothing.
/// </para>
/// </summary>
public partial class TopologyWindow : Window
{
    private DispatcherTimer? _timer;

    public TopologyWindow()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => StartTimer();
        Closed += (_, _) => _timer?.Stop();
    }

    private void StartTimer()
    {
        _timer?.Stop();

        if (DataContext is not TopologyWindowViewModel) return;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            if (DataContext is TopologyWindowViewModel vm) vm.RefreshCommand.Execute(null);
        };
        _timer.Start();
    }
}
