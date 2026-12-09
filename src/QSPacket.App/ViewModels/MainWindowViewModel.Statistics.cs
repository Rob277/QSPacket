using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The daily statistics: the numbers the node keeps for itself.
/// <para>
/// The store belongs to the node when it is running, so the host's own count of
/// connects and the window's samples of frames and stations go into one file
/// with one writer. With no node there is still a store, because the window
/// must be able to show yesterday's file before anything starts.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    private StatisticsStore? _ownStore;
    private StatisticsCollector? _statistics;
    private StatisticsStore? _statisticsOn;
    private bool _statisticsTickBusy;

    /// <summary>
    /// The statistics store: the node's when it owns one, otherwise a copy of
    /// the file beside the configuration.
    /// </summary>
    public StatisticsStore StatisticsStore
    {
        get
        {
            if (_host?.Statistics is { } hosted) return hosted;

            if (_ownStore is not null) return _ownStore;

            var store = Core.Node.StatisticsStore.Load(
                Core.Node.StatisticsStore.PathFor(ConfigPath), Config.StatisticsRetentionDays);

            store.RetentionDays = Config.StatisticsRetentionDays;
            store.ApplyRetention(DateTimeOffset.UtcNow);

            _ownStore = store;
            return store;
        }
    }

    /// <summary>
    /// The collector for the store in use. Rebuilt when the node starts or
    /// stops, because the store behind it changes, and a collector holding the
    /// old one would keep counting into a file nothing saves.
    /// </summary>
    public StatisticsCollector Statistics
    {
        get
        {
            var store = StatisticsStore;

            if (_statistics is not null && ReferenceEquals(_statisticsOn, store))
            {
                return _statistics;
            }

            _statistics = new StatisticsCollector(store);
            _statisticsOn = store;

            return _statistics;
        }
    }

    /// <summary>Opens the statistics window.</summary>
    [RelayCommand]
    private void OpenStatistics() => WindowRequested?.Invoke(this, "statistics");

    /// <summary>
    /// One reading, from the same state the tables show. Called from the
    /// window's one-second timer; a sample that is still running is skipped
    /// rather than queued.
    /// </summary>
    public void TickStatistics()
    {
        if (_statisticsTickBusy) return;

        _statisticsTickBusy = true;

        try
        {
            var ports = State.Ports
                .Select(p => new StatisticsPortSample(p.PortNum, p.FramesTx, p.FramesRx, p.FramesBad))
                .ToList();

            var heard = State.Mheard.Select(m => m.Call).ToList();
            DateTimeOffset? startedAt = _host?.StartedAt;

            var collector = Statistics;
            collector.Store.RetentionDays = Config.StatisticsRetentionDays;

            collector.Sample(DateTimeOffset.UtcNow, ports, heard, startedAt);
        }
        finally
        {
            _statisticsTickBusy = false;
        }
    }

    /// <summary>The window's reading of the file, rebuilt while the window is open.</summary>
    public StatisticsReport BuildStatisticsReport() =>
        StatisticsReportBuilder.Build(StatisticsStore, DateTimeOffset.UtcNow);
}
