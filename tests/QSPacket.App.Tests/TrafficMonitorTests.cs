using Packet.Ax25;
using Packet.Core;
using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.App.Tests;

public class TrafficMonitorTests
{
    private static TrafficMonitorViewModel NewMonitor() => new(_ => "VHF");

    [Fact]
    public void A_ui_frame_shows_its_path_pid_and_payload()
    {
        var frame = Ax25Frame.Ui(
            Callsign.Parse("APRS"),
            Callsign.Parse("W1ABC-7"),
            "hello"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        string line = NewMonitor().FormatLine(1, transmitted: false, frame.ToBytes());

        Assert.Contains("APRS>W1ABC-7", line);
        Assert.Contains("RX", line);
        Assert.Contains("pid=0xF0", line);
        Assert.Contains("> hello", line);
        Assert.Matches(@"^\d{2}:\d{2}:\d{2}\s", line);
    }

    [Fact]
    public void A_digipeated_frame_marks_the_repeater_that_handled_it()
    {
        var frame = Ax25Frame.Ui(
            Callsign.Parse("APRS"),
            Callsign.Parse("W1ABC-7"),
            "hi"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: [Callsign.Parse("WIDE1-1")]);

        string line = NewMonitor().FormatLine(1, transmitted: true, frame.ToBytes());

        Assert.Contains("APRS>W1ABC-7,WIDE1-1", line);
    }

    [Fact]
    public async Task Frames_crossing_a_loopback_port_reach_the_trace()
    {
        var runtime = new NodeRuntime();
        var config = new PortConfig { PortNum = 1, Id = "INTERNAL", Type = "INTERNAL" };
        runtime.ApplyPortConfig([config]);

        // Direct dispatch: a test thread cannot pump the UI dispatcher.
        var monitor = new TrafficMonitorViewModel(_ => "INTERNAL", action => action());

        await using var ports = new PortManager(runtime);
        monitor.Attach(ports);

        await ports.OpenPortAsync(config);

        var frame = Ax25Frame.Ui(
            Callsign.Parse("APRS"),
            Callsign.Parse("GB7TST-7"),
            "test"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        await ports.SendAsync(1, frame.ToBytes());

        // The port loops the frame back, so both directions should show.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (monitor.FramesSeen < 2 && DateTime.UtcNow < deadline)
            await Task.Delay(20);

        Assert.Contains("TX", monitor.Text);
        Assert.Contains("RX", monitor.Text);
        Assert.Contains("APRS>GB7TST-7", monitor.Text);
    }

    [Fact]
    public void Pausing_freezes_the_trace_but_keeps_counting()
    {
        var monitor = new TrafficMonitorViewModel(_ => "VHF", action => action());

        monitor.TogglePauseCommand.Execute(null);
        Assert.Equal("Resume", monitor.PauseLabel);

        monitor.Record(1, transmitted: false, [0x01]);

        Assert.Equal(1, monitor.FramesSeen);
        Assert.DoesNotContain("not AX.25", monitor.Text);

        monitor.TogglePauseCommand.Execute(null);
        monitor.Record(1, transmitted: false, [0x01]);

        Assert.Contains("not AX.25", monitor.Text);
    }

    [Fact]
    public void Clearing_empties_the_trace_and_the_frame_count()
    {
        var monitor = new TrafficMonitorViewModel(_ => "VHF", action => action());
        monitor.Record(1, transmitted: false, [0x01]);

        monitor.ClearCommand.Execute(null);

        Assert.Equal(0, monitor.FramesSeen);
        Assert.DoesNotContain("not AX.25", monitor.Text);
    }

    [Fact]
    public void A_frame_that_is_not_ax25_is_reported_rather_than_dropped()
    {
        string line = NewMonitor().FormatLine(2, transmitted: true, [0x01, 0x02, 0x03]);

        Assert.Contains("TX", line);
        Assert.Contains("not AX.25", line);
    }

    /// <summary>
    /// A UI frame carries no sequence numbers, so it is not an I-frame and must
    /// not be painted as one.
    /// </summary>
    [Fact]
    public void A_received_ui_frame_is_marked_rx_and_not_an_information_frame()
    {
        var frame = Ax25Frame.Ui(
            Callsign.Parse("APRS"),
            Callsign.Parse("W1ABC-7"),
            "hello"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        MonitorLine line = NewMonitor().Describe(1, transmitted: false, frame.ToBytes());

        Assert.Equal(MonitorFlow.Received, line.Frame.Flow);
        Assert.False(line.IsTransmitted);
        Assert.False(line.IsInformationFrame);
    }

    /// <summary>
    /// The I-frame is the frame that carries data, so the trace has to say so
    /// for the view to colour it.
    /// </summary>
    [Fact]
    public void An_information_frame_is_marked_as_one()
    {
        byte[] frame = InformationFrame("APRS", "W1ABC-7");

        MonitorLine line = NewMonitor().Describe(1, transmitted: true, frame);

        Assert.Equal(MonitorFlow.Transmitted, line.Frame.Flow);
        Assert.True(line.IsInformationFrame);
        Assert.Contains("I", line.Text);
    }

    /// <summary>
    /// Takes a real UI frame and makes the one byte that turns it into an
    /// I-frame, so the trace is fed bytes a port could actually deliver.
    /// </summary>
    private static byte[] InformationFrame(string destination, string source)
    {
        var ui = Ax25Frame.Ui(
            Callsign.Parse(destination),
            Callsign.Parse(source),
            "hi"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        byte[] bytes = ui.ToBytes();

        // No digipeaters: two 7-byte addresses, then the control byte.
        bytes[14] = 0x00;

        Assert.True(Ax25Frame.TryParse(bytes, Ax25ParseOptions.Lenient, out var parsed));
        Assert.Equal(Ax25FrameType.I, parsed.FrameType);

        return bytes;
    }

    /// <summary>
    /// A moving window: the newest rows stay and the oldest go, one at a time,
    /// so a long night costs no more than the window shows.
    /// </summary>
    [Fact]
    public void The_trace_keeps_only_the_newest_rows()
    {
        var monitor = new TrafficMonitorViewModel(_ => "VHF", action => action());

        for (int i = 0; i < 600; i++) monitor.Record(1, transmitted: false, [0x01]);

        Assert.Equal(500, monitor.Lines.Count);
        Assert.True(monitor.HasLines);
    }

    [Fact]
    public void Clearing_removes_every_row()
    {
        var monitor = new TrafficMonitorViewModel(_ => "VHF", action => action());
        monitor.Record(1, transmitted: false, [0x01]);

        monitor.ClearCommand.Execute(null);

        Assert.Empty(monitor.Lines);
        Assert.False(monitor.HasLines);
    }

    // --------------------------------------------------------------- filters

    /// <summary>Puts one real UI frame through the trace.</summary>
    private static void RecordUi(
        TrafficMonitorViewModel monitor, int port, string from, string to, bool transmitted = false)
    {
        var frame = Ax25Frame.Ui(
            Callsign.Parse(to),
            Callsign.Parse(from),
            "hi"u8,
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        monitor.Record(port, transmitted, frame.ToBytes());
    }

    private static TrafficMonitorViewModel TwoPortMonitor() =>
        new(port => port == 1 ? "VHF" : "UHF", action => action());

    [Fact]
    public void Filtering_by_port_number_keeps_only_that_port()
    {
        var monitor = TwoPortMonitor();
        RecordUi(monitor, 1, "W1ABC", "APRS");
        RecordUi(monitor, 2, "W1ABC", "APRS");

        monitor.PortFilter = "2";

        MonitorLine line = Assert.Single(monitor.Lines);
        Assert.Equal(2, line.PortNum);
        Assert.DoesNotContain("VHF", monitor.Text);
    }

    [Fact]
    public void Filtering_by_port_id_ignores_case()
    {
        var monitor = TwoPortMonitor();
        RecordUi(monitor, 1, "W1ABC", "APRS");
        RecordUi(monitor, 2, "W1ABC", "APRS");

        monitor.PortFilter = "uhf";

        Assert.Equal(2, Assert.Single(monitor.Lines).PortNum);
    }

    [Fact]
    public void Filtering_by_callsign_matches_either_address()
    {
        var monitor = TwoPortMonitor();
        RecordUi(monitor, 1, "W1ABC-7", "APRS");

        monitor.CallFilter = "aprs";
        Assert.Single(monitor.Lines);

        monitor.CallFilter = "w1abc";
        Assert.Single(monitor.Lines);

        monitor.CallFilter = "K9XYZ";
        Assert.Empty(monitor.Lines);
        Assert.False(monitor.HasLines);
    }

    /// <summary>
    /// A frame the filter hides is still held, so clearing the filter brings
    /// the last few minutes back rather than only what follows.
    /// </summary>
    [Fact]
    public void A_filtered_out_frame_comes_back_when_the_filter_is_cleared()
    {
        var monitor = TwoPortMonitor();
        monitor.FrameTypeFilter = "SABM";

        RecordUi(monitor, 1, "W1ABC", "APRS");
        Assert.Empty(monitor.Lines);

        monitor.ClearFiltersCommand.Execute(null);

        Assert.Single(monitor.Lines);
    }

    [Fact]
    public void Filtering_by_frame_type_keeps_data_frames()
    {
        var monitor = TwoPortMonitor();
        RecordUi(monitor, 1, "W1ABC", "APRS");
        monitor.Record(1, transmitted: false, InformationFrame("APRS", "W1ABC"));

        monitor.FrameTypeFilter = "I";

        MonitorLine line = Assert.Single(monitor.Lines);
        Assert.True(line.IsInformationFrame);
    }

    [Fact]
    public void The_header_says_how_much_of_the_trace_is_shown()
    {
        var monitor = TwoPortMonitor();
        RecordUi(monitor, 1, "W1ABC", "APRS");
        RecordUi(monitor, 2, "W1ABC", "APRS");

        Assert.Equal("", monitor.CountsText);

        monitor.PortFilter = "1";

        Assert.Equal("1 of 2", monitor.CountsText);
        Assert.True(monitor.IsFiltered);
    }

    /// <summary>
    /// A filter that hides everything must say so, or the sysop cannot tell a
    /// quiet radio from a filter that is too narrow.
    /// </summary>
    [Fact]
    public void An_empty_trace_explains_whether_it_is_the_filter_or_the_radio()
    {
        var monitor = TwoPortMonitor();

        Assert.Contains("Waiting for traffic", monitor.EmptyState);

        RecordUi(monitor, 1, "W1ABC", "APRS");
        monitor.CallFilter = "K9XYZ";

        Assert.Contains("No frames match the filter", monitor.EmptyState);
    }

    // ----------------------------------------------------------------- saving

    [Fact]
    public async Task Saving_writes_the_rows_on_screen()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-trace-{Guid.NewGuid():N}.log");

        try
        {
            var monitor = TwoPortMonitor();
            monitor.RequestSavePathAsync = _ => Task.FromResult<string?>(path);
            RecordUi(monitor, 1, "W1ABC", "APRS");

            await monitor.SaveTraceCommand.ExecuteAsync(null);

            Assert.True(File.Exists(path));
            string text = await File.ReadAllTextAsync(path);

            Assert.Contains("from W1ABC to APRS", text);
            Assert.Contains("Saved 1 frame(s)", monitor.Notice);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Saving_with_a_filter_writes_only_the_visible_rows()
    {
        string path = Path.Combine(Path.GetTempPath(), $"qspacket-trace-{Guid.NewGuid():N}.log");

        try
        {
            var monitor = TwoPortMonitor();
            monitor.RequestSavePathAsync = _ => Task.FromResult<string?>(path);
            RecordUi(monitor, 1, "W1ABC", "APRS");
            RecordUi(monitor, 2, "W1ABC", "APRS");
            monitor.PortFilter = "1";

            await monitor.SaveTraceCommand.ExecuteAsync(null);

            // The header names the filter; only one frame block follows it.
            string text = await File.ReadAllTextAsync(path);

            Assert.Contains("Filters: port=1", text);
            Assert.Contains("Frames: 1", text);
            Assert.Equal(1, text.Split("[1] ").Length - 1);
            Assert.DoesNotContain("[2] ", text);
        }
        finally
        {
            if (File.Exists(path)) File.Delete(path);
        }
    }

    [Fact]
    public async Task Saving_an_empty_trace_does_not_ask_for_a_file()
    {
        var monitor = TwoPortMonitor();
        bool asked = false;
        monitor.RequestSavePathAsync = _ => { asked = true; return Task.FromResult<string?>(null); };

        await monitor.SaveTraceCommand.ExecuteAsync(null);

        Assert.False(asked);
        Assert.Contains("nothing to save", monitor.Notice, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task Cancelling_the_picker_writes_nothing()
    {
        var monitor = TwoPortMonitor();
        monitor.RequestSavePathAsync = _ => Task.FromResult<string?>(null);
        RecordUi(monitor, 1, "W1ABC", "APRS");

        await monitor.SaveTraceCommand.ExecuteAsync(null);

        Assert.Equal("", monitor.Notice);
    }
}
