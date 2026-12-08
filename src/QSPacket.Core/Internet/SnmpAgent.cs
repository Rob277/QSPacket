using System.Net;
using System.Net.Sockets;

namespace QSPacket.Core.Internet;

/// <summary>
/// A read-only SNMP v1 agent for monitoring counters.
/// <para>
/// It answers GET and GETNEXT from the table in <see cref="SnmpMib"/> and
/// nothing else: no SET is ever applied, so a monitoring system cannot change
/// the node. Anything that is not a GET or GETNEXT is answered with genErr
/// rather than dropped, because a manager waiting for a reply should be told
/// the request was understood and refused, not left to time out.
/// </para>
/// <para>
/// The community string is the only credential, so it is compared exactly and
/// a wrong one is logged without naming the expected value: a refusal must not
/// teach a prober the answer. Binding is the caller's decision; loopback is the
/// sensible default for a node whose sysop has not asked for remote monitoring.
/// </para>
/// </summary>
public sealed class SnmpAgent : IAsyncDisposable
{
    /// <summary>The standard SNMP port. Binding it may need privilege on some systems.</summary>
    public const int DefaultPort = 161;

    /// <summary>The community SNMP uses when nobody has chosen one.</summary>
    public const string DefaultCommunity = "public";

    private readonly Func<SnmpSnapshot> _snapshot;
    private readonly IPAddress _bind;
    private readonly int _requestedPort;
    private readonly string _community;
    private readonly Action<string>? _log;
    private readonly CancellationTokenSource _cts = new();

    private UdpClient? _client;
    private Task? _loop;
    private long _served;
    private bool _stopped;

    /// <param name="snapshot">Builds the current table. Called per request, so counters stay live.</param>
    /// <param name="bind">Address to listen on; loopback keeps the agent on this machine.</param>
    /// <param name="port">UDP port, or 0 for an ephemeral one (tests).</param>
    /// <param name="community">The community string a manager must send.</param>
    /// <param name="log">Where refusals and faults are reported to the sysop.</param>
    public SnmpAgent(
        Func<SnmpSnapshot> snapshot,
        IPAddress bind,
        int port = DefaultPort,
        string community = DefaultCommunity,
        Action<string>? log = null)
    {
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _bind = bind ?? throw new ArgumentNullException(nameof(bind));

        _requestedPort = port is >= 0 and <= 65535
            ? port
            : throw new ArgumentOutOfRangeException(nameof(port));

        _community = community ?? throw new ArgumentNullException(nameof(community));
        _log = log;
    }

    /// <summary>The port actually bound, which is how a test learns port 0's choice.</summary>
    public int Port { get; private set; }

    /// <summary>True from <see cref="Start"/> until the loop finishes.</summary>
    public bool IsRunning => _loop is { IsCompleted: false };

    /// <summary>Requests answered since the agent started.</summary>
    public long RequestsServed => Interlocked.Read(ref _served);

    /// <summary>Starts the UDP loop. Returns once the socket is bound.</summary>
    public void Start()
    {
        if (_loop is not null)
            throw new InvalidOperationException("The agent is already started.");

        if (_community.Length == 0)
            throw new InvalidOperationException("An SNMP agent needs a community string.");

        // The socket is bound here, not inside the loop, so a busy port is a
        // start-time error the sysop sees rather than a silent failure.
        _client = new UdpClient(new IPEndPoint(_bind, _requestedPort));
        Port = ((IPEndPoint)_client.Client.LocalEndPoint!).Port;

        _log?.Invoke($"SNMP agent listening on {_bind}:{Port} (read-only, SNMP v1)");

        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult received;

            try
            {
                received = await _client!.ReceiveAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException ex)
            {
                // A single bad datagram (an ICMP error reflected back, say) is
                // not a reason to stop answering everybody else.
                _log?.Invoke($"SNMP agent could not receive: {ex.Message}");
                continue;
            }

            try
            {
                await HandleAsync(received, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is SocketException or ObjectDisposedException)
            {
                _log?.Invoke($"SNMP reply to {received.RemoteEndPoint} failed: {ex.Message}");
            }
        }
    }

    private async Task HandleAsync(UdpReceiveResult received, CancellationToken cancellationToken)
    {
        string remote = received.RemoteEndPoint.ToString();

        if (!SnmpReader.TryDecode(received.Buffer, out var request) || request is null)
        {
            _log?.Invoke($"SNMP datagram from {remote} discarded: not a well-formed v1 request.");
            return;
        }

        if (!string.Equals(request.Community, _community, StringComparison.Ordinal))
        {
            _log?.Invoke($"SNMP request from {remote} refused: community not accepted.");
            return;
        }

        byte[] response = Answer(request);
        await _client!.SendAsync(response, received.RemoteEndPoint, cancellationToken)
            .ConfigureAwait(false);

        Interlocked.Increment(ref _served);
    }

    /// <summary>
    /// Builds the reply. A GET or GETNEXT that names something absent gets
    /// noSuchName and the request's own bindings echoed with null values, which
    /// is what RFC 1157 asks for and what managers compare against.
    /// </summary>
    private byte[] Answer(SnmpRequest request)
    {
        if (request.PduType is not (byte)SnmpTag.GetRequest and not (byte)SnmpTag.GetNextRequest)
        {
            return Encode(request, ErrorStatus.GenErr, 0, Echo(request));
        }

        var table = SnmpMib.Build(_snapshot());
        bool next = request.PduType == (byte)SnmpTag.GetNextRequest;
        var replies = new List<(int[] Oid, SnmpValue? Value)>(request.VarBinds.Count);

        for (int i = 0; i < request.VarBinds.Count; i++)
        {
            var wanted = request.VarBinds[i];
            var found = next
                ? SnmpMib.Next(table, wanted.Oid)
                : SnmpMib.Get(table, wanted.Oid);

            if (found is null)
                return Encode(request, ErrorStatus.NoSuchName, i + 1, Echo(request));

            replies.Add((found.Oid, found.Value));
        }

        byte[] response = Encode(request, ErrorStatus.NoError, 0, replies);

        // A manager that asked for more than fits in a datagram is told so,
        // rather than sent something truncated it cannot decode.
        return response.Length <= SnmpWriter.MaxDatagram
            ? response
            : Encode(request, ErrorStatus.TooBig, 0, Echo(request));
    }

    /// <summary>
    /// The request's own bindings with null values, which RFC 1157 asks for
    /// when the answer is an error: a manager matches the reply to its request
    /// by OID, and an empty list would not line up with it.
    /// </summary>
    private static List<(int[] Oid, SnmpValue? Value)> Echo(SnmpRequest request)
    {
        var echoed = new List<(int[] Oid, SnmpValue? Value)>(request.VarBinds.Count);

        foreach (var binding in request.VarBinds)
            echoed.Add((binding.Oid, null));

        return echoed;
    }

    private static byte[] Encode(
        SnmpRequest request,
        int errorStatus,
        int errorIndex,
        IReadOnlyList<(int[] Oid, SnmpValue? Value)> bindings)
    {
        var writer = new SnmpWriter();

        writer.BeginSequence();
        writer.WriteInteger(0);
        writer.WriteOctetString(request.Community);

        writer.BeginFrame();
        writer.WriteInteger(request.RequestId);
        writer.WriteInteger(errorStatus);
        writer.WriteInteger(errorIndex);

        writer.BeginSequence();

        foreach (var (oid, value) in bindings)
        {
            writer.BeginSequence();
            writer.WriteOid(oid);

            if (value is null)
            {
                writer.WriteNull();
            }
            else
            {
                switch (value.Kind)
                {
                    case SnmpValueKind.Integer:
                        writer.WriteInteger(value.Number);
                        break;
                    case SnmpValueKind.TimeTicks:
                        writer.WriteTimeTicks((uint)Math.Clamp(value.Number, 0, uint.MaxValue));
                        break;
                    case SnmpValueKind.Counter32:
                        // Counter32 wraps by definition, so the low 32 bits are
                        // the correct value rather than a clamped one.
                        writer.WriteCounter32(unchecked((uint)value.Number));
                        break;
                    default:
                        writer.WriteOctetString(value.Text);
                        break;
                }
            }

            writer.EndSequence();
        }

        writer.EndSequence();
        writer.EndFrame((byte)SnmpTag.GetResponse);
        writer.EndSequence();

        return writer.ToArray();
    }

    /// <summary>SNMP v1 error-status values this agent can send.</summary>
    public static class ErrorStatus
    {
        public const int NoError = 0;
        public const int TooBig = 1;
        public const int NoSuchName = 2;
        public const int GenErr = 5;
    }

    /// <summary>Stops answering and waits for the loop to finish.</summary>
    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;

        try { await _cts.CancelAsync().ConfigureAwait(false); }
        catch (ObjectDisposedException) { }

        try { _client?.Dispose(); }
        catch (Exception) { /* already closed */ }

        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        _client = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }
}
