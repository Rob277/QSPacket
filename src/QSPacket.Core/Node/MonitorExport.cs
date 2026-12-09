using System.Buffers.Binary;
using System.Globalization;
using System.Text;

namespace QSPacket.Core.Node;

/// <summary>
/// Writing the visible trace to a file. Two formats, because they answer two
/// different questions: text for a report a person reads, pcap for a program
/// that already knows how to read packets.
/// <para>
/// Both take the frames in display order and write only those, so an export is
/// what the sysop sees rather than a copy of everything the port heard.
/// </para>
/// </summary>
public static class MonitorExport
{
    /// <summary>
    /// The link type for KISS-framed AX.25 in a pcap file. Wireshark reads it as
    /// AX.25: the first byte is the KISS port, then the frame without its FCS.
    /// </summary>
    public const int LinkTypeAx25Kiss = 236;

    /// <summary>Longest record a standard pcap reader accepts.</summary>
    public const int SnapLength = 65535;

    /// <summary>A header a person can read, then one block per frame.</summary>
    public static string ToText(IEnumerable<MonitorFrame> frames, DateTimeOffset when, MonitorFilter? filter = null)
    {
        var text = new StringBuilder();

        text.Append("QSPacket traffic trace\n");
        text.Append("Saved ").Append(when.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append('\n');
        text.Append(filter is null || !filter.IsSet ? "Filters: none\n" : $"Filters: {Describe(filter)}\n");

        int index = 0;

        foreach (var frame in frames) index++;

        text.Append("Frames: ").Append(index).Append('\n');
        text.Append(new string('-', 72)).Append('\n');

        int number = 0;

        foreach (var frame in frames)
        {
            number++;

            text.Append('[').Append(number).Append("] ")
                .Append(frame.Time.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture))
                .Append("  Port ").Append(frame.PortNum)
                .Append(" (").Append(frame.PortId).Append(")  ")
                .Append(frame.Direction).Append('\n');

            if (!frame.Parsed)
            {
                text.Append("    ").Append(frame.Problem).Append('\n');
                text.Append("    bytes: ").Append(MonitorText.Hex(frame.Raw)).Append('\n');
                text.Append('\n');
                continue;
            }

            text.Append("    from ").Append(frame.Source)
                .Append(" to ").Append(frame.Destination)
                .Append(" via ").Append(Path(frame)).Append('\n');

            text.Append("    type ").Append(frame.FrameType)
                .Append("  control 0x").Append(frame.Control.ToString("X2", CultureInfo.InvariantCulture));

            if (frame.FrameType.Equals("UI", StringComparison.Ordinal))
                text.Append("  pid 0x").Append(frame.Pid.ToString("X2", CultureInfo.InvariantCulture));

            if (frame.Ns is int ns) text.Append("  ns ").Append(ns);

            if (frame.Nr is int nr) text.Append("  nr ").Append(nr);

            text.Append('\n');

            if (frame.Info.Length > 0)
                text.Append("    info: ").Append(MonitorText.Printable(frame.Info)).Append('\n');

            text.Append('\n');
        }

        return text.ToString();
    }

    private static string Path(MonitorFrame frame) =>
        frame.Path.Count == 0
            ? "direct"
            : string.Join(',', frame.Path.Select(hop => hop.Call + (hop.Repeated ? "*" : "")));

    private static string Describe(MonitorFilter filter)
    {
        var parts = new List<string>();

        if (filter.Port.Trim().Length > 0) parts.Add($"port={filter.Port.Trim()}");
        if (filter.Flow is MonitorFlow flow) parts.Add($"direction={(flow == MonitorFlow.Transmitted ? "TX" : "RX")}");
        if (filter.Call.Trim().Length > 0) parts.Add($"call={filter.Call.Trim()}");
        if (!filter.Type.Equals(MonitorFilter.AnyType, StringComparison.OrdinalIgnoreCase))
            parts.Add($"type={filter.Type}");
        if (filter.Pid.Trim().Length > 0) parts.Add($"pid={filter.Pid.Trim()}");
        if (filter.Search.Trim().Length > 0) parts.Add($"search={filter.Search.Trim()}");

        return string.Join(' ', parts);
    }

    /// <summary>
    /// A libpcap file with one record per frame. The bytes are the frame a KISS
    /// port carries: the 0x00 port byte, then AX.25 without its FCS. A reader
    /// that expects the FCS can be told to add it; a reader given a made-up one
    /// cannot tell it is wrong.
    /// </summary>
    public static byte[] ToPcap(IEnumerable<MonitorFrame> frames)
    {
        using var stream = new MemoryStream();

        // Global header. Written little-endian, which is what the magic below
        // means: a reader that finds this byte order knows how to read the rest.
        Span<byte> header = stackalloc byte[24];
        BinaryPrimitives.WriteUInt32LittleEndian(header[0..], 0xa1b2c3d4);
        BinaryPrimitives.WriteUInt16LittleEndian(header[4..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(header[6..], 4);
        BinaryPrimitives.WriteInt32LittleEndian(header[8..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[12..], 0);
        BinaryPrimitives.WriteUInt32LittleEndian(header[16..], SnapLength);
        BinaryPrimitives.WriteUInt32LittleEndian(header[20..], LinkTypeAx25Kiss);
        stream.Write(header);

        Span<byte> record = stackalloc byte[16];

        foreach (var frame in frames)
        {
            long seconds = frame.Time.ToUnixTimeSeconds();
            long microseconds = (frame.Time.Ticks % TimeSpan.TicksPerSecond) / 10;

            int length = frame.Raw.Length + 1;

            BinaryPrimitives.WriteUInt32LittleEndian(record[0..], (uint)seconds);
            BinaryPrimitives.WriteUInt32LittleEndian(record[4..], (uint)microseconds);
            BinaryPrimitives.WriteUInt32LittleEndian(record[8..], (uint)length);
            BinaryPrimitives.WriteUInt32LittleEndian(record[12..], (uint)length);
            stream.Write(record);

            stream.WriteByte(0);
            stream.Write(frame.Raw);
        }

        return stream.ToArray();
    }
}
