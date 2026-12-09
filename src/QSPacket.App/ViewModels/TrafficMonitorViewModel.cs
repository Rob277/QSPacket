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
/// One line of the trace: the text, which way it went, and whether it carried
/// data. The view colours the line from these, so the same frame reads the same
/// way every time it crosses a port.
/// </summary>
public sealed record MonitorLine(string Text, MonitorDirection Direction, bool IsInformationFrame)
{
    /// <summary>Bound to the row's tx class, so the colour comes from the theme.</summary>
    public bool IsTransmitted => Direction == MonitorDirection.Transmitted;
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
/// The view keeps the newest few hundred rows and drops the oldest, so appending
/// costs one row rather than a rebuild of the whole trace.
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

    private readonly Func<int, string> _portIdFor;
    private readonly Action<Action> _dispatch;

    private PortManager? _attached;

    /// <summary>
    /// What the monitor says before the first frame. An empty box gives no clue
    /// whether the monitor is working or the node is quiet, and local console
    /// commands transmit nothing — the most common reason someone sees a blank
    /// trace is that nothing has gone on the air yet.
    /// </summary>
    public string EmptyState { get; } =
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

    /// <summary>The trace, oldest line first and newest last.</summary>
    public ObservableCollection<MonitorLine> Lines { get; } = [];

    /// <summary>False only before the first frame or after a clear.</summary>
    public bool HasLines => Lines.Count > 0;

    /// <summary>
    /// The trace as one string. Built when something asks for it, which is a
    /// copy or a test, never the display.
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

    partial void OnIsPausedChanged(bool value)
    {
        OnPropertyChanged(nameof(PauseLabel));
        OnPropertyChanged(nameof(StateText));
    }

    [RelayCommand]
    private void TogglePause() => IsPaused = !IsPaused;

    /// <summary>Empties the trace and restarts the frame count.</summary>
    [RelayCommand]
    private void Clear()
    {
        Lines.Clear();
        FramesSeen = 0;
    }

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
    /// One frame as a row the view can colour. The direction and the frame type
    /// come from the parse, not from the text, so the colour cannot disagree
    /// with what the line says.
    /// </summary>
    public MonitorLine Describe(int portNum, bool transmitted, byte[] frame)
    {
        string text = FormatLine(portNum, transmitted, frame, out bool information);

        return new MonitorLine(
            text,
            transmitted ? MonitorDirection.Transmitted : MonitorDirection.Received,
            information);
    }

    private void Append(MonitorLine line)
    {
        FramesSeen++;

        if (IsPaused) return;

        Lines.Add(line);

        // One removal per frame at most, and nothing is reformatted.
        while (Lines.Count > MaxLines) Lines.RemoveAt(0);
    }

    /// <summary>
    /// One line, in the order a packet sysop reads it: time, port, direction,
    /// addresses, frame type, then the sequence fields and any payload.
    /// </summary>
    public string FormatLine(int portNum, bool transmitted, byte[] frame) =>
        FormatLine(portNum, transmitted, frame, out _);

    private string FormatLine(int portNum, bool transmitted, byte[] frame, out bool information)
    {
        information = false;

        string time = DateTimeOffset.Now.ToString("HH:mm:ss");
        string port = _portIdFor(portNum);
        string direction = transmitted ? "TX" : "RX";

        if (!Ax25Frame.TryParse(frame, Packet.Core.Ax25ParseOptions.Lenient, out var parsed))
            return $"{time}  {port,-8} {direction}  ({frame.Length} bytes, not AX.25)";

        // Addresses wrap a callsign plus the command/repeated bits, so the
        // callsign is what gets printed. A digipeater with its repeated bit set
        // is marked with an asterisk, as every packet display does.
        var addresses = new StringBuilder();
        addresses.Append(parsed.Destination.Callsign).Append('>').Append(parsed.Source.Callsign);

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

        string line = $"{time}  {port,-8} {direction}  {addresses}  {parsed.FrameType.Mnemonic()}";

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
