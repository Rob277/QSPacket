using Avalonia.Controls;
using Avalonia.Threading;
using QSPacket.App.ViewModels;

namespace QSPacket.App.Views;

/// <summary>
/// The statistics window rereads the file every few seconds while it is open,
/// so a day that is being added to shows its new totals without a restart.
/// </summary>
public partial class StatisticsWindow : Window
{
    private DispatcherTimer? _timer;

    public StatisticsWindow()
    {
        InitializeComponent();

        DataContextChanged += (_, _) => StartTimer();
        Closed += (_, _) => _timer?.Stop();
    }

    private void StartTimer()
    {
        _timer?.Stop();

        if (DataContext is not StatisticsWindowViewModel) return;

        // Every five seconds: the file is written once a minute, so a faster
        // tick would only redraw the same numbers.
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _timer.Tick += (_, _) =>
        {
            if (DataContext is StatisticsWindowViewModel vm) vm.RefreshCommand.Execute(null);
        };
        _timer.Start();
    }
}
