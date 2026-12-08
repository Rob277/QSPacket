using System.Text;
using QSPacket.Core.Bbs;

namespace QSPacket.Core.Rms;

/// <summary>One write in a B2F session, and which way it went.</summary>
/// <param name="FromPeer">True when the station sent it, false when the gateway did.</param>
/// <param name="Data">The bytes exactly as they crossed the link.</param>
public sealed record TranscriptChunk(bool FromPeer, byte[] Data)
{
    /// <summary>The bytes as text, for a reader. Binary escapes are lost here; the file has them.</summary>
    public string Text => Encoding.ASCII.GetString(Data);
}

/// <summary>Mail a transcript needs in the mailbox before it can be replayed.</summary>
public sealed record TranscriptMail(
    string Mid, string From, string To, string Date, string Subject, string Body)
{
    /// <summary>The stored form, so a replay seeds the mailbox exactly as recorded.</summary>
    public BbsMessage ToMessage() => new()
    {
        Mid = Mid,
        From = From,
        To = [To],
        Subject = Subject,
        Body = Body,
        Date = Date,
    };
}

/// <summary>
/// A B2F session written down, in the form <c>RMS TEST</c> prints and the tests
/// replay.
/// <para>
/// One line is one write, in the direction it travelled: <c>&gt;</c> for the
/// station, <c>&lt;</c> for the gateway. Bytes that are not printable ASCII are
/// written as escapes (<c>\r</c>, <c>\\</c>, <c>\x01</c>), so a transcript is a
/// text file that still carries the session byte for byte - a B2F body is
/// compressed binary, and decoding it as text would lose the very bytes the
/// test is checking. A long write is continued on following lines with
/// <c>&gt;+</c> or <c>&lt;+</c>, which keeps every line readable on an 80-column
/// packet terminal.
/// </para>
/// <para>
/// Lines that are not part of the session - the heading, comments, or a
/// console's own chatter around a pasted transcript - are ignored when reading,
/// so the output of <c>RMS TEST</c> can be saved and replayed without editing.
/// </para>
/// </summary>
public sealed class RmsTranscript
{
    /// <summary>Characters per rendered line, before the direction prefix.</summary>
    public const int WrapAt = 72;

    private readonly List<TranscriptChunk> _chunks = [];

    /// <summary>Everything recorded, in the order it happened.</summary>
    public IReadOnlyList<TranscriptChunk> Chunks => _chunks;

    /// <summary>True when the gateway was the one that ended the session with FQ.</summary>
    /// <remarks>Matched across the whole gateway stream: a read can split one write.</remarks>
    public bool EndedWithFq => GatewayText.Contains("FQ\r", StringComparison.Ordinal);

    /// <summary>Everything the gateway sent, joined: what a replayed session must reproduce.</summary>
    public string GatewayText =>
        string.Concat(_chunks.Where(chunk => !chunk.FromPeer).Select(chunk => chunk.Text));

    /// <summary>Records bytes the station sent.</summary>
    public void FromPeer(ReadOnlySpan<byte> data) => Add(true, data);

    /// <summary>Records bytes the gateway sent.</summary>
    public void FromGateway(ReadOnlySpan<byte> data) => Add(false, data);

    private void Add(bool fromPeer, ReadOnlySpan<byte> data)
    {
        if (data.Length > 0) _chunks.Add(new TranscriptChunk(fromPeer, data.ToArray()));
    }

    /// <summary>Writes the session body, without a heading.</summary>
    internal void WriteTo(StringBuilder text)
    {
        foreach (var chunk in _chunks)
        {
            string prefix = chunk.FromPeer ? "> " : "< ";
            string continuation = chunk.FromPeer ? ">+ " : "<+ ";

            var lines = Wrap(chunk.Data, prefix, continuation);

            foreach (string line in lines) text.Append(line).Append('\n');
        }
    }

    /// <summary>
    /// Reads the session body from text, keeping each write whole again.
    /// </summary>
    /// <exception cref="FormatException">A line is malformed or not ASCII.</exception>
    internal static RmsTranscript Read(string text)
    {
        var transcript = new RmsTranscript();

        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd('\r');

            if (line.StartsWith('#') || line.Length == 0) continue;

            bool peer;
            bool continuation;
            string payload;

            if (line.StartsWith(">+ ", StringComparison.Ordinal))
            {
                peer = true;
                continuation = true;
                payload = line[3..];
            }
            else if (line.StartsWith("<+ ", StringComparison.Ordinal))
            {
                peer = false;
                continuation = true;
                payload = line[3..];
            }
            else if (line.StartsWith("> ", StringComparison.Ordinal))
            {
                peer = true;
                continuation = false;
                payload = line[2..];
            }
            else if (line.StartsWith("< ", StringComparison.Ordinal))
            {
                peer = false;
                continuation = false;
                payload = line[2..];
            }
            else
            {
                // Console prose around a pasted transcript, a blank separator,
                // or a heading this format does not use. Not part of a session.
                continue;
            }

            byte[] data = Unescape(payload, line);

            if (!continuation)
            {
                transcript.Add(peer, data);
                continue;
            }

            int last = transcript._chunks.FindLastIndex(chunk => chunk.FromPeer == peer);

            if (last < 0)
                throw new FormatException($"'{line}' continues a {Direction(peer)} write that is not there.");

            byte[] joined = [.. transcript._chunks[last].Data, .. data];
            transcript._chunks[last] = new TranscriptChunk(peer, joined);
        }

        return transcript;
    }

    private static string Direction(bool peer) => peer ? "station" : "gateway";

    private static List<string> Wrap(byte[] data, string prefix, string continuation)
    {
        var lines = new List<string>();
        var current = new StringBuilder();
        bool first = true;

        foreach (byte b in data)
        {
            string token = Escape(b);

            if (current.Length + token.Length > WrapAt && current.Length > 0)
            {
                lines.Add((first ? prefix : continuation) + current);
                current.Clear();
                first = false;
            }

            current.Append(token);
        }

        if (current.Length > 0 || first) lines.Add((first ? prefix : continuation) + current);

        return lines;
    }

    private static string Escape(byte value) => value switch
    {
        (byte)'\\' => "\\\\",
        (byte)'\r' => "\\r",
        (byte)'\n' => "\\n",
        (byte)'\t' => "\\t",
        >= 0x20 and <= 0x7E => ((char)value).ToString(),
        _ => $"\\x{value:X2}",
    };

    private static byte[] Unescape(string payload, string line)
    {
        var bytes = new List<byte>(payload.Length);

        for (int i = 0; i < payload.Length; i++)
        {
            char c = payload[i];

            if (c > 0x7E)
                throw new FormatException($"'{line}' is not ASCII; a transcript is escapes, not characters.");

            if (c != '\\')
            {
                bytes.Add((byte)c);
                continue;
            }

            if (++i >= payload.Length)
                throw new FormatException($"'{line}' ends in a lone backslash.");

            switch (payload[i])
            {
                case '\\':
                    bytes.Add((byte)'\\');
                    break;
                case 'r':
                    bytes.Add((byte)'\r');
                    break;
                case 'n':
                    bytes.Add((byte)'\n');
                    break;
                case 't':
                    bytes.Add((byte)'\t');
                    break;
                case 'x':
                    if (i + 2 >= payload.Length ||
                        !byte.TryParse(payload.AsSpan(i + 1, 2),
                            System.Globalization.NumberStyles.HexNumber, null, out byte value))
                        throw new FormatException($"'{line}' has a \\x escape without two hex digits.");

                    bytes.Add(value);
                    i += 2;
                    break;
                default:
                    throw new FormatException(
                        $"'{line}' has an unknown escape \\{payload[i]}; only \\\\, \\r, \\n, \\t and \\xNN exist.");
            }
        }

        return [.. bytes];
    }
}

/// <summary>
/// A transcript with the mailbox it was recorded against, which is everything a
/// test needs to replay it: who dialled, on which callsign, and which messages
/// were waiting.
/// </summary>
/// <param name="Name">What the session is, e.g. "empty check-in".</param>
/// <param name="Gateway">The gateway callsign the station dialled.</param>
/// <param name="Peer">The station that dialled.</param>
/// <param name="Mail">Messages held for <paramref name="Peer"/> before the session.</param>
/// <param name="Page">
/// What a person is shown, for a session where the station turned out not to
/// be a B2F client. Read from the configuration at run time, so it is part of
/// the recording rather than something the replayer can work out.
/// </param>
/// <param name="Transcript">The session itself.</param>
public sealed record RmsTranscriptFile(
    string Name,
    string Gateway,
    string Peer,
    IReadOnlyList<TranscriptMail> Mail,
    IReadOnlyList<string> Page,
    RmsTranscript Transcript)
{
    /// <summary>The file as it is stored: heading, fixture mail, then the session.</summary>
    public string Render()
    {
        var text = new StringBuilder();

        text.Append("# RMS B2F transcript\n");
        text.Append($"# name: {Name}\n");
        text.Append($"# gateway: {Gateway}\n");
        text.Append($"# peer: {Peer}\n");

        foreach (string line in Page) text.Append("# page: ").Append(line).Append('\n');

        foreach (var mail in Mail)
        {
            text.Append("# mail: ")
                .Append(mail.Mid).Append('|')
                .Append(mail.From).Append('|')
                .Append(mail.To).Append('|')
                .Append(mail.Date).Append('|')
                .Append(mail.Subject).Append('|')
                .Append(mail.Body).Append('\n');
        }

        Transcript.WriteTo(text);
        return text.ToString();
    }

    /// <summary>Reads a stored transcript file.</summary>
    /// <exception cref="FormatException">The heading or a session line is malformed.</exception>
    public static RmsTranscriptFile Parse(string text)
    {
        string name = "", gateway = "", peer = "";
        var mail = new List<TranscriptMail>();
        var page = new List<string>();

        foreach (string raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            string line = raw.TrimEnd('\r');

            if (!line.StartsWith('#')) continue;

            int colon = line.IndexOf(':');
            if (colon < 0) continue;

            string key = line[1..colon].Trim().ToLowerInvariant();
            string value = line[(colon + 1)..].TrimStart();

            switch (key)
            {
                case "name":
                    name = value;
                    break;
                case "gateway":
                    gateway = value.ToUpperInvariant();
                    break;
                case "peer":
                    peer = value.ToUpperInvariant();
                    break;
                case "page":
                    page.Add(value);
                    break;
                case "mail":
                    string[] fields = value.Split('|', 6);

                    if (fields.Length != 6)
                        throw new FormatException(
                            $"Mail line '{line}' needs MID|FROM|TO|DATE|SUBJECT|BODY.");

                    mail.Add(new TranscriptMail(
                        fields[0], fields[1], fields[2], fields[3], fields[4], fields[5]));
                    break;
            }
        }

        if (gateway.Length == 0 || peer.Length == 0)
            throw new FormatException("A transcript needs '# gateway:' and '# peer:' lines.");

        return new RmsTranscriptFile(
            name.Length > 0 ? name : Path.GetFileNameWithoutExtension(gateway),
            gateway, peer, mail, page, RmsTranscript.Read(text));
    }
}
