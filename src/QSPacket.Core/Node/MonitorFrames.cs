using System.Globalization;
using System.Text;
using Packet.Ax25;
using Packet.Core;

namespace QSPacket.Core.Node;

/// <summary>Which way a traced frame went.</summary>
public enum MonitorFlow
{
    Received,
    Transmitted,
}

/// <summary>
/// One hop in a frame's path. The repeated bit is the asterisk every packet
/// display draws: without it a sysop cannot tell a station that came in direct
/// from one that crossed two digipeaters.
/// </summary>
public readonly record struct MonitorHop(string Call, bool Repeated);

/// <summary>
/// One frame as the traffic monitor keeps it: the bytes on the wire, the time
/// they crossed the port, and the fields the parser read from them.
/// <para>
/// The bytes are kept because a trace that has already been turned into text
/// cannot be exported to pcap, and the fields are kept because a filter that
/// re-parsed the text would sooner or later disagree with the line it belongs
/// to. A frame that does not parse keeps its bytes and says so, with the reason,
/// instead of a guess at what it might have been.
/// </para>
/// </summary>
public sealed record MonitorFrame
{
    /// <summary>When the frame crossed the port, for the column and the pcap.</summary>
    public required DateTimeOffset Time { get; init; }

    public required int PortNum { get; init; }

    public required string PortId { get; init; }

    public required MonitorFlow Flow { get; init; }

    /// <summary>The AX.25 frame without its FCS, exactly what the port carries.</summary>
    public required byte[] Raw { get; init; }

    /// <summary>False when the bytes are not an AX.25 frame.</summary>
    public bool Parsed { get; init; }

    /// <summary>Why the frame could not be read. Empty when it could.</summary>
    public string Problem { get; init; } = "";

    public string Source { get; init; } = "";

    public string Destination { get; init; } = "";

    public IReadOnlyList<MonitorHop> Path { get; init; } = [];

    /// <summary>The frame type in the words the rest of the app uses.</summary>
    public string FrameType { get; init; } = MonitorFilter.OtherType;

    /// <summary>The control byte, kept for the decoder's detail line.</summary>
    public byte Control { get; init; }

    public byte Pid { get; init; }

    public int? Ns { get; init; }

    public int? Nr { get; init; }

    /// <summary>The information field, unprintable bytes included.</summary>
    public byte[] Info { get; init; } = [];

    /// <summary>True when the frame carries an information field worth showing.</summary>
    public bool HasInfo => Info.Length > 0;

    public bool IsTransmitted => Flow == MonitorFlow.Transmitted;

    public string Direction => IsTransmitted ? "TX" : "RX";

    /// <summary>
    /// The line a sysop reads: time, port, direction, addresses, type, then the
    /// sequence fields and the payload.
    /// </summary>
    public string Summary => MonitorText.Summary(this);

    /// <summary>
    /// Reads one frame. The port and the time come from the caller because the
    /// frame itself does not know them.
    /// </summary>
    public static MonitorFrame Decode(
        int portNum,
        string portId,
        MonitorFlow flow,
        ReadOnlySpan<byte> frame,
        DateTimeOffset time)
    {
        byte[] raw = frame.ToArray();

        if (!Ax25Frame.TryParse(raw, Ax25ParseOptions.Lenient, out var parsed))
        {
            return new MonitorFrame
            {
                Time = time,
                PortNum = portNum,
                PortId = portId,
                Flow = flow,
                Raw = raw,
                Parsed = false,
                Problem = $"{raw.Length} bytes, not AX.25",
            };
        }

        return new MonitorFrame
        {
            Time = time,
            PortNum = portNum,
            PortId = portId,
            Flow = flow,
            Raw = raw,
            Parsed = true,
            Source = parsed.Source.Callsign.ToString(),
            Destination = parsed.Destination.Callsign.ToString(),
            Path = [.. parsed.Digipeaters.Select(d => new MonitorHop(d.Callsign.ToString(), d.CrhBit))],
            FrameType = parsed.FrameType.Mnemonic(),
            Control = parsed.Control,
            // The PID is only meaningful for a frame that carries one; the
            // parser reports null for the rest.
            Pid = parsed.Pid ?? 0,
            Ns = parsed.FrameType.IsInformation() ? parsed.Ns : null,
            Nr = parsed.FrameType.IsInformation() || parsed.FrameType.CarriesNr() ? parsed.Nr : null,
            Info = parsed.Info.ToArray(),
        };
    }
}

/// <summary>
/// The text of a frame, in one place, because the display, the text export and
/// the filter's search all have to agree about what a frame says.
/// </summary>
public static class MonitorText
{
    /// <summary>How much of a payload is printed before it is cut short.</summary>
    public const int MaxInfoLength = 160;

    /// <summary>ASCII only, cut short, and a dot for anything unprintable.</summary>
    public static string Printable(ReadOnlySpan<byte> info)
    {
        var text = new StringBuilder(Math.Min(info.Length, MaxInfoLength));

        foreach (byte b in info)
        {
            if (text.Length >= MaxInfoLength)
            {
                text.Append("...");
                break;
            }

            text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
        }

        return text.ToString();
    }

    /// <summary>The address path as every packet display writes it.</summary>
    public static string Addresses(MonitorFrame frame)
    {
        var text = new StringBuilder();
        text.Append(frame.Destination).Append('>').Append(frame.Source);

        foreach (var hop in frame.Path)
            text.Append(',').Append(hop.Call).Append(hop.Repeated ? "*" : "");

        return text.ToString();
    }

    /// <summary>The sequence fields and the payload, after the type.</summary>
    public static string Details(MonitorFrame frame)
    {
        var details = new StringBuilder();

        if (frame.Parsed && frame.FrameType == "UI" && frame.Pid != 0)
            details.Append($"pid=0x{frame.Pid:X2}  ");

        if (frame.Ns is int ns)
            details.Append($"ns={ns} ");

        if (frame.Nr is int nr)
            details.Append($"nr={nr}  ");

        if (frame.Info.Length > 0)
            details.Append("> ").Append(Printable(frame.Info));

        return details.ToString().TrimEnd();
    }

    public static string Summary(MonitorFrame frame)
    {
        // The port is padded so its column lines up whatever the id is called.
        string head = $"{frame.Time.ToString("HH:mm:ss", CultureInfo.InvariantCulture)}  " +
                      $"{frame.PortId.PadRight(8)} {frame.Direction}";

        if (!frame.Parsed) return $"{head}  ({frame.Problem})";

        string tail = Details(frame);
        string line = $"{head}  {Addresses(frame)}  {frame.FrameType}";

        return tail.Length == 0 ? line : $"{line}  {tail}";
    }

    /// <summary>
    /// A byte dump with offsets and an ASCII gutter, sixteen bytes a line. This
    /// is what a sysop needs to compare a frame with another program's decode,
    /// and it is the only view where a control character is visible at all.
    /// </summary>
    public static string Hex(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length == 0) return "(no information field)";

        var text = new StringBuilder(bytes.Length * 4);

        for (int offset = 0; offset < bytes.Length; offset += 16)
        {
            int count = Math.Min(16, bytes.Length - offset);

            text.Append(offset.ToString("X4", CultureInfo.InvariantCulture)).Append("  ");

            for (int i = 0; i < 16; i++)
            {
                if (i < count)
                    text.Append(bytes[offset + i].ToString("X2", CultureInfo.InvariantCulture)).Append(' ');
                else
                    text.Append("   ");

                if (i == 7) text.Append(' ');
            }

            text.Append(" |");

            for (int i = 0; i < count; i++)
            {
                byte b = bytes[offset + i];
                text.Append(b is >= 0x20 and < 0x7F ? (char)b : '.');
            }

            text.Append('|');

            if (offset + 16 < bytes.Length) text.Append('\n');
        }

        return text.ToString();
    }
}

/// <summary>
/// What the traffic monitor is asked to show. One object rather than a fistful
/// of strings, so the view model, a saved trace and the count line all describe
/// the same selection.
/// </summary>
public sealed record MonitorFilter(
    string Port = "",
    MonitorFlow? Flow = null,
    string Call = "",
    string Type = MonitorFilter.AnyType,
    string Pid = "",
    string Search = "")
{
    /// <summary>The type filter's "anything" entry.</summary>
    public const string AnyType = "All";

    /// <summary>Type of a frame that does not parse as AX.25.</summary>
    public const string OtherType = "Other";

    public static MonitorFilter Empty { get; } = new();

    public bool IsSet =>
        Port.Trim().Length > 0 ||
        Flow is not null ||
        Call.Trim().Length > 0 ||
        !Type.Equals(AnyType, StringComparison.OrdinalIgnoreCase) ||
        Pid.Trim().Length > 0 ||
        Search.Trim().Length > 0;

    /// <summary>True when the frame passes every filter that is set.</summary>
    public bool Matches(MonitorFrame frame)
    {
        string port = Port.Trim();

        if (port.Length > 0)
        {
            bool byNumber = int.TryParse(port, NumberStyles.Integer, CultureInfo.InvariantCulture, out int portNum);

            if (byNumber
                    ? frame.PortNum != portNum
                    : !frame.PortId.Contains(port, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (Flow is MonitorFlow flow && frame.Flow != flow) return false;

        string call = Call.Trim();

        if (call.Length > 0 && !Mentions(frame, call)) return false;

        if (!Type.Equals(AnyType, StringComparison.OrdinalIgnoreCase) &&
            !frame.FrameType.Equals(Type.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string pidText = Pid.Trim();

        if (pidText.Length > 0 &&
            (!TryParsePid(pidText, out byte pid) || !frame.Parsed || frame.Pid != pid))
        {
            return false;
        }

        string search = Search.Trim();

        return search.Length == 0 ||
               frame.Summary.Contains(search, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A call in the source, the destination, or anywhere in the digipeater
    /// path. A station heard through two hops is still that station.
    /// </summary>
    public static bool Mentions(MonitorFrame frame, string call) =>
        frame.Source.Contains(call, StringComparison.OrdinalIgnoreCase) ||
        frame.Destination.Contains(call, StringComparison.OrdinalIgnoreCase) ||
        frame.Path.Any(hop => hop.Call.Contains(call, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A PID as <c>0xF0</c>, <c>F0</c> or <c>240</c>. The library carries no PID
    /// names, so a name is not accepted: a filter that quietly ignored one would
    /// show every frame and look like a match.
    /// </summary>
    public static bool TryParsePid(string text, out byte pid)
    {
        pid = 0;
        string value = text.Trim();

        if (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
            return byte.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid);

        bool looksHex = value.Any(c => c is >= 'A' and <= 'F' or >= 'a' and <= 'f');

        return looksHex
            ? byte.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out pid)
            : byte.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out pid);
    }
}
