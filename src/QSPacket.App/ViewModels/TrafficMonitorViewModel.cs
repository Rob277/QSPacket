using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Packet.Ax25;
using QSPacket.Core.Ports;

namespace QSPacket.App.ViewModels;

/// <summary>Which way a traced frame went.</summary>
public enum MonitorDirection
{
    Received,
    Transmitted,
}

/// <summary>
/// One line of the trace: what it says, which way it went, and what the filters
/// need to know about it. The view colours the line from these, so the same
/// frame reads the same way every time it crosses a port.
/// </summary>
public sealed record MonitorLine(
    string Text,
    MonitorDirection Direction,
    bool IsInformationFrame,
    int PortNum,
    string PortId,
    string Source,
    string Destination,
    string FrameType)
{
    /// <summary>Bound to the row's tx class, so the colour comes from the theme.</summary>
    public bool IsTransmitted => Direction == MonitorDirection.Transmitted;

    /// <summary>True when either address contains the search text.</summary>
    public bool Mentions(string call) =>
        Source.Contains(call, StringComparison.OrdinalIgnoreCase) ||
        Destination.Contains(call, StringComparison.OrdinalIgnoreCase);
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
/// Lines are formatted on the thread that receives the frame and appended on the
/// UI thread, because a port's receive loop must never wait for the display.
/// The trace keeps the newest few hundred rows, and the display is a filtered
/// view of them, so neither appending nor filtering rebuilds the text.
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

    /// <summary>How much of a frame's payload is shown before it is elided.</summary>
    private const int MaxInfoLength = 160;

    /// <summary>The frame-type filter's "anything" entry.</summary>
    public const string AnyFrameType = "All";

    /// <summary>Frame type for a frame that does not parse as AX.25.</summary>
    private const string OtherFrameType = "Other";

    private readonly List<MonitorLine> _all = [];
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

    /// <summary>Text that must appear in either address. Empty shows every station.</summary>
    [ObservableProperty] private string _callFilter = "";

    /// <summary>One frame type, or <see cref="AnyFrameType"/>.</summary>
    [ObservableProperty] private string _frameTypeFilter = AnyFrameType;

    /// <summary>The frame types the filter offers.</summary>
    public static IReadOnlyList<string> FrameTypeChoices { get; } =
    [
        AnyFrameType, "I", "UI", "SABM", "DISC", "UA", "DM", "RR", "RNR", "REJ",
        "FRMR", "XID", "TEST", OtherFrameType,
    ];

    public bool IsFiltered =>
        PortFilter.Trim().Length > 0 ||
        CallFilter.Trim().Length > 0 ||
        !FrameTypeFilter.Equals(AnyFrameType, StringComparison.OrdinalIgnoreCase);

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

    partial void OnCallFilterChanged(string value) => ApplyFilter();

    partial void OnFrameTypeFilterChanged(string value) => ApplyFilter();

    /// <summary>True when a line passes every filter that is set.</summary>
    public bool Matches(MonitorLine line)
    {
        string port = PortFilter.Trim();
        if (port.Length > 0)
        {
            bool byNumber = int.TryParse(port, out int portNum);

            if (byNumber
                    ? line.PortNum != portNum
                    : !line.PortId.Contains(port, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        string call = CallFilter.Trim();
        if (call.Length > 0 && !line.Mentions(call)) return false;

        return FrameTypeFilter.Equals(AnyFrameType, StringComparison.OrdinalIgnoreCase) ||
               line.FrameType.Equals(FrameTypeFilter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Rebuilds the visible trace from the held rows.</summary>
    private void ApplyFilter()
    {
        Lines.Clear();

        foreach (var line in _all)
        {
            if (Matches(line)) Lines.Add(line);
        }

        RaiseCounts();
    }

    // ------------------------------------------------------------- commands

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

    /// <summary>Empties the trace and restarts the frame count.</summary>
    [RelayCommand]
    private void Clear()
    {
        _all.Clear();
        Lines.Clear();
        FramesSeen = 0;
        Notice = "";
        RaiseCounts();
    }

    /// <summary>Removes the filters, showing every held row again.</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        PortFilter = "";
        CallFilter = "";
        FrameTypeFilter = AnyFrameType;
    }

    /// <summary>
    /// Set by the window, so "Save trace" can ask for a file. The argument is a
    /// suggested name; null means the sysop cancelled.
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
            await File.WriteAllLinesAsync(path, Lines.Select(line => line.Text));
            Notice = $"Saved {Lines.Count} line(s) to {path}";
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
    /// Formats and appends one frame. Separate from the event handlers so a test
    /// can drive the display without a live port.
    /// </summary>
    public void Record(int portNum, bool transmitted, byte[] frame) =>
        _dispatch(() => Append(Describe(portNum, transmitted, frame)));

    /// <summary>
    /// One frame as a row the view can colour and filter. The direction, the
    /// type and the addresses come from the parse, not from the text, so a
    /// filter cannot disagree with what the line says.
    /// </summary>
    public MonitorLine Describe(int portNum, bool transmitted, byte[] frame)
    {
        string text = FormatLine(portNum, transmitted, frame, out bool information,
            out string source, out string destination, out string frameType);

        return new MonitorLine(
            text,
            transmitted ? MonitorDirection.Transmitted : MonitorDirection.Received,
            information,
            portNum,
            _portIdFor(portNum),
            source,
            destination,
            frameType);
    }

    private void Append(MonitorLine line)
    {
        FramesSeen++;

        if (IsPaused) return;

        _all.Add(line);
        while (_all.Count > MaxLines) _all.RemoveAt(0);

        if (Matches(line))
        {
            Lines.Add(line);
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

    /// <summary>
    /// One line, in the order a packet sysop reads it: time, port, direction,
    /// addresses, frame type, then the sequence fields and any payload.
    /// </summary>
    public string FormatLine(int portNum, bool transmitted, byte[] frame) =>
        FormatLine(portNum, transmitted, frame, out _, out _, out _, out _);

    private string FormatLine(
        int portNum,
        bool transmitted,
        byte[] frame,
        out bool information,
        out string source,
        out string destination,
        out string frameType)
    {
        information = false;
        source = "";
        destination = "";
        frameType = OtherFrameType;

        string time = DateTimeOffset.Now.ToString("HH:mm:ss");
        string port = _portIdFor(portNum);
        string direction = transmitted ? "TX" : "RX";

        if (!Ax25Frame.TryParse(frame, Packet.Core.Ax25ParseOptions.Lenient, out var parsed))
            return $"{time}  {port,-8} {direction}  ({frame.Length} bytes, not AX.25)";

        source = parsed.Source.Callsign.ToString();
        destination = parsed.Destination.Callsign.ToString();
        frameType = parsed.FrameType.Mnemonic();

        // Addresses wrap a callsign plus the command/repeated bits, so the
        // callsign is what gets printed. A digipeater with its repeated bit set
        // is marked with an asterisk, as every packet display does.
        var addresses = new StringBuilder();
        addresses.Append(destination).Append('>').Append(source);

        foreach (var digipeater in parsed.Digipeaters)
            addresses.Append(',').Append(digipeater.Callsign).Append(digipeater.CrhBit ? "*" : "");

        var details = new StringBuilder();

        if (parsed.IsUi && parsed.Pid != 0)
            details.Append($"pid=0x{parsed.Pid:X2}  ");

        if (parsed.FrameType.IsInformation())
        {
            information = true;
            details.Append($"ns={parsed.Ns} nr={parsed.Nr}  ");
        }
        else if (parsed.FrameType.CarriesNr())
        {
            details.Append($"nr={parsed.Nr}  ");
        }

        if (parsed.Info.Length > 0)
            details.Append("> ").Append(Printable(parsed.Info.Span));

        string line = $"{time}  {port,-8} {direction}  {addresses}  {frameType}";

        string tail = details.ToString().TrimEnd();
        return tail.Length == 0 ? line : $"{line}  {tail}";
    }

    /// <summary>
    /// A frame's payload is bytes, not text: anything non-printable is shown as
    /// a dot so a binary payload cannot scramble the display.
    /// </summary>
    private static string Printable(ReadOnlySpan<byte> info)
    {
        var text = new StringBuilder(Math.Min(info.Length, MaxInfoLength));

        foreach (byte b in info)
        {
            if (text.Length >= MaxInfoLength)
            {
                text.Append('\u2026');
                break;
            }

            text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
        }

        return text.ToString();
    }
}
