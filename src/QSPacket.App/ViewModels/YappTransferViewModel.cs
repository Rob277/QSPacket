using CommunityToolkit.Mvvm.ComponentModel;
using QSPacket.Core.Yapp;

namespace QSPacket.App.ViewModels;

/// <summary>
/// One YAPP transfer over the open terminal session: the engine, the frames it
/// wants sent, and the numbers the panel shows.
/// <para>
/// The engine is sans-I/O, so this is where it meets the link: every frame it
/// produces goes out as a single transmission, and every byte the session
/// receives comes back in through <see cref="Feed"/>. Nothing here touches the
/// UI dispatcher, so it can be driven from a test.
/// </para>
/// </summary>
public sealed partial class YappTransferViewModel : ObservableObject
{
    private readonly Func<int, string, byte[], bool> _send;
    private readonly YappOptions _options;

    /// <summary>Frames sent per pump before giving the UI thread back.</summary>
    private const int MaxFramesPerPump = 64;

    private YappSession? _session;
    private int _portNum;
    private string _remote = "";

    public YappTransferViewModel(Func<int, string, byte[], bool> send, YappOptions options)
    {
        _send = send;
        _options = options;
    }

    /// <summary>Raised with the final message when a transfer stops being active.</summary>
    public event EventHandler<string>? Finished;

    [ObservableProperty] private bool _isActive;
    /// <summary>Engine control events, for the console log.</summary>
    public event EventHandler<string>? Line;

    [ObservableProperty] private bool _isSending;
    [ObservableProperty] private bool _isReceiving;

    [ObservableProperty] private string _status = "";
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _progressText = "";

    /// <summary>Where a received file lands.</summary>
    public string ReceiveDirectory => _options.ReceiveDirectory;

    /// <summary>
    /// True while this session's bytes belong to the transfer. The console uses
    /// it to stay out of the way: YAPP frames are binary, and printing them as
    /// text would both corrupt the display and hide the progress.
    /// <para>
    /// The full callsign is compared, SSID included: two SSIDs of one station
    /// are two sessions, and one could be transferring while the other is a
    /// terminal.
    /// </para>
    /// </summary>
    public bool Handles(int portNum, string remote) =>
        IsActive
        && _portNum == portNum
        && string.Equals(_remote, remote, StringComparison.OrdinalIgnoreCase);

    /// <summary>Starts sending a file to the station on the other end.</summary>
    public void SendFile(string path, int portNum, string remote)
    {
        if (path.Length == 0) throw new ArgumentException("No file was chosen.", nameof(path));

        Begin(portNum, remote, session =>
        {
            session.StartSend(path);
            IsSending = true;
        });
    }

    /// <summary>Arms the session for an incoming transfer.</summary>
    public void ArmReceive(int portNum, string remote)
    {
        Begin(portNum, remote, session =>
        {
            session.StartReceive();
            IsReceiving = true;
        });
    }

    /// <summary>Takes bytes from the link for this transfer.</summary>
    public void Feed(int portNum, string remote, ReadOnlySpan<byte> data)
    {
        if (!Handles(portNum, remote) || _session is null) return;

        _session.Feed(data);
        Pump();
        Refresh();

        if (_session.IsFinished) End($"YAPP: {_session.Message}");
    }

    /// <summary>Cancels whatever is running and tells the far end why.</summary>
    public void Cancel(string reason = "Cancelled by the operator")
    {
        if (_session is not { IsActive: true }) return;

        _session.Cancel(reason);
        Pump();
        Refresh();
        End($"YAPP: {_session.Message}");
    }

    /// <summary>Advances the engine's inactivity timer.</summary>
    public void Tick(TimeSpan elapsed)
    {
        if (_session is not { IsActive: true }) return;

        _session.Tick(elapsed);
        Pump();
        Refresh();

        if (_session.IsFinished) End($"YAPP: {_session.Message}");
    }

    // --------------------------------------------------------------- plumbing

    private void Begin(int portNum, string remote, Action<YappSession> start)
    {
        Close();

        _portNum = portNum;
        _remote = remote;
        IsSending = false;
        IsReceiving = false;
        Progress = 0;
        ProgressText = "";

        var session = new YappSession(_options);
        session.Updated += (_, _) => Refresh();
        session.Log += (_, text) => Line?.Invoke(this, text);
        _session = session;

        try
        {
            start(session);
        }
        catch (Exception ex)
        {
            session.Reset();
            End($"YAPP could not start: {ex.Message}");
            return;
        }

        IsActive = true;
        Pump();
        Refresh();
    }

    /// <summary>
    /// Sends every frame the engine currently has. A data-heavy file produces
    /// one frame per call, so this drains until the engine has nothing left —
    /// the AX.25 session does the pacing from there.
    /// </summary>
    private void Pump()
    {
        if (_session is null) return;

        // Deliberately not gated on IsActive: a cancel or a failure queues its
        // last frame and then stops being active, and the far end still has to
        // be told.
        //
        // Capped, because a bulk file produces a frame per call: without a
        // limit a megabyte file would send thousands of frames in one go, block
        // the UI thread and hand the AX.25 session a queue it cannot pace. The
        // rest follow on the next tick, which the window drives every second.
        int sent = 0;
        while (sent < MaxFramesPerPump && _session.TryTakeFrame(out byte[] frame))
        {
            if (!_send(_portNum, _remote, frame))
            {
                _session.Cancel("The link refused the data");
                FlushCancel();
                return;
            }

            sent++;
        }
    }

    /// <summary>Sends the cancel frame a failed pump just queued.</summary>
    private void FlushCancel()
    {
        while (_session is not null && _session.TryTakeFrame(out byte[] frame))
            if (!_send(_portNum, _remote, frame)) return;
    }

    private void Refresh()
    {
        if (_session is null) return;

        Status = _session.Message ?? Describe(_session.State);
        ProgressText = DescribeProgress(_session.BytesTransferred, _session.TotalBytes);

        // A file of unknown length (a receiver before the header) has no
        // percentage to show; the byte count still moves.
        Progress = _session.TotalBytes > 0
            ? Math.Clamp(_session.BytesTransferred * 100.0 / _session.TotalBytes, 0, 100)
            : 0;
    }

    private void End(string status)
    {
        bool wasActive = IsActive;
        IsActive = false;
        IsSending = false;
        IsReceiving = false;

        // Refresh first, then the final message: the other way round the refresh
        // overwrites the status with whatever the engine still says.
        Refresh();
        Status = status;

        if (wasActive) Finished?.Invoke(this, status);
    }

    private void Close()
    {
        // Reset rather than dropping the reference: the engine can still be
        // holding an open file, and abandoning it would leak the handle.
        _session?.Reset();
        _session = null;
        IsActive = false;
        IsSending = false;
        IsReceiving = false;
    }

    private static string Describe(YappState state) => state switch
    {
        YappState.SendInit => "Waiting for the far end to answer",
        YappState.SendHeader => "Sending the header",
        YappState.Sending => "Sending",
        YappState.SendEndOfFile => "Closing the file",
        YappState.SendEndOfSession => "Closing the session",
        YappState.WaitForSender => "Waiting for a file",
        YappState.ReceiveHeader => "Waiting for the file header",
        YappState.Receiving => "Receiving",
        YappState.Done => "Finished",
        YappState.Failed => "Failed",
        _ => "",
    };

    private static string DescribeProgress(long done, long total) => total > 0
        ? $"{Size(done)} of {Size(total)} ({done * 100 / Math.Max(total, 1)}%)"
        : Size(done);

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} kB",
        _ => $"{bytes / (1024.0 * 1024):0.#} MB",
    };
}
