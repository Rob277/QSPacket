using System.Buffers.Binary;
using System.Text;
using Packet.Ax25;
using Packet.Core;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The traffic monitor's arithmetic: what a filter keeps, what the decoder reads
/// from a frame, and what an export writes. All of it is plain Core code with a
/// fixed clock, so none of these tests need a port or a window.
/// </summary>
public class MonitorFrameTests
{
    private static readonly DateTimeOffset When = new(2026, 12, 9, 14, 22, 31, TimeSpan.Zero);

    private static byte[] UiFrame(string destination = "APRS", string source = "W1ABC-7", string info = "hello",
        params string[] via)
    {
        var frame = Ax25Frame.Ui(
            Callsign.Parse(destination),
            Callsign.Parse(source),
            Encoding.ASCII.GetBytes(info),
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: via.Select(Callsign.Parse).ToList());

        return frame.ToBytes();
    }

    private static byte[] IFrame(byte ns = 1, byte nr = 2, string info = "hi")
    {
        // The library builds an I frame as I(destination, source, nr, ns, ...).
        var frame = Ax25Frame.I(
            Callsign.Parse("W1ABC-7"),
            Callsign.Parse("GB7TST"),
            nr,
            ns,
            Encoding.ASCII.GetBytes(info),
            Ax25Pid.NoLayer3,
            false,
            [],
            false);

        return frame.ToBytes();
    }

    private static MonitorFrame Decoded(
        byte[]? frame = null,
        int portNum = 1,
        string portId = "VHF",
        MonitorFlow flow = MonitorFlow.Received,
        DateTimeOffset? when = null) =>
        MonitorFrame.Decode(portNum, portId, flow, frame ?? UiFrame(), when ?? When);

    // ------------------------------------------------------------------ decode

    [Fact]
    public void A_ui_frame_reads_its_addresses_type_pid_and_payload()
    {
        var frame = Decoded(UiFrame("APRS", "W1ABC-7", "hello"));

        Assert.True(frame.Parsed);
        Assert.Equal("APRS", frame.Destination);
        Assert.Equal("W1ABC-7", frame.Source);
        Assert.Equal("UI", frame.FrameType);
        Assert.Equal(0xF0, frame.Pid);
        Assert.Equal("hello", Encoding.ASCII.GetString(frame.Info));
        Assert.Null(frame.Ns);

        Assert.Contains("APRS>W1ABC-7", frame.Summary);
        Assert.Contains("RX", frame.Summary);
        Assert.Contains("pid=0xF0", frame.Summary);
        Assert.Contains("> hello", frame.Summary);
        Assert.StartsWith("14:22:31  VHF", frame.Summary);
    }

    [Fact]
    public void The_path_keeps_a_repeater_and_marks_the_one_that_handled_it()
    {
        byte[] bytes = UiFrame("APRS", "W1ABC-7", "hi", "WIDE1-1");

        // The repeated bit lives in the spare bit of a digipeater's SSID byte.
        // The first digipeater is the third address field, seven bytes each.
        int ssidByte = (2 * 7) + 6;
        bytes[ssidByte] |= 0x80;

        var frame = Decoded(bytes);

        Assert.True(frame.Parsed);
        Assert.Single(frame.Path);
        Assert.Equal("WIDE1-1", frame.Path[0].Call);
        Assert.True(frame.Path[0].Repeated);
        Assert.Contains("WIDE1-1*", frame.Summary);
    }

    [Fact]
    public void An_information_frame_reads_its_sequence_numbers()
    {
        var frame = Decoded(IFrame(ns: 3, nr: 5));

        Assert.True(frame.Parsed);
        Assert.Equal("I", frame.FrameType);
        Assert.Equal(3, frame.Ns);
        Assert.Equal(5, frame.Nr);
        Assert.Contains("ns=3", frame.Summary);
        Assert.Contains("nr=5", frame.Summary);
    }

    [Fact]
    public void A_short_frame_says_so_instead_of_guessing()
    {
        var frame = Decoded([0x01, 0x02, 0x03]);

        Assert.False(frame.Parsed);
        Assert.Equal(3, frame.Raw.Length);
        Assert.Contains("not AX.25", frame.Problem);
        Assert.Contains("3 bytes, not AX.25", frame.Summary);
        Assert.Empty(frame.Source);
        Assert.Equal(MonitorFilter.OtherType, frame.FrameType);
    }

    // ------------------------------------------------------------------ filters

    private static MonitorFilter Filter(
        string port = "", MonitorFlow? flow = null, string call = "", string type = MonitorFilter.AnyType,
        string pid = "", string search = "") =>
        new(port, flow, call, type, pid, search);

    [Fact]
    public void An_empty_filter_keeps_everything_and_reports_itself_unset()
    {
        var filter = MonitorFilter.Empty;

        Assert.False(filter.IsSet);
        Assert.True(filter.Matches(Decoded()));
    }

    [Fact]
    public void The_port_filter_takes_a_number_or_part_of_a_name()
    {
        var frame = Decoded(portNum: 2, portId: "VHF 2m");

        Assert.True(Filter(port: "2").Matches(frame));
        Assert.True(Filter(port: "2m").Matches(frame));
        Assert.False(Filter(port: "1").Matches(frame));
        Assert.False(Filter(port: "UHF").Matches(frame));
    }

    [Fact]
    public void The_direction_filter_keeps_one_way_only()
    {
        var received = Decoded(flow: MonitorFlow.Received);
        var sent = Decoded(flow: MonitorFlow.Transmitted);

        Assert.True(Filter(flow: MonitorFlow.Received).Matches(received));
        Assert.False(Filter(flow: MonitorFlow.Received).Matches(sent));
        Assert.True(Filter(flow: MonitorFlow.Transmitted).Matches(sent));
    }

    [Fact]
    public void A_call_filter_finds_a_station_only_in_the_digipeater_path()
    {
        byte[] bytes = UiFrame("APRS", "W1ABC-7", "hi", "GB7TST-1");
        var frame = Decoded(bytes);

        Assert.True(Filter(call: "GB7TST").Matches(frame));
        Assert.True(Filter(call: "aprs").Matches(frame));
        Assert.False(Filter(call: "N0CALL").Matches(frame));
    }

    [Fact]
    public void The_type_filter_keeps_one_type_and_other_matches_the_unreadable()
    {
        var ui = Decoded();
        var broken = Decoded([0x01, 0x02, 0x03]);

        Assert.True(Filter(type: "UI").Matches(ui));
        Assert.False(Filter(type: "I").Matches(ui));
        Assert.True(Filter(type: MonitorFilter.OtherType).Matches(broken));
        Assert.False(Filter(type: "UI").Matches(broken));
    }

    [Fact]
    public void A_pid_filter_takes_hex_or_decimal_and_never_matches_an_unreadable_frame()
    {
        var ui = Decoded();
        var broken = Decoded([0x01, 0x02, 0x03]);

        Assert.True(Filter(pid: "0xF0").Matches(ui));
        Assert.True(Filter(pid: "F0").Matches(ui));
        Assert.True(Filter(pid: "240").Matches(ui));
        Assert.False(Filter(pid: "0xCF").Matches(ui));
        Assert.False(Filter(pid: "0xF0").Matches(broken));

        Assert.False(MonitorFilter.TryParsePid("NoLayer3", out _));
        Assert.False(MonitorFilter.TryParsePid("300", out _));
    }

    [Fact]
    public void Filters_combine_and_the_search_reads_the_whole_line()
    {
        var frame = Decoded(flow: MonitorFlow.Received, portNum: 1, portId: "VHF");

        Assert.True(Filter(port: "1", flow: MonitorFlow.Received, call: "W1ABC").Matches(frame));
        Assert.False(Filter(port: "1", flow: MonitorFlow.Transmitted).Matches(frame));
        Assert.True(Filter(search: "hello").Matches(frame));
        Assert.False(Filter(search: "goodbye").Matches(frame));
    }

    // --------------------------------------------------------------------- hex

    [Fact]
    public void Hex_shows_offsets_bytes_and_a_gutter()
    {
        byte[] bytes = [0x01, 0x02, 0x41, 0x42];

        string hex = MonitorText.Hex(bytes);

        Assert.StartsWith("0000  ", hex);
        Assert.Contains("01 02 41 42", hex);
        Assert.Contains("|..AB|", hex);
        Assert.Single(hex.Split('\n'));
    }

    [Fact]
    public void Hex_wraps_at_sixteen_bytes_and_marks_the_next_offset()
    {
        string hex = MonitorText.Hex(Enumerable.Range(0, 20).Select(i => (byte)i).ToArray());

        string[] lines = hex.Split('\n');

        Assert.Equal(2, lines.Length);
        Assert.StartsWith("0000", lines[0]);
        Assert.StartsWith("0010", lines[1]);
        Assert.EndsWith("13", lines[1].Split(" |")[0].TrimEnd());
    }

    [Fact]
    public void An_empty_information_field_says_so()
    {
        Assert.Equal("(no information field)", MonitorText.Hex([]));
    }

    // ------------------------------------------------------------------ export

    [Fact]
    public void The_text_export_names_the_file_and_writes_one_block_per_frame()
    {
        string text = MonitorExport.ToText([Decoded()], When, Filter(port: "1"));

        Assert.StartsWith("QSPacket traffic trace", text);
        Assert.Contains("Saved 2026-12-09 14:22:31", text);
        Assert.Contains("Filters: port=1", text);
        Assert.Contains("Frames: 1", text);
        Assert.Contains("Port 1 (VHF)  RX", text);
        Assert.Contains("from W1ABC-7 to APRS", text);
        Assert.Contains("type UI", text);
        Assert.Contains("info: hello", text);
    }

    [Fact]
    public void The_text_export_is_ascii_even_for_a_binary_payload()
    {
        var frame = Decoded(UiFrame(info: "\u00ff\u0080hi"));

        string text = MonitorExport.ToText([frame], When);

        Assert.All(text, c => Assert.True(c < 128, $"non-ASCII character {c} in the export"));
    }

    [Fact]
    public void An_unreadable_frame_still_exports_its_bytes()
    {
        string text = MonitorExport.ToText([Decoded([0x01, 0x02, 0x03])], When);

        Assert.Contains("not AX.25", text);
        Assert.Contains("0000  01 02 03", text);
    }

    [Fact]
    public void The_pcap_header_names_kiss_ax25_and_a_sane_snaplen()
    {
        byte[] pcap = MonitorExport.ToPcap([]);

        Assert.Equal(24, pcap.Length);
        Assert.Equal(0xa1b2c3d4u, BinaryPrimitives.ReadUInt32LittleEndian(pcap));
        Assert.Equal(2, BinaryPrimitives.ReadUInt16LittleEndian(pcap.AsSpan(4)));
        Assert.Equal(4, BinaryPrimitives.ReadUInt16LittleEndian(pcap.AsSpan(6)));
        Assert.Equal(65535u, BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(16)));
        Assert.Equal(236u, BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(20)));
    }

    [Fact]
    public void The_pcap_records_carry_the_time_and_the_kiss_framed_bytes()
    {
        var first = Decoded(flow: MonitorFlow.Received);
        var second = Decoded(IFrame(), flow: MonitorFlow.Transmitted, when: When.AddSeconds(5));

        byte[] pcap = MonitorExport.ToPcap([first, second]);

        int offset = 24;

        for (int i = 0; i < 2; i++)
        {
            MonitorFrame expected = i == 0 ? first : second;

            uint seconds = BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(offset));
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(offset + 8));
            uint original = BinaryPrimitives.ReadUInt32LittleEndian(pcap.AsSpan(offset + 12));

            Assert.Equal((uint)expected.Time.ToUnixTimeSeconds(), seconds);
            Assert.Equal((uint)(expected.Raw.Length + 1), length);
            Assert.Equal(length, original);

            Assert.Equal(0, pcap[offset + 16]);
            Assert.Equal(expected.Raw, pcap[(offset + 17)..(offset + 17 + (int)length - 1)]);

            offset += 16 + (int)length;
        }

        Assert.Equal(pcap.Length, offset);
    }

    [Fact]
    public void An_empty_export_is_a_valid_pcap_with_no_records()
    {
        byte[] pcap = MonitorExport.ToPcap([]);

        Assert.Equal(24, pcap.Length);
    }
}
