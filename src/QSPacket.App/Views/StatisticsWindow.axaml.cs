using Avalonia.Controls;
using Avalonia.Platform.Storage;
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

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);

        if (DataContext is StatisticsWindowViewModel vm) vm.RequestSavePathAsync = AskForPathAsync;
    }

    /// <summary>Where the CSV goes. Null when the sysop cancels.</summary>
    private async Task<string?> AskForPathAsync(string suggested, string title)
    {
        var file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggested,
            DefaultExtension = "csv",
            FileTypeChoices =
            [
                new FilePickerFileType("CSV") { Patterns = ["*.csv"] },
            ],
        });

        return file?.TryGetLocalPath();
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
