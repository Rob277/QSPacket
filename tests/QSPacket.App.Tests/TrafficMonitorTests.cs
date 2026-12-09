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

        Assert.Equal(MonitorDirection.Received, line.Direction);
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

        Assert.Equal(MonitorDirection.Transmitted, line.Direction);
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
}
