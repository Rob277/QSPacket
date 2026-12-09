using Avalonia.Controls;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

/// <summary>
/// The map window refreshes itself once a second, and marks the chosen station
/// when a row is picked.
/// <para>
/// The timer starts when the data context arrives, as the other live windows do,
/// and stops on close, so a closed map costs nothing.
/// </para>
/// </summary>
public partial class MapWindow : Window
{
    private DispatcherTimer? _timer;

    public MapWindow()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => StartTimer();
        Closed += (_, _) => _timer?.Stop();
    }

    private void StartTimer()
    {
        _timer?.Stop();

        if (DataContext is not MapWindowViewModel) return;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) =>
        {
            if (DataContext is MapWindowViewModel vm) vm.Refresh();
        };
        _timer.Start();
    }
}
