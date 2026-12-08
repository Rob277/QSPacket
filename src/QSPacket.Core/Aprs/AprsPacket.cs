using System.Text;
using Packet.Ax25;
using Packet.Core;

namespace QSPacket.Core.Aprs;

/// <summary>
/// One APRS packet, in the form both sides of a gateway need it.
/// <para>
/// APRS-IS speaks TNC2 text - <c>SRC&gt;DEST,DIGI1,DIGI2:payload</c> - while
/// the radio speaks AX.25 UI frames. Converting between them belongs in one
/// place, or the internet side and the RF side drift apart in small ways: a
/// missing digipeater here, an SSID dropped there. This type holds only the
/// fields that survive both encodings, so nothing can be lost silently.
/// </para>
/// <para>
/// A packet parsed here has been checked, not merely split. APRS-IS drops
/// malformed lines and a node that passes one on is the one that gets blamed,
/// so a bad header is refused at the door.
/// </para>
/// </summary>
public sealed record AprsPacket
{
    /// <summary>
    /// The longest line APRS-IS accepts. A longer packet is not an APRS packet
    /// and is refused rather than truncated.
    /// </summary>
    public const int MaxTnc2Length = 512;

    /// <summary>The station that sent it, with its SSID, upper case.</summary>
    public required string Source { get; init; }

    /// <summary>
    /// The AX.25 destination: the APRS "to-call" such as APRS or APDW15, or a
    /// specific station for a message.
    /// </summary>
    public required string Destination { get; init; }

    /// <summary>
    /// The digipeater path, in order, upper case. A hop that has already been
    /// repeated keeps its trailing <c>*</c>, because that is what the receiving
    /// station needs to know and what the line looked like when it arrived.
    /// </summary>
    public IReadOnlyList<string> Digipeaters { get; init; } = [];

    /// <summary>Everything after the colon, unchanged: APRS payloads are text.</summary>
    public required string Payload { get; init; }

    /// <summary>
    /// Parses one TNC2 line, refusing anything that is not a well-formed APRS
    /// packet. Server comments (lines starting with <c>#</c>) are not packets.
    /// </summary>
    public static bool TryParse(string? line, out AprsPacket packet)
    {
        packet = null!;

        if (string.IsNullOrWhiteSpace(line)) return false;

        string text = line.TrimEnd('\r', '\n');

        // The server's own chatter and keepalives start with '#'. They are
        // useful to read but must never be gated onto the air.
        if (text.Length == 0 || text[0] == '#') return false;
        if (text.Length > MaxTnc2Length) return false;

        int colon = text.IndexOf(':');
        if (colon <= 0 || colon == text.Length - 1) return false;

        string header = text[..colon];
        string payload = text[(colon + 1)..];

        // An APRS payload is printable ASCII. A control character means this is
        // not text at all - a binary frame read as a line, most likely - and
        // passing it on would break every receiver downstream.
        foreach (char c in payload)
            if (c is < ' ' or > '~') return false;

        int separator = header.IndexOf('>');
        if (separator <= 0) return false;

        string source = header[..separator];
        if (!IsCallsign(source)) return false;

        string[] path = header[(separator + 1)..].Split(',');
        if (path.Length == 0 || !IsCallsign(path[0])) return false;

        var digipeaters = new List<string>(Math.Max(0, path.Length - 1));

        for (int i = 1; i < path.Length; i++)
        {
            string hop = path[i];
            bool repeated = hop.EndsWith('*');

            if (repeated) hop = hop[..^1];
            if (!IsCallsign(hop)) return false;

            digipeaters.Add(repeated ? hop.ToUpperInvariant() + "*" : hop.ToUpperInvariant());
        }

        packet = new AprsPacket
        {
            // Callsigns are upper case on APRS-IS whatever the sender typed.
            Source = source.ToUpperInvariant(),
            Destination = path[0].ToUpperInvariant(),
            Digipeaters = digipeaters,
            Payload = payload,
        };

        return true;
    }

    /// <summary>
    /// The APRS fields of a received AX.25 frame. A connected-mode frame is not
    /// an APRS packet, and the caller is expected to have checked <c>IsUi</c>
    /// first; this makes no attempt to interpret its information field.
    /// </summary>
    public static AprsPacket FromAx25(Ax25Frame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);

        return new AprsPacket
        {
            Source = frame.Source.Callsign.ToString().ToUpperInvariant(),
            Destination = frame.Destination.Callsign.ToString().ToUpperInvariant(),

            // In a digipeater address the CRH bit is the H bit: it records that
            // the hop has already repeated the packet. That is the marker the
            // text form shows as a trailing '*', so it is restored here.
            Digipeaters = frame.Digipeaters
                .Select(digi => digi.CrhBit
                    ? digi.Callsign.ToString().ToUpperInvariant() + "*"
                    : digi.Callsign.ToString().ToUpperInvariant())
                .ToList(),

            Payload = Encoding.ASCII.GetString(frame.Info.ToArray()),
        };
    }

    /// <summary>
    /// The frame to transmit for this packet: a UI frame with no layer 3, which
    /// is what APRS uses.
    /// <para>
    /// The repeated marker is a record of what already happened on the air, not
    /// part of the address, so it is stripped before the frame is built.
    /// </para>
    /// </summary>
    public Ax25Frame ToAx25()
    {
        if (!Callsign.TryParse(Source, out Callsign source))
            throw new InvalidOperationException($"'{Source}' is not a callsign.");

        if (!Callsign.TryParse(Destination, out Callsign destination))
            throw new InvalidOperationException($"'{Destination}' is not a callsign.");

        var digipeaters = new List<Callsign>(Digipeaters.Count);

        foreach (string hop in Digipeaters)
        {
            string call = hop.EndsWith('*') ? hop[..^1] : hop;

            if (Callsign.TryParse(call, out Callsign parsed)) digipeaters.Add(parsed);
        }

        return Ax25Frame.Ui(
            destination,
            source,
            Encoding.ASCII.GetBytes(Payload),
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: digipeaters);
    }

    /// <summary>
    /// The line to send to APRS-IS, which is also the line a monitor shows.
    /// </summary>
    public string ToTnc2()
    {
        var header = new StringBuilder(Source.Length + Destination.Length + 8);

        header.Append(Source).Append('>').Append(Destination);

        foreach (string hop in Digipeaters) header.Append(',').Append(hop);

        return header.Append(':').Append(Payload).ToString();
    }

    /// <summary>
    /// A callsign as AX.25 allows it in an APRS path: letters and digits, an
    /// optional SSID from 0 to 15. Anything else would be silently rewritten by
    /// the radio, so it is refused instead.
    /// </summary>
    private static bool IsCallsign(string value)
    {
        if (value.Length is 0 or > 12) return false;

        int dash = value.IndexOf('-');

        string call = dash >= 0 ? value[..dash] : value;
        string ssid = dash >= 0 ? value[(dash + 1)..] : "";

        if (call.Length is 0 or > 6) return false;

        foreach (char c in call)
            if (!char.IsAsciiLetterOrDigit(c)) return false;

        if (dash < 0) return true;

        if (ssid.Length is 0 or > 2) return false;

        foreach (char c in ssid)
            if (!char.IsAsciiDigit(c)) return false;

        return int.Parse(ssid) <= 15;
    }
}
