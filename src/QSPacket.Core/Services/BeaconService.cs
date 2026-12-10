using System.Text;
using Packet.Ax25;
using Packet.Core;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;

namespace QSPacket.Core.Services;

/// <summary>
/// Periodically transmits a short beacon (UI frame) on each port the sysop
/// has enabled, with anti-collision staggering for ports that share one radio.
/// <para>
/// A beacon is a single AX.25 UI frame addressed to CQ with no layer-3
/// protocol, carrying the configured text. Ports on the same radio group are
/// given a fixed phase offset and a shared send lock so two transmitters on
/// one rig never key up together.
/// </para>
/// </summary>
public sealed class BeaconService : IAsyncDisposable
{
    private readonly NodeRuntime _runtime;
    private readonly PortManager _ports;
    private readonly Func<QspacketConfig> _config;

    private readonly object _gate = new();
    private readonly Dictionary<int, Task> _loops = [];
    private readonly Dictionary<string, SemaphoreSlim> _radioLocks = new(StringComparer.Ordinal);

    private CancellationTokenSource? _cts;
    private int _beaconsSent;
    private DateTimeOffset? _lastBeaconAt;

    public BeaconService(NodeRuntime runtime, PortManager ports, Func<QspacketConfig> config)
    {
        _runtime = runtime ?? throw new ArgumentNullException(nameof(runtime));
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _config = config ?? throw new ArgumentNullException(nameof(config));
    }

    public event EventHandler<BeaconLogEventArgs>? Logged;

    public bool IsRunning => _cts is not null && !_cts.IsCancellationRequested;

    public int BeaconsSent => _beaconsSent;
    public DateTimeOffset? LastBeaconAt => _lastBeaconAt;

    public void Start()
    {
        if (_cts is not null) return;

        var config = _config();
        var enabledPorts = config.Ports
            .Where(p => p.BeaconEnabled && p.BeaconIntervalMinutes > 0 &&
                        p.BeaconText.Length > 0 && !PortTypes.IsVara(p.Type))
            .ToList();

        if (enabledPorts.Count == 0) return;

        // Build one lock per radio group so ports sharing a rig serialize.
        foreach (var group in enabledPorts
            .Select(p => p.BeaconRadioGroup)
            .Where(g => !string.IsNullOrEmpty(g))
            .Distinct(StringComparer.Ordinal))
        {
            _radioLocks[group] = new SemaphoreSlim(1, 1);
        }

        var stagger = BeaconScheduler.ComputeStagger(enabledPorts);

        _cts = new CancellationTokenSource();
        var token = _cts.Token;
        foreach (var port in enabledPorts)
        {
            int offsetSeconds = stagger.TryGetValue(port.PortNum, out var o) ? o : 0;
            _loops[port.PortNum] = Task.Run(() => PortLoopAsync(port, offsetSeconds, token), token);
        }
    }

    private async Task PortLoopAsync(PortConfig port, int offsetSeconds, CancellationToken cancellationToken)
    {
        // Initial phase offset for anti-collision.
        if (offsetSeconds > 0)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(offsetSeconds), cancellationToken).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await SendBeaconAsync(port, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
            catch (Exception ex)
            {
                Log($"Beacon on {port.Id} failed: {ex.Message}");
            }

            int intervalMinutes = Math.Max(1, port.BeaconIntervalMinutes);
            try
            {
                await Task.Delay(TimeSpan.FromMinutes(intervalMinutes), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task SendBeaconAsync(PortConfig port, CancellationToken cancellationToken)
    {
        if (!_ports.IsPortRunning(port.PortNum)) return;

        var config = _config();
        if (!Callsign.TryParse(config.NodeCall, out var myCall)) return;

        SemaphoreSlim? radioLock = null;
        if (!string.IsNullOrEmpty(port.BeaconRadioGroup) &&
            _radioLocks.TryGetValue(port.BeaconRadioGroup, out var l))
        {
            radioLock = l;
        }

        if (radioLock is not null) await radioLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var frame = Ax25Frame.Ui(
                new Callsign("CQ", 0),
                myCall,
                Encoding.ASCII.GetBytes(port.BeaconText),
                Ax25Pid.NoLayer3,
                isCommand: true,
                pollFinal: false,
                digipeaters: []);

            await _ports.SendAsync(port.PortNum, frame.ToBytes(), cancellationToken).ConfigureAwait(false);

            Interlocked.Increment(ref _beaconsSent);
            _lastBeaconAt = DateTimeOffset.UtcNow;
            _runtime.RecordPortTraffic(port.PortNum, transmitted: true, bytes: frame.ToBytes().Length);
            Log($"Beacon sent on {port.Id} (port {port.PortNum}).");
        }
        finally
        {
            radioLock?.Release();
        }
    }

    public async Task StopAsync()
    {
        if (_cts is null) return;

        await _cts.CancelAsync().ConfigureAwait(false);

        foreach (var loop in _loops.Values)
        {
            try { await loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch { /* logged already */ }
        }

        _loops.Clear();

        foreach (var l in _radioLocks.Values) l.Dispose();
        _radioLocks.Clear();

        _cts.Dispose();
        _cts = null;
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void Log(string message) => Logged?.Invoke(this, new BeaconLogEventArgs { Message = message });
}

public sealed class BeaconLogEventArgs : EventArgs
{
    public string Message { get; init; } = "";
}
