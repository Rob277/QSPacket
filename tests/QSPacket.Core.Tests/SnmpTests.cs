using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The SNMP agent, driven over a real loopback socket with BER bytes this test
/// builds itself. Building the request and parsing the reply here means a bug
/// in the agent's own codec cannot make both sides agree on something wrong.
/// </summary>
public sealed class SnmpTests : IAsyncLifetime
{
    private static readonly int[] SysDescr = [1, 3, 6, 1, 2, 1, 1, 1, 0];
    private static readonly int[] SysUpTime = [1, 3, 6, 1, 2, 1, 1, 3, 0];
    private static readonly int[] IfNumber = [1, 3, 6, 1, 2, 1, 2, 1, 0];

    private SnmpAgent? _agent;
    private IPEndPoint _endpoint = null!;

    public Task InitializeAsync()
    {
        _agent = new SnmpAgent(Snapshot, IPAddress.Loopback, port: 0, community: "qstest");
        _agent.Start();
        _endpoint = new IPEndPoint(IPAddress.Loopback, _agent.Port);

        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        if (_agent is not null) await _agent.DisposeAsync();
    }

    /// <summary>
    /// The table every test answers from: two ports, one up with traffic and
    /// one down, so ifOperStatus and both octet counters are exercised.
    /// </summary>
    private static SnmpSnapshot Snapshot() => new(
        NodeCall: "GB7TST-7",
        Alias: "TSTNODE",
        Description: "QSPacket test node",
        Contact: "sysop@example.net",
        Location: "IO91WM",
        Uptime: TimeSpan.FromSeconds(1234.56),
        Ports:
        [
            new SnmpPort(1, "2m", Up: true, OctetsIn: 1200, OctetsOut: 800),
            new SnmpPort(2, "70cm", Up: false, OctetsIn: 5, OctetsOut: 7),
        ]);

    [Fact]
    public async Task Get_SysDescr_ReturnsTheSnapshotText()
    {
        var reply = Decode(await Exchange(BuildRequest(0xA0, 7, "qstest", SysDescr)));

        Assert.Equal(0xA2, reply.Pdu);
        Assert.Equal(7, reply.RequestId);
        Assert.Equal(0, reply.ErrorStatus);

        var binding = Assert.Single(reply.Bindings);
        Assert.Equal(SysDescr, binding.Oid);
        Assert.Equal(0x04, binding.Tag);
        Assert.Equal("QSPacket test node", Encoding.ASCII.GetString(binding.Value));
    }

    [Fact]
    public async Task Get_SysUpTime_IsHundredthsOfASecond()
    {
        var reply = Decode(await Exchange(BuildRequest(0xA0, 8, "qstest", SysUpTime)));

        var binding = Assert.Single(reply.Bindings);

        Assert.Equal(0x43, binding.Tag);
        Assert.Equal(123456, ReadInteger(binding.Value));
    }

    [Fact]
    public async Task Get_IfNumber_CountsThePorts()
    {
        var reply = Decode(await Exchange(BuildRequest(0xA0, 9, "qstest", IfNumber)));

        var binding = Assert.Single(reply.Bindings);

        Assert.Equal(0x02, binding.Tag);
        Assert.Equal(2, ReadInteger(binding.Value));
    }

    [Fact]
    public async Task Get_A_PortStatus_IsUpOrDown()
    {
        var reply = Decode(await Exchange(
            BuildRequest(0xA0, 10, "qstest", [1, 3, 6, 1, 2, 1, 2, 2, 1, 8, 2])));

        var binding = Assert.Single(reply.Bindings);

        // 2 is "down" in IF-MIB's ifOperStatus.
        Assert.Equal(2, ReadInteger(binding.Value));
    }

    [Fact]
    public async Task Get_AMissingObject_IsNoSuchName()
    {
        var reply = Decode(await Exchange(
            BuildRequest(0xA0, 11, "qstest", [1, 3, 6, 1, 2, 1, 99, 0])));

        Assert.Equal(2, reply.ErrorStatus);
        Assert.Equal(1, reply.ErrorIndex);

        var binding = Assert.Single(reply.Bindings);
        Assert.Equal(0x05, binding.Tag);
    }

    /// <summary>
    /// GETNEXT is what a manager walks with. The walk must cover the whole
    /// table in numeric arc order and then end, or a monitor either loops
    /// forever or silently misses objects.
    /// </summary>
    [Fact]
    public async Task GetNext_WalksTheTableInOrder_AndEnds()
    {
        var seen = new List<int[]>();
        int[] current = [1, 3, 6, 1, 2, 1, 1];
        int requestId = 100;

        for (int guard = 0; guard < 64; guard++)
        {
            var reply = Decode(await Exchange(BuildRequest(0xA1, requestId++, "qstest", current)));

            if (reply.ErrorStatus == 2) break;

            Assert.Equal(0, reply.ErrorStatus);

            var binding = Assert.Single(reply.Bindings);
            seen.Add(binding.Oid);
            current = binding.Oid;
        }

        Assert.Equal(16, seen.Count);

        for (int i = 1; i < seen.Count; i++)
            Assert.True(CompareOid(seen[i - 1], seen[i]) < 0,
                $"{OidText(seen[i - 1])} did not sort before {OidText(seen[i])}");

        Assert.Equal([1, 3, 6, 1, 2, 1, 2, 2, 1, 16, 2], seen[^1]);
    }

    [Fact]
    public async Task GetNext_PastTheLastObject_IsNoSuchName()
    {
        var reply = Decode(await Exchange(
            BuildRequest(0xA1, 12, "qstest", [1, 3, 6, 1, 2, 1, 2, 2, 1, 16, 2])));

        Assert.Equal(2, reply.ErrorStatus);
        Assert.Equal(1, reply.ErrorIndex);
    }

    [Fact]
    public async Task GetNext_FromACounterInTheMiddle_FindsTheNextIndex()
    {
        // 1.3.6.1.2.1.2.2.1.10.1 is ifInOctets for port 1; the next object must
        // be port 2's, not port 1's ifInOctets for a different index.
        var reply = Decode(await Exchange(
            BuildRequest(0xA1, 13, "qstest", [1, 3, 6, 1, 2, 1, 2, 2, 1, 10, 1])));

        Assert.Equal([1, 3, 6, 1, 2, 1, 2, 2, 1, 10, 2], Assert.Single(reply.Bindings).Oid);
    }

    /// <summary>A SET is understood and refused, not applied and not dropped.</summary>
    [Fact]
    public async Task A_SetRequest_IsRefusedWithGenErr()
    {
        var reply = Decode(await Exchange(BuildRequest(0xA3, 14, "qstest", SysDescr)));

        Assert.Equal(0xA2, reply.Pdu);
        Assert.Equal(5, reply.ErrorStatus);
    }

    /// <summary>
    /// The community string is the only thing keeping the counters private.
    /// A wrong one gets no reply at all: answering, even with an error, would
    /// confirm an agent is listening and invite a second guess.
    /// </summary>
    [Fact]
    public async Task AWrongCommunity_GetsNoReply()
    {
        byte[]? reply = await TryExchange(BuildRequest(0xA0, 15, "private", SysDescr));

        Assert.Null(reply);

        // The agent is still serving the right community afterwards.
        var served = Decode(await Exchange(BuildRequest(0xA0, 16, "qstest", SysDescr)));
        Assert.Equal(0, served.ErrorStatus);
    }

    [Fact]
    public async Task AMalformedDatagram_DoesNotStopTheAgent()
    {
        using (var client = new UdpClient())
        {
            byte[] truncated = [0x30, 0x7F, 0x02, 0x01];
            byte[] empty = new byte[200];

            await client.SendAsync(truncated, truncated.Length, _endpoint);
            await client.SendAsync(empty, empty.Length, _endpoint);
        }

        await Task.Delay(100);

        var reply = Decode(await Exchange(BuildRequest(0xA0, 17, "qstest", SysDescr)));
        Assert.Equal(0, reply.ErrorStatus);
        Assert.True(_agent!.IsRunning);
    }

    // ------------------------------------------------------------------ socket

    private async Task<byte[]> Exchange(byte[] request)
    {
        byte[]? reply = await TryExchange(request);

        Assert.NotNull(reply);
        return reply!;
    }

    private async Task<byte[]?> TryExchange(byte[] request, int timeoutMs = 2000)
    {
        using var client = new UdpClient(AddressFamily.InterNetwork);

        await client.SendAsync(request, _endpoint);

        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(timeoutMs));

        try
        {
            var received = await client.ReceiveAsync(timeout.Token);
            return received.Buffer;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
    }

    // ------------------------------------------------- request bytes, verbatim

    private static byte[] BuildRequest(byte pdu, int requestId, string community, int[] oid)
    {
        var binds = new List<byte>();
        binds.AddRange(Tlv(0x30, [.. Oid(oid), .. Tlv(0x05)]));

        var pduBody = new List<byte>();
        pduBody.AddRange(Int(requestId));
        pduBody.AddRange(Int(0));
        pduBody.AddRange(Int(0));
        pduBody.AddRange(Tlv(0x30, [.. binds]));

        var message = new List<byte>();
        message.AddRange(Int(0));
        message.AddRange(Tlv(0x04, Encoding.ASCII.GetBytes(community)));
        message.AddRange(Tlv(pdu, [.. pduBody]));

        return Tlv(0x30, [.. message]);
    }

    private static byte[] Tlv(byte tag, params byte[] body)
    {
        var bytes = new List<byte> { tag };

        if (body.Length < 0x80)
        {
            bytes.Add((byte)body.Length);
        }
        else
        {
            bytes.Add(0x81);
            bytes.Add((byte)body.Length);
        }

        bytes.AddRange(body);
        return [.. bytes];
    }

    private static byte[] Int(long value)
    {
        var raw = new List<byte>();

        for (int i = 7; i >= 0; i--) raw.Add((byte)((value >> (8 * i)) & 0xFF));

        int start = 0;

        while (start < 7 &&
               ((raw[start] == 0x00 && (raw[start + 1] & 0x80) == 0) ||
                (raw[start] == 0xFF && (raw[start + 1] & 0x80) != 0)))
            start++;

        return Tlv(0x02, [.. raw.Skip(start)]);
    }

    private static byte[] Oid(int[] arcs)
    {
        var body = new List<byte> { (byte)(arcs[0] * 40 + arcs[1]) };

        for (int i = 2; i < arcs.Length; i++)
        {
            int arc = arcs[i];
            var chunk = new Stack<byte>();
            chunk.Push((byte)(arc & 0x7F));

            while ((arc >>= 7) > 0) chunk.Push((byte)((arc & 0x7F) | 0x80));

            body.AddRange(chunk);
        }

        return Tlv(0x06, [.. body]);
    }

    // -------------------------------------------------------- reply, verbatim

    private sealed record Binding(int[] Oid, byte Tag, byte[] Value);

    private sealed record Reply(
        byte Pdu, int RequestId, int ErrorStatus, int ErrorIndex, IReadOnlyList<Binding> Bindings);

    private static Reply Decode(byte[] datagram)
    {
        int offset = 0;

        var message = ReadTlv(datagram, ref offset);
        Assert.Equal(0x30, message.Tag);

        int inner = 0;
        var version = ReadTlv(message.Body, ref inner);
        Assert.Equal(0, ReadInteger(version.Body));

        var community = ReadTlv(message.Body, ref inner);
        Assert.Equal("qstest", Encoding.ASCII.GetString(community.Body));

        var pdu = ReadTlv(message.Body, ref inner);

        int pduOffset = 0;
        var id = ReadTlv(pdu.Body, ref pduOffset);
        var status = ReadTlv(pdu.Body, ref pduOffset);
        var index = ReadTlv(pdu.Body, ref pduOffset);
        var list = ReadTlv(pdu.Body, ref pduOffset);

        var bindings = new List<Binding>();
        int listOffset = 0;

        while (listOffset < list.Body.Length)
        {
            var one = ReadTlv(list.Body, ref listOffset);
            int oneOffset = 0;

            var oid = ReadTlv(one.Body, ref oneOffset);
            var value = ReadTlv(one.Body, ref oneOffset);

            bindings.Add(new Binding(ReadOid(oid.Body), value.Tag, value.Body));
        }

        return new Reply(
            pdu.Tag, (int)ReadInteger(id.Body), (int)ReadInteger(status.Body),
            (int)ReadInteger(index.Body), bindings);
    }

    private static (byte Tag, byte[] Body) ReadTlv(byte[] data, ref int offset)
    {
        byte tag = data[offset++];
        int length = data[offset++];

        if ((length & 0x80) != 0)
        {
            int count = length & 0x7F;
            length = 0;

            for (int i = 0; i < count; i++) length = (length << 8) | data[offset++];
        }

        byte[] body = data[offset..(offset + length)];
        offset += length;

        return (tag, body);
    }

    private static long ReadInteger(byte[] body)
    {
        long value = (body[0] & 0x80) != 0 ? -1 : 0;

        foreach (byte b in body) value = (value << 8) | b;

        return value;
    }

    private static int[] ReadOid(byte[] body)
    {
        var arcs = new List<int>();
        int first = body[0];

        arcs.Add(first < 40 ? 0 : first < 80 ? 1 : 2);
        arcs.Add(first - (arcs[0] * 40));

        int value = 0;

        for (int i = 1; i < body.Length; i++)
        {
            value = (value << 7) | (body[i] & 0x7F);

            if ((body[i] & 0x80) == 0)
            {
                arcs.Add(value);
                value = 0;
            }
        }

        return [.. arcs];
    }

    private static int CompareOid(int[] left, int[] right)
    {
        int shared = Math.Min(left.Length, right.Length);

        for (int i = 0; i < shared; i++)
            if (left[i] != right[i]) return left[i] < right[i] ? -1 : 1;

        return left.Length.CompareTo(right.Length);
    }

    private static string OidText(int[] oid) => string.Join('.', oid);
}
