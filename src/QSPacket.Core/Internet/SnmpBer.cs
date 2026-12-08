using System.Text;

namespace QSPacket.Core.Internet;

/// <summary>
/// The BER tags an SNMP v1 exchange uses. Only these are recognised: the agent
/// answers counters, and anything else is refused rather than guessed at.
/// </summary>
public enum SnmpTag : byte
{
    Integer = 0x02,
    OctetString = 0x04,
    Null = 0x05,
    ObjectIdentifier = 0x06,
    Sequence = 0x30,
    Counter32 = 0x41,
    Gauge32 = 0x42,
    TimeTicks = 0x43,
    GetRequest = 0xA0,
    GetNextRequest = 0xA1,
    GetResponse = 0xA2,
    SetRequest = 0xA3,
}

/// <summary>One variable binding as it arrived: an OID and its raw value TLV.</summary>
public sealed record SnmpVarBind(int[] Oid, byte Type, byte[] Value);

/// <summary>
/// A decoded SNMP v1 request.
/// <para>
/// The version is kept so a refusal can be well formed, and the PDU type is
/// kept as it arrived (a SET, for instance) so the agent can answer "genErr"
/// instead of dropping a message a manager is waiting on.
/// </para>
/// </summary>
public sealed record SnmpRequest(
    int Version,
    string Community,
    byte PduType,
    int RequestId,
    IReadOnlyList<SnmpVarBind> VarBinds);

/// <summary>
/// A BER encoder for the small subset SNMP uses.
/// <para>
/// Sequences are written inside-out because BER puts the length before the
/// content: <see cref="BeginSequence"/> opens a frame, and
/// <see cref="EndSequence"/> wraps what was written into it. That keeps the
/// request and response builders readable, which matters more here than the
/// few bytes a hand-optimised encoder would save.
/// </para>
/// </summary>
public sealed class SnmpWriter
{
    /// <summary>Longest datagram this codec will build or accept.</summary>
    public const int MaxDatagram = 2048;

    private readonly MemoryStream _root = new();
    private readonly Stack<MemoryStream> _open = new();

    private MemoryStream Current => _open.Count > 0 ? _open.Peek() : _root;

    /// <summary>Opens a constructed sequence; every write until the matching end goes inside.</summary>
    public void BeginSequence() => BeginFrame();

    /// <summary>Closes the innermost sequence.</summary>
    public void EndSequence() => EndFrame((byte)SnmpTag.Sequence);

    /// <summary>
    /// Opens any constructed value. The response PDU is a 0xA2 frame rather
    /// than a sequence, so the tag is supplied when the frame is closed.
    /// </summary>
    public void BeginFrame() => _open.Push(new MemoryStream());

    /// <summary>Closes the innermost frame under the tag the caller chooses.</summary>
    public void EndFrame(byte tag)
    {
        if (_open.Count == 0)
            throw new InvalidOperationException("No frame is open.");

        byte[] body = _open.Pop().ToArray();
        WriteTlv(tag, body);
    }

    public void WriteInteger(long value) => WriteTlv((byte)SnmpTag.Integer, EncodeInteger(value));

    public void WriteOctetString(string value) =>
        WriteTlv((byte)SnmpTag.OctetString, Encoding.ASCII.GetBytes(value ?? ""));

    public void WriteNull() => WriteTlv((byte)SnmpTag.Null, []);

    public void WriteOid(IReadOnlyList<int> oid) =>
        WriteTlv((byte)SnmpTag.ObjectIdentifier, EncodeOid(oid));

    public void WriteTimeTicks(uint value) => WriteTlv((byte)SnmpTag.TimeTicks, EncodeUnsigned(value));

    public void WriteCounter32(uint value) => WriteTlv((byte)SnmpTag.Counter32, EncodeUnsigned(value));

    /// <summary>Writes a value whose type and bytes were chosen elsewhere.</summary>
    public void WriteRaw(byte tag, ReadOnlySpan<byte> body) => WriteTlv(tag, body);

    /// <summary>The finished message. Throws if a sequence was left open, which is a bug here.</summary>
    public byte[] ToArray()
    {
        if (_open.Count > 0)
            throw new InvalidOperationException("A sequence was left open.");

        return _root.ToArray();
    }

    private void WriteTlv(byte tag, ReadOnlySpan<byte> body)
    {
        var stream = Current;
        stream.WriteByte(tag);
        WriteLength(stream, body.Length);
        stream.Write(body);
    }

    private static void WriteLength(Stream stream, int length)
    {
        if (length < 0x80)
        {
            stream.WriteByte((byte)length);
            return;
        }

        Span<byte> bytes = stackalloc byte[4];
        int count = 0;

        for (int value = length; value > 0; value >>= 8)
            bytes[count++] = (byte)(value & 0xFF);

        stream.WriteByte((byte)(0x80 | count));

        for (int i = count - 1; i >= 0; i--)
            stream.WriteByte(bytes[i]);
    }

    /// <summary>
    /// The shortest two's-complement form. SNMP values are small, but a request
    /// id is a full int and must round-trip, sign and all.
    /// </summary>
    private static byte[] EncodeInteger(long value)
    {
        Span<byte> raw = stackalloc byte[8];
        for (int i = 7; i >= 0; i--)
        {
            raw[i] = (byte)(value & 0xFF);
            value >>= 8;
        }

        int start = 0;
        while (start < 7)
        {
            if (raw[start] == 0x00 && (raw[start + 1] & 0x80) == 0) start++;
            else if (raw[start] == 0xFF && (raw[start + 1] & 0x80) != 0) start++;
            else break;
        }

        return raw[start..].ToArray();
    }

    /// <summary>An unsigned value, with a leading zero only when the top bit is set.</summary>
    private static byte[] EncodeUnsigned(uint value)
    {
        Span<byte> raw = stackalloc byte[4];
        for (int i = 3; i >= 0; i--)
        {
            raw[i] = (byte)(value & 0xFF);
            value >>= 8;
        }

        int start = 0;
        while (start < 3 && raw[start] == 0x00) start++;

        return (raw[start] & 0x80) != 0
            ? [0x00, .. raw[start..]]
            : raw[start..].ToArray();
    }

    /// <summary>
    /// The OBJECT IDENTIFIER encoding: the first two arcs share a byte, and
    /// every arc after that is base-128 with the continuation bit set.
    /// </summary>
    private static byte[] EncodeOid(IReadOnlyList<int> oid)
    {
        if (oid.Count < 2)
            throw new ArgumentException("An object identifier needs at least two arcs.", nameof(oid));

        var bytes = new List<byte>(oid.Count + 2) { (byte)(oid[0] * 40 + oid[1]) };

        for (int i = 2; i < oid.Count; i++)
        {
            int arc = oid[i];

            if (arc < 0)
                throw new ArgumentException("Object identifier arcs cannot be negative.", nameof(oid));

            var chunk = new Stack<byte>();
            chunk.Push((byte)(arc & 0x7F));

            while ((arc >>= 7) > 0)
                chunk.Push((byte)((arc & 0x7F) | 0x80));

            bytes.AddRange(chunk);
        }

        return [.. bytes];
    }
}

/// <summary>
/// The BER decoder for SNMP v1 requests.
/// <para>
/// Every read is bounds-checked and every failure is a <c>false</c> return, not
/// an exception: this parses datagrams from the network, and a malformed one
/// must cost a log line, never the agent.
/// </para>
/// </summary>
public static class SnmpReader
{
    /// <summary>Bindings accepted in one request. More than this is not a counter poll.</summary>
    public const int MaxVarBinds = 32;

    /// <summary>
    /// Decodes a request. False means the datagram was not a well-formed SNMP
    /// v1 message and should be dropped rather than answered.
    /// </summary>
    public static bool TryDecode(ReadOnlySpan<byte> datagram, out SnmpRequest? request)
    {
        request = null;

        if (datagram.Length is 0 or > SnmpWriter.MaxDatagram) return false;

        if (!TryReadTlv(ref datagram, out byte tag, out var message) ||
            tag != (byte)SnmpTag.Sequence)
            return false;

        if (!TryReadTlv(ref message, out tag, out var versionBody) ||
            tag != (byte)SnmpTag.Integer ||
            !TryReadInteger(versionBody, out long version) ||
            version != 0)
            return false;

        if (!TryReadTlv(ref message, out tag, out var communityBody) ||
            tag != (byte)SnmpTag.OctetString)
            return false;

        string community = Encoding.ASCII.GetString(communityBody);

        if (!TryReadTlv(ref message, out tag, out var pduBody) || tag is < 0xA0 or > 0xA4)
            return false;

        byte pduType = tag;

        if (!TryReadTlv(ref pduBody, out tag, out var idBody) ||
            tag != (byte)SnmpTag.Integer ||
            !TryReadInteger(idBody, out long requestId))
            return false;

        if (!TryReadTlv(ref pduBody, out tag, out var statusBody) ||
            tag != (byte)SnmpTag.Integer ||
            !TryReadInteger(statusBody, out _))
            return false;

        if (!TryReadTlv(ref pduBody, out tag, out var indexBody) ||
            tag != (byte)SnmpTag.Integer ||
            !TryReadInteger(indexBody, out _))
            return false;

        if (!TryReadTlv(ref pduBody, out tag, out var listBody) ||
            tag != (byte)SnmpTag.Sequence)
            return false;

        var bindings = new List<SnmpVarBind>();

        while (listBody.Length > 0)
        {
            if (bindings.Count >= MaxVarBinds) return false;

            if (!TryReadTlv(ref listBody, out tag, out var one) ||
                tag != (byte)SnmpTag.Sequence)
                return false;

            if (!TryReadTlv(ref one, out tag, out var oidBody) ||
                tag != (byte)SnmpTag.ObjectIdentifier ||
                !TryReadOid(oidBody, out int[] oid))
                return false;

            if (!TryReadTlv(ref one, out tag, out var valueBody))
                return false;

            bindings.Add(new SnmpVarBind(oid, tag, valueBody.ToArray()));
        }

        request = new SnmpRequest(
            (int)version, community, pduType, (int)requestId, bindings);

        return true;
    }

    /// <summary>
    /// Reads one tag-length-value and leaves <paramref name="data"/> on what follows.
    /// Definite lengths only: SNMP never sends an indefinite one.
    /// </summary>
    public static bool TryReadTlv(
        ref ReadOnlySpan<byte> data, out byte tag, out ReadOnlySpan<byte> content)
    {
        tag = 0;
        content = default;

        if (data.Length < 2) return false;

        tag = data[0];
        int offset = 1;
        byte first = data[offset++];

        int length;

        if ((first & 0x80) == 0)
        {
            length = first;
        }
        else
        {
            int count = first & 0x7F;

            // Five length bytes would describe more than any datagram we accept.
            if (count is 0 or > 4) return false;
            if (data.Length < offset + count) return false;

            length = 0;

            for (int i = 0; i < count; i++)
                length = (length << 8) | data[offset++];
        }

        if (length < 0 || data.Length < offset + length) return false;

        content = data.Slice(offset, length);
        data = data[(offset + length)..];

        return true;
    }

    /// <summary>A signed integer of one to eight bytes, sign-extended.</summary>
    public static bool TryReadInteger(ReadOnlySpan<byte> content, out long value)
    {
        value = 0;

        if (content.Length is 0 or > 8) return false;

        value = (content[0] & 0x80) != 0 ? -1 : 0;

        foreach (byte b in content)
            value = (value << 8) | b;

        return true;
    }

    /// <summary>
    /// An OBJECT IDENTIFIER, base-128 arcs, with the first byte carrying the
    /// first two arcs.
    /// </summary>
    public static bool TryReadOid(ReadOnlySpan<byte> content, out int[] oid)
    {
        oid = [];
        if (content.Length == 0) return false;

        var arcs = new List<int>(content.Length);
        int first = content[0];

        if (first < 40) arcs.Add(0);
        else if (first < 80) arcs.Add(1);
        else arcs.Add(2);

        arcs.Add(first - (arcs[0] * 40));

        int value = 0;
        int shift = 0;
        bool inArc = false;

        for (int i = 1; i < content.Length; i++)
        {
            byte b = content[i];

            // Five continuation bytes would shift past an int; refuse rather
            // than wrap into a plausible-looking but wrong OID.
            if (shift > 28) return false;

            value = (value << 7) | (b & 0x7F);
            shift += 7;
            inArc = (b & 0x80) != 0;

            if (!inArc)
            {
                arcs.Add(value);
                value = 0;
                shift = 0;
            }
        }

        if (inArc) return false;

        oid = [.. arcs];
        return true;
    }
}
