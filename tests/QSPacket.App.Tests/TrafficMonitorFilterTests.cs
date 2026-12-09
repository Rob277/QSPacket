using System.Buffers.Binary;
using Packet.Ax25;
using Packet.Core;
using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The monitor's filters, its decoder sheet and its exports, driven through the
/// view model with direct dispatch so no dispatcher is needed.
/// </summary>
public class TrafficMonitorFilterTests
{
    private static TrafficMonitorViewModel NewMonitor() =>
        new(_ => "VHF", action => action());

    private static byte[] Ui(string info = "hello", string source = "W1ABC-7") =>
        Ax25Frame.Ui(
            Callsign.Parse("APRS"),
            Callsign.Parse(source),
            System.Text.Encoding.ASCII.GetBytes(info),
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []).ToBytes();

    [Fact]
    public void A_direction_filter_keeps_one_way_and_counts_what_is_left()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, Ui());
        monitor.Record(1, transmitted: true, Ui());
        monitor.Record(1, transmitted: false, Ui());

        monitor.FlowFilter = "TX";

        Assert.Single(monitor.Lines);
        Assert.Equal("1 of 3", monitor.CountsText);
        Assert.True(monitor.IsFiltered);
    }

    [Fact]
    public void A_value_the_direction_filter_does_not_know_shows_both_ways()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, Ui());
        monitor.Record(1, transmitted: true, Ui());

        monitor.FlowFilter = "sideways";

        Assert.Equal(2, monitor.Lines.Count);
        Assert.False(monitor.IsFiltered);
        Assert.Null(monitor.CurrentFilter.Flow);
    }

    [Fact]
    public void A_pid_filter_of_a_pid_that_is_never_sent_hides_everything_and_says_why()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, Ui());
        monitor.PidFilter = "0xCF";

        Assert.Empty(monitor.Lines);
        Assert.Equal("No frames match the filter.", monitor.EmptyState);

        monitor.PidFilter = "F0";

        Assert.Single(monitor.Lines);
    }

    [Fact]
    public void The_search_box_matches_the_text_of_a_line()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, Ui("hello there"));
        monitor.SearchFilter = "there";

        Assert.Single(monitor.Lines);

        monitor.SearchFilter = "goodbye";

        Assert.Empty(monitor.Lines);
    }

    [Fact]
    public void Clearing_the_filters_shows_every_frame_again()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, Ui());
        monitor.PortFilter = "1";
        monitor.FlowFilter = "TX";
        monitor.PidFilter = "F0";
        monitor.SearchFilter = "hello";

        Assert.Empty(monitor.Lines);

        monitor.ClearFiltersCommand.Execute(null);

        Assert.Single(monitor.Lines);
        Assert.False(monitor.IsFiltered);
        Assert.Equal(MonitorFilter.AnyType, monitor.CurrentFilter.Type);
        Assert.Null(monitor.CurrentFilter.Flow);
    }

    [Fact]
    public void Selecting_a_frame_fills_the_decoder_and_the_hex_toggle_changes_it()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, Ui("hello"));

        Assert.False(monitor.HasSelection);

        monitor.SelectedLine = monitor.Lines[0];

        Assert.True(monitor.HasSelection);
        Assert.Contains("APRS>W1ABC-7", monitor.DetailAddresses);
        Assert.Contains("type UI", monitor.DetailType);
        Assert.Contains("pid 0xF0", monitor.DetailType);
        Assert.Equal("hello", monitor.InfoView);
        Assert.Equal("Hex", monitor.HexLabel);

        monitor.ToggleHexCommand.Execute(null);

        Assert.Equal("Text", monitor.HexLabel);
        Assert.StartsWith("0000", monitor.InfoView);
        Assert.Contains("68 65 6C 6C 6F", monitor.InfoView);
    }

    [Fact]
    public void An_unreadable_frame_says_so_in_the_decoder()
    {
        var monitor = NewMonitor();

        monitor.Record(1, transmitted: false, [0x01, 0x02, 0x03]);
        monitor.SelectedLine = monitor.Lines[0];

        Assert.True(monitor.HasProblem);
        Assert.Contains("not AX.25", monitor.DetailProblem);
        Assert.Equal("", monitor.DetailAddresses);
    }

    [Fact]
    public async Task Saving_a_pcap_writes_the_visible_frames()
    {
        var monitor = NewMonitor();
        monitor.Record(1, transmitted: false, Ui());

        string path = Path.Combine(Path.GetTempPath(), $"qsp-{Guid.NewGuid():N}.pcap");
        monitor.RequestSavePathAsync = _ => Task.FromResult<string?>(path);

        try
        {
            await monitor.SavePcapCommand.ExecuteAsync(null);

            Assert.True(File.Exists(path));

            byte[] pcap = await File.ReadAllBytesAsync(path);

            Assert.Equal(236u, BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(20)));
            Assert.Equal(24 + 16 + monitor.Lines[0].Frame.Raw.Length + 1, pcap.Length);
            Assert.Contains("Saved 1 frame(s)", monitor.Notice);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Saving_a_text_trace_writes_the_header_and_the_frame()
    {
        var monitor = NewMonitor();
        monitor.Record(1, transmitted: false, Ui("hello"));

        string path = Path.Combine(Path.GetTempPath(), $"qsp-{Guid.NewGuid():N}.log");
        monitor.RequestSavePathAsync = _ => Task.FromResult<string?>(path);

        try
        {
            await monitor.SaveTraceCommand.ExecuteAsync(null);

            string text = await File.ReadAllTextAsync(path);

            Assert.StartsWith("QSPacket traffic trace", text);
            Assert.Contains("info: hello", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Saving_with_nothing_visible_says_so_and_writes_no_file()
    {
        var monitor = NewMonitor();

        bool asked = false;
        monitor.RequestSavePathAsync = _ =>
        {
            asked = true;
            return Task.FromResult<string?>(null);
        };

        await monitor.SavePcapCommand.ExecuteAsync(null);

        Assert.False(asked);
        Assert.Equal("There is nothing to save.", monitor.Notice);
    }
}
