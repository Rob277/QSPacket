using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;

namespace QSPacket.App.ViewModels;

/// <summary>
/// One row of the trace: the frame it stands for, and the line it draws. The
/// row keeps the frame, so selecting it can show the fields the parser read
/// rather than re-reading the text.
/// </summary>
public sealed record MonitorLine(MonitorFrame Frame, string Text)
{
    /// <summary>Bound to the row's tx class, so the colour comes from the theme.</summary>
    public bool IsTransmitted => Frame.IsTransmitted;

    /// <summary>An I-frame carries a send sequence number; the view marks it.</summary>
    public bool IsInformationFrame => Frame.Ns is not null;

    public int PortNum => Frame.PortNum;

    public string PortId => Frame.PortId;

    public string Source => Frame.Source;

    public string Destination => Frame.Destination;

    public string FrameType => Frame.FrameType;
}

/// <summary>
/// A live trace of every frame on every port, in the manner of BPQ's monitor.
/// <para>
/// The node's tables say what is <em>known</em>; this says what was
/// <em>heard</em>. That is what a sysop needs when a station reports calling in
/// and nothing appeared: the frame either crossed the port or it did not, and
/// the trace shows which.
/// </para>
/// <para>
/// Frames are parsed once, when they arrive, and kept as <see cref="MonitorFrame"/>.
/// The display, the count, the search and both exports then read the same
/// object, so a filter cannot disagree with the line it belongs to and a saved
/// trace is the trace that was on screen.
/// </para>
/// </summary>
public sealed partial class TrafficMonitorViewModel : ObservableObject
{
    /// <summary>
    /// Lines retained. A monitor is a moving window, not a log: enough to scroll
    /// back through the last exchange, not so much that a long night costs more
    /// memory than the radio traffic that feeds it.
    /// </summary>
    private const int MaxLines = 500;

    /// <summary>The direction filter's "anything" entry.</summary>
    public const string AnyDirection = "All";

    /// <summary>The frame-type filter's "anything" entry.</summary>
    public const string AnyFrameType = MonitorFilter.AnyType;

    private readonly List<MonitorFrame> _all = [];

    /// <summary>
    /// Every frame the monitor holds, oldest first, without the filter. Read by
    /// the diagnostics file, which wants what the port saw rather than what the
    /// sysop was looking at.
    /// </summary>
    public IReadOnlyList<MonitorFrame> AllFrames => _all;
    private readonly Func<int, string> _portIdFor;
    private readonly Action<Action> _dispatch;

    private PortManager? _attached;

    private const string WaitingText =
        "Waiting for traffic. Frames crossing a port appear here as they happen, in both directions.\n"
        + "Local console commands do not transmit: beacons, NODES broadcasts and station connections do.";

    /// <param name="portIdFor">Port id by port number, for the trace's column.</param>
    /// <param name="dispatch">
    /// How to reach the UI thread. The default posts to the Avalonia dispatcher;
    /// a test supplies a direct call, because a test thread cannot pump another
    /// thread's dispatcher.
    /// </param>
    public TrafficMonitorViewModel(Func<int, string> portIdFor, Action<Action>? dispatch = null)
    {
        _portIdFor = portIdFor ?? throw new ArgumentNullException(nameof(portIdFor));
        _dispatch = dispatch ?? DispatchToUiThread;

        Lines.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasLines));
            OnPropertyChanged(nameof(Text));
        };
    }

    private static void DispatchToUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    /// <summary>The trace after the filters, oldest line first and newest last.</summary>
    public ObservableCollection<MonitorLine> Lines { get; } = [];

    /// <summary>False when the filter, or a quiet radio, leaves nothing to show.</summary>
    public bool HasLines => Lines.Count > 0;

    /// <summary>
    /// The visible trace as one string. Built when something asks for it, which
    /// is a save or a test, never the display.
    /// </summary>
    public string Text => string.Join('\n', Lines.Select(line => line.Text));

    /// <summary>Frames seen since the monitor was attached.</summary>
    [ObservableProperty] private long _framesSeen;

    /// <summary>
    /// True when the display is frozen. Frames keep being counted, but nothing
    /// is added: a trace that scrolls out from under you is unreadable exactly
    /// when you most want to read it.
    /// </summary>
    [ObservableProperty] private bool _isPaused;

    public string PauseLabel => IsPaused ? "Resume" : "Pause";

    public string StateText => IsPaused ? "paused — frames are counted but not shown" : "live";

    /// <summary>What the colours mean, shown beside the state.</summary>
    public string Legend => "TX blue · RX plain · I-frames green";

    // ----------------------------------------------------------------- filters

    /// <summary>Port number or port id. Empty shows every port.</summary>
    [ObservableProperty] private string _portFilter = "";

    /// <summary>All, TX or RX.</summary>
    [ObservableProperty] private string _flowFilter = AnyDirection;

    /// <summary>
    /// Text that must appear in an address, or in the digipeater path. Empty
    /// shows every station.
    /// </summary>
    [ObservableProperty] private string _callFilter = "";

    /// <summary>One frame type, or <see cref="AnyFrameType"/>.</summary>
    [ObservableProperty] private string _frameTypeFilter = AnyFrameType;

    /// <summary>A protocol id as <c>0xF0</c>, <c>F0</c> or <c>240</c>. Empty shows every PID.</summary>
    [ObservableProperty] private string _pidFilter = "";

    /// <summary>Text that must appear anywhere in the line. Empty shows everything.</summary>
    [ObservableProperty] private string _searchFilter = "";

    /// <summary>The direction choices the filter offers.</summary>
    public static IReadOnlyList<string> FlowChoices { get; } = [AnyDirection, "TX", "RX"];

    /// <summary>The frame types the filter offers.</summary>
    public static IReadOnlyList<string> FrameTypeChoices { get; } =
    [
        AnyFrameType, "I", "UI", "SABM", "DISC", "UA", "DM", "RR", "RNR", "REJ",
        "FRMR", "XID", "TEST", MonitorFilter.OtherType,
    ];

    /// <summary>
    /// The filters as the node sees them. One record, so the filter, the count
    /// and a saved trace all describe the same selection.
    /// </summary>
    public MonitorFilter CurrentFilter => new(
        PortFilter,
        FlowFilter.Equals("TX", StringComparison.OrdinalIgnoreCase) ? MonitorFlow.Transmitted
            : FlowFilter.Equals("RX", StringComparison.OrdinalIgnoreCase) ? MonitorFlow.Received
            : null,
        CallFilter,
        FrameTypeFilter,
        PidFilter,
        SearchFilter);

    public bool IsFiltered => CurrentFilter.IsSet;

    /// <summary>How many of the held rows the filter leaves, for the header.</summary>
    public string CountsText => IsFiltered ? $"{Lines.Count} of {_all.Count}" : "";

    /// <summary>
    /// What the trace says when it has no rows to show. A blank panel gives no
    /// clue whether the monitor works or the radio is quiet; a filter that hides
    /// everything says so instead, so an empty trace is never a mystery.
    /// </summary>
    public string EmptyState => _all.Count == 0 ? WaitingText : "No frames match the filter.";

    partial void OnIsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(PauseLabel));
        OnPropertyChanged(nameof(StateText));
    }

    partial void OnPortFilterChanged(string value) => ApplyFilter();

    partial void OnFlowFilterChanged(string value) => ApplyFilter();

    partial void OnCallFilterChanged(string value) => ApplyFilter();

    partial void OnFrameTypeFilterChanged(string value) => ApplyFilter();

    partial void OnPidFilterChanged(string value) => ApplyFilter();

    partial void OnSearchFilterChanged(string value) => ApplyFilter();

    /// <summary>True when a frame passes every filter that is set.</summary>
    public bool Matches(MonitorFrame frame) => CurrentFilter.Matches(frame);

    /// <summary>Rebuilds the visible trace from the held frames.</summary>
    private void ApplyFilter()
    {
        Lines.Clear();

        foreach (var frame in _all)
        {
            if (Matches(frame)) Lines.Add(new MonitorLine(frame, frame.Summary));
        }

        RaiseCounts();
    }

    // --------------------------------------------------------------- selection

    /// <summary>The row the sysop picked, if any.</summary>
    [ObservableProperty] private MonitorLine? _selectedLine;

    /// <summary>True when a frame is selected and the decoder has something to show.</summary>
    public bool HasSelection => SelectedLine is not null;

    /// <summary>
    /// True when the information field is drawn as bytes rather than as text.
    /// The hex view is the only place a control character is visible at all.
    /// </summary>
    [ObservableProperty] private bool _showHex;

    public string HexLabel => ShowHex ? "Text" : "Hex";

    private MonitorFrame? SelectedFrame => SelectedLine?.Frame;

    public string DetailHeading => SelectedFrame is not { } frame
        ? ""
        : $"{frame.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  {frame.PortId}  {frame.Direction}";

    public string DetailAddresses => SelectedFrame is not { } frame || !frame.Parsed
        ? ""
        : $"{frame.Destination}>{frame.Source}  via {PathText(frame)}";

    public string DetailType => SelectedFrame is not { } frame || !frame.Parsed
        ? ""
        : $"type {frame.FrameType}   control 0x{frame.Control:X2}"
          + (frame.FrameType == "UI" ? $"   pid 0x{frame.Pid:X2}" : "");

    public string DetailSequence => SelectedFrame switch
    {
        null => "",
        { Parsed: false } => "",
        { Ns: int ns, Nr: int nr } => $"ns {ns}   nr {nr}",
        { Nr: int nr } => $"nr {nr}",
        _ => "",
    };

    public string DetailProblem => SelectedFrame is { Parsed: false } frame ? frame.Problem : "";

    public bool HasProblem => DetailProblem.Length > 0;

    /// <summary>The information field, as text or as bytes, per the toggle.</summary>
    public string InfoView => SelectedFrame is not { } frame
        ? ""
        : ShowHex
            ? MonitorText.Hex(frame.Info)
            : frame.Info.Length == 0 ? "(no information field)" : MonitorText.Printable(frame.Info);

    private static string PathText(MonitorFrame frame) =>
        frame.Path.Count == 0
            ? "direct"
            : string.Join(',', frame.Path.Select(hop => hop.Call + (hop.Repeated ? "*" : "")));

    partial void OnSelectedLineChanged(MonitorLine? value) => RaiseDetails();

    partial void OnShowHexChanged(bool value)
    {
        OnPropertyChanged(nameof(HexLabel));
        OnPropertyChanged(nameof(InfoView));
    }

    private void RaiseDetails()
    {
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(DetailHeading));
        OnPropertyChanged(nameof(DetailAddresses));
        OnPropertyChanged(nameof(DetailType));
        OnPropertyChanged(nameof(DetailSequence));
        OnPropertyChanged(nameof(DetailProblem));
        OnPropertyChanged(nameof(HasProblem));
        OnPropertyChanged(nameof(InfoView));
    }

    [RelayCommand]
    private void ToggleHex() => ShowHex = !ShowHex;

    // ------------------------------------------------------------- commands

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

    /// <summary>Empties the trace and restarts the frame count.</summary>
    [RelayCommand]
    private void Clear()
    {
        _all.Clear();
        Lines.Clear();
        SelectedLine = null;
        FramesSeen = 0;
        Notice = "";
        RaiseCounts();
    }

    /// <summary>Removes the filters, showing every held frame again.</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        PortFilter = "";
        FlowFilter = AnyDirection;
        CallFilter = "";
        FrameTypeFilter = AnyFrameType;
        PidFilter = "";
        SearchFilter = "";
    }

    /// <summary>
    /// Set by the window, so "Save trace" and "Save pcap" can ask for a file.
    /// The argument is a suggested name; null means the sysop cancelled.
    /// </summary>
    public Func<string, Task<string?>>? RequestSavePathAsync { get; set; }

    /// <summary>What the last save did, in one line.</summary>
    [ObservableProperty] private string _notice = "";

    /// <summary>
    /// Writes the rows on screen to a text file. What is saved is what is shown,
    /// so a filtered trace is a usable report rather than a copy of everything.
    /// </summary>
    [RelayCommand]
    private async Task SaveTraceAsync()
    {
        if (RequestSavePathAsync is null) return;

        if (Lines.Count == 0)
        {
            Notice = "There is nothing to save.";
            return;
        }

        string? path = await RequestSavePathAsync(
            $"monitor-{DateTime.Now:yyyyMMdd-HHmmss}.log");

        if (path is null) return;

        try
        {
            var frames = Lines.Select(line => line.Frame).ToList();

            await File.WriteAllTextAsync(
                path,
                MonitorExport.ToText(frames, DateTimeOffset.Now, CurrentFilter),
                Encoding.ASCII);

            Notice = $"Saved {frames.Count} frame(s) to {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = $"Could not save the trace: {ex.Message}";
        }
    }

    /// <summary>
    /// Writes the rows on screen as a pcap file, which Wireshark reads as AX.25.
    /// The frames are the bytes the port carried, so nothing is made up on the
    /// way out.
    /// </summary>
    [RelayCommand]
    private async Task SavePcapAsync()
    {
        if (RequestSavePathAsync is null) return;

        if (Lines.Count == 0)
        {
            Notice = "There is nothing to save.";
            return;
        }

        string? path = await RequestSavePathAsync(
            $"monitor-{DateTime.Now:yyyyMMdd-HHmmss}.pcap");

        if (path is null) return;

        try
        {
            var frames = Lines.Select(line => line.Frame).ToList();

            await File.WriteAllBytesAsync(path, MonitorExport.ToPcap(frames));

            Notice = $"Saved {frames.Count} frame(s) to {path}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notice = $"Could not save the trace: {ex.Message}";
        }
    }

    // ---------------------------------------------------------------- traffic

    /// <summary>
    /// Follows a port manager's traffic in both directions. Attaching again
    /// replaces the previous manager, which is what a config reload does.
    /// </summary>
    public void Attach(PortManager ports)
    {
        ArgumentNullException.ThrowIfNull(ports);

        Detach();

        _attached = ports;
        ports.FrameReceived += OnFrameReceived;
        ports.FrameSent += OnFrameSent;
    }

    /// <summary>Stops following the port manager. Safe to call when detached.</summary>
    public void Detach()
    {
        if (_attached is null) return;

        _attached.FrameReceived -= OnFrameReceived;
        _attached.FrameSent -= OnFrameSent;
        _attached = null;
    }

    private void OnFrameReceived(object? sender, PortFrameEventArgs e) =>
        Record(e.PortNum, transmitted: false, e.Frame);

    private void OnFrameSent(object? sender, PortFrameEventArgs e) =>
        Record(e.PortNum, transmitted: true, e.Frame);

    /// <summary>
    /// Parses and appends one frame. Separate from the event handlers so a test
    /// can drive the display without a live port.
    /// </summary>
    public void Record(int portNum, bool transmitted, byte[] frame) =>
        _dispatch(() => Append(Decode(portNum, transmitted, frame)));

    /// <summary>One frame, with the fields a filter or a decoder wants.</summary>
    public MonitorFrame Decode(int portNum, bool transmitted, byte[] frame) =>
        MonitorFrame.Decode(
            portNum,
            _portIdFor(portNum),
            transmitted ? MonitorFlow.Transmitted : MonitorFlow.Received,
            frame,
            DateTimeOffset.Now);

    /// <summary>One frame as a row the view can colour.</summary>
    public MonitorLine Describe(int portNum, bool transmitted, byte[] frame)
    {
        var decoded = Decode(portNum, transmitted, frame);
        return new MonitorLine(decoded, decoded.Summary);
    }

    private void Append(MonitorFrame frame)
    {
        FramesSeen++;

        if (IsPaused) return;

        _all.Add(frame);
        while (_all.Count > MaxLines) _all.RemoveAt(0);

        if (Matches(frame))
        {
            Lines.Add(new MonitorLine(frame, frame.Summary));
            while (Lines.Count > MaxLines) Lines.RemoveAt(0);
        }

        RaiseCounts();
    }

    private void RaiseCounts()
    {
        OnPropertyChanged(nameof(IsFiltered));
        OnPropertyChanged(nameof(CountsText));
        OnPropertyChanged(nameof(EmptyState));
    }

    /// <summary>One line, in the order a packet sysop reads it.</summary>
    public string FormatLine(int portNum, bool transmitted, byte[] frame) =>
        Decode(portNum, transmitted, frame).Summary;
}
