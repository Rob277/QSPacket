using System.Net;
using System.Net.Sockets;
using System.Text;

namespace QSPacket.Core.Internet;

/// <summary>
/// Publishes this node to the packet network map the way LinBPQ does.
/// <para>
/// The map is not an HTTP service, which is easy to assume and wrong. John
/// Wiseman's LinBPQ sends the report as a raw AX.25 UI frame inside a UDP
/// datagram: <c>CommonCode.c</c> opens a UDP socket to
/// <c>update.g8bpq.net:81</c> (<c>OpenReportingSockets</c>), and
/// <c>SendLocation</c> builds an AX.25 frame addressed from the node call to
/// <c>DUMMY-1</c> whose information field is
/// <c>"&lt;locator&gt; &lt;platform&gt;&lt;version&gt;&lt;br&gt;&lt;comment&gt;"</c>.
/// That frame's bytes, with a 16-bit FCS appended, are the datagram.
/// </para>
/// <para>
/// The details below are copied from that source rather than invented: the
/// destination call, the control and PID bytes, the version letter in front of
/// the version string, the 256-character cap on the information field, and the
/// complement-then-little-endian FCS order in <c>SendReportMsg</c>. A report
/// that does not match gets dropped by the map, and a node that says it is on
/// the map when it is not is worse than one that stays quiet.
/// </para>
/// <para>
/// Reporting only happens when the sysop has given the node a locator: LinBPQ
/// enables the report socket only when <c>LOCATOR</c> is set
/// (<c>if (LOCATOR[0])</c> in <c>OpenReportingSockets</c>). The first report
/// waits two minutes, which gives rig control time to start, and later reports
/// follow every fifteen minutes (<c>REPORTINTERVAL</c> in <c>LinBPQ.c</c>).
/// </para>
/// </summary>
public sealed class NodeMapReporter : IAsyncDisposable
{
    /// <summary>How often LinBPQ reports after the first one: fifteen minutes.</summary>
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromMinutes(15);

    /// <summary>
    /// The delay before the first report. LinBPQ starts its report timer at
    /// 1200 ticks, two minutes, so a node that has just started has settled.
    /// </summary>
    public static readonly TimeSpan DefaultStartupDelay = TimeSpan.FromMinutes(2);

    /// <summary>The information field is capped at this many characters by LinBPQ.</summary>
    public const int MaximumInformationLength = 256;

    private readonly INodeMapTransport _transport;
    private readonly Func<NodeMapReport> _report;
    private readonly TimeSpan _interval;
    private readonly TimeSpan _startupDelay;
    private readonly Action<string>? _log;

    private readonly CancellationTokenSource _cts = new();
    private Task? _loop;
    private bool _stopped;

    /// <param name="transport">Where datagrams go. Injectable so tests never use the network.</param>
    /// <param name="report">
    /// The current report. Read before every send, so a sysop who changes the
    /// locator or comment sees it take effect without restarting the node.
    /// </param>
    /// <param name="interval">Time between reports. Defaults to LinBPQ's fifteen minutes.</param>
    /// <param name="startupDelay">Delay before the first report. Defaults to LinBPQ's two minutes.</param>
    /// <param name="log">Where to say what happened. Null keeps the reporter silent.</param>
    public NodeMapReporter(
        INodeMapTransport transport,
        Func<NodeMapReport> report,
        TimeSpan? interval = null,
        TimeSpan? startupDelay = null,
        Action<string>? log = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _report = report ?? throw new ArgumentNullException(nameof(report));

        _interval = interval ?? DefaultInterval;
        _startupDelay = startupDelay ?? DefaultStartupDelay;

        if (_interval <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(interval), "The interval must be positive.");
        if (_startupDelay < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(startupDelay), "The delay cannot be negative.");

        _log = log;
    }

    /// <summary>True while the reporting loop is running.</summary>
    public bool IsRunning => _loop is not null && !_cts.IsCancellationRequested;

    /// <summary>Reports actually handed to the transport. Useful for tests and the dashboard.</summary>
    public int ReportsSent { get; private set; }

    /// <summary>When the last report was handed over, or null before the first.</summary>
    public DateTimeOffset? LastReportAt { get; private set; }

    /// <summary>
    /// Starts reporting. Throws when the node has no locator, because a report
    /// without one says nothing useful and the map would discard it anyway:
    /// silence is the honest answer, and the caller is told why.
    /// </summary>
    public void Start()
    {
        if (_loop is not null) throw new InvalidOperationException("The reporter is already started.");

        NodeMapReport current = _report();

        if (current.Locator.Trim().Length == 0)
            throw new InvalidOperationException(
                "A node map report needs a locator; set LOCATOR in Setup > Identity first.");

        if (current.NodeCall.Trim().Length == 0)
            throw new InvalidOperationException(
                "A node map report needs the node's callsign; set NODECALL first.");

        _loop = LoopAsync(_cts.Token);

        _log?.Invoke($"Node map: reporting {current.NodeCall.Trim().ToUpperInvariant()} to " +
                     $"{_transport.Description} every {_interval.TotalMinutes:0} minute(s).");
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(_startupDelay, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            await ReportOnceAsync(cancellationToken).ConfigureAwait(false);

            try
            {
                await Task.Delay(_interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    /// <summary>
    /// One report. A failure - DNS, a closed socket, a network that has gone
    /// away - is logged and the loop keeps its rhythm: the map is a courtesy,
    /// and losing it must never take the node down.
    /// </summary>
    private async Task ReportOnceAsync(CancellationToken cancellationToken)
    {
        NodeMapReport report = _report();

        if (report.Locator.Trim().Length == 0 || report.NodeCall.Trim().Length == 0)
        {
            _log?.Invoke("Node map: skipped, the node has no callsign or locator.");
            return;
        }

        try
        {
            byte[] datagram = BuildDatagram(report);

            await _transport.SendAsync(datagram, cancellationToken).ConfigureAwait(false);

            ReportsSent++;
            LastReportAt = DateTimeOffset.UtcNow;

            _log?.Invoke($"Node map: reported {report.NodeCall.Trim().ToUpperInvariant()} " +
                         $"({report.Locator.Trim()}) to {_transport.Description}.");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex)
        {
            _log?.Invoke($"Node map: report failed: {ex.Message}");
        }
    }

    /// <summary>Stops reporting and waits for the loop to finish.</summary>
    public async Task StopAsync()
    {
        if (_stopped) return;
        _stopped = true;

        await _cts.CancelAsync().ConfigureAwait(false);

        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }

        _loop = null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    // ------------------------------------------------------------- the frame

    /// <summary>
    /// Builds the datagram exactly as LinBPQ does: AX.25 addresses, control
    /// 0x03 (UI), PID 0xF0, the information text, then the FCS.
    /// </summary>
    public static byte[] BuildDatagram(NodeMapReport report) => BuildFrame(report);

    /// <summary>
    /// The AX.25 frame plus FCS, with no UDP header. Exposed for tests, which
    /// pin the bytes against the LinBPQ layout.
    /// </summary>
    public static byte[] BuildFrame(NodeMapReport report)
    {
        string information = BuildInformation(report);
        byte[] info = Encoding.ASCII.GetBytes(information);

        if (info.Length > MaximumInformationLength)
            info = info[..MaximumInformationLength];

        // Seven bytes per address, control and PID.
        var frame = new byte[14 + 2 + info.Length];

        WriteAddress(frame.AsSpan(0, 7), "DUMMY-1", last: false, command: true);
        WriteAddress(frame.AsSpan(7, 7), report.NodeCall, last: true, command: false);

        frame[14] = 0x03;   // UI
        frame[15] = 0xF0;   // no layer 3

        info.CopyTo(frame.AsSpan(16));

        return AppendFcs(frame);
    }

    /// <summary>
    /// The information field: locator, a space, the platform letter, the
    /// version, then <c>&lt;br&gt;</c> and the sysop's comment. LinBPQ sends
    /// the letter (L, W, M or F) immediately before the version so the map can
    /// tell which build is reporting.
    /// </summary>
    public static string BuildInformation(NodeMapReport report)
    {
        string locator = report.Locator.Trim().ToUpperInvariant();
        string version = report.Version.Trim();
        string comment = report.Comment.Trim();

        return $"{locator} {report.Platform}{(version.Length > 0 ? version : QSPacketVersion)}" +
               $"<br>{comment}";
    }

    /// <summary>The version string sent when the caller does not name one.</summary>
    public const string QSPacketVersion = "QSPacket-0.1";

    /// <summary>
    /// Writes one AX.25 address: the call shifted left one bit, padded with
    /// spaces, then the SSID byte. The last address sets the extension bit; the
    /// command bit is set on the destination, as LinBPQ does before sending.
    /// </summary>
    private static void WriteAddress(Span<byte> target, string callsign, bool last, bool command)
    {
        string value = callsign.Trim().ToUpperInvariant();

        int dash = value.LastIndexOf('-');
        string call = dash > 0 ? value[..dash] : value;
        int ssid = 0;

        if (dash > 0) int.TryParse(value[(dash + 1)..], out ssid);

        for (int i = 0; i < 6; i++)
        {
            char c = i < call.Length ? call[i] : ' ';

            // Every character must fit in the six-bit address field.
            if (c is < ' ' or > '_') c = ' ';

            target[i] = (byte)(c << 1);
        }

        byte ssidByte = (byte)(0x60 | ((ssid & 0x0F) << 1));

        if (last) ssidByte |= 0x01;      // end of address
        if (command) ssidByte |= 0x80;   // command bit on the destination

        target[6] = ssidByte;
    }

    /// <summary>
    /// Appends the FCS the way <c>SendReportMsg</c> does: compute it over the
    /// frame, complement it, then store the low byte first.
    /// </summary>
    private static byte[] AppendFcs(byte[] frame)
    {
        var payload = new byte[frame.Length + 2];
        frame.CopyTo(payload, 0);

        ushort fcs = (ushort)(ComputeFcs(frame) ^ 0xFFFF);

        payload[^2] = (byte)(fcs & 0xFF);
        payload[^1] = (byte)(fcs >> 8);

        return payload;
    }

    /// <summary>
    /// CRC-16/X.25, the AX.25 frame check sequence: reflected, polynomial
    /// 0x1021, initial value 0xFFFF. Computed bit by bit so there is no table to
    /// get wrong; LinBPQ uses the same polynomial through a lookup table.
    /// </summary>
    public static ushort ComputeFcs(ReadOnlySpan<byte> data)
    {
        ushort fcs = 0xFFFF;

        foreach (byte b in data)
        {
            fcs ^= b;

            for (int bit = 0; bit < 8; bit++)
                fcs = (ushort)((fcs & 1) != 0 ? (fcs >> 1) ^ 0x8408 : fcs >> 1);
        }

        return fcs;
    }
}

/// <summary>
/// What the node tells the map about itself. The fields are the ones LinBPQ
/// reports: the node call it is heard on, its locator, the software version and
/// the sysop's comment.
/// </summary>
public sealed record NodeMapReport
{
    /// <summary>The node's callsign, as stations dial it (usually the base call).</summary>
    public required string NodeCall { get; init; }

    /// <summary>
    /// Maidenhead locator, or a latitude:longitude pair: LinBPQ sends whichever
    /// the sysop put in <c>LOCATOR</c>, and the map accepts both.
    /// </summary>
    public required string Locator { get; init; }

    /// <summary>The sysop's description, from <c>MAPCOMMENT</c>. May be empty.</summary>
    public string Comment { get; init; } = "";

    /// <summary>The software version the map shows. QSPacket's own by default.</summary>
    public string Version { get; init; } = NodeMapReporter.QSPacketVersion;

    /// <summary>
    /// The single letter LinBPQ puts in front of the version: W for Windows,
    /// L for Linux, M for macOS, F for FreeBSD. The map knows these letters.
    /// </summary>
    public char Platform { get; init; } = DefaultPlatform;

    /// <summary>The platform letter for the machine this node is running on.</summary>
    public static char DefaultPlatform =>
        OperatingSystem.IsWindows() ? 'W'
        : OperatingSystem.IsMacOS() ? 'M'
        : OperatingSystem.IsFreeBSD() ? 'F'
        : 'L';
}

/// <summary>
/// Where a report goes. An interface so the reporter can be tested without a
/// socket, and so a future transport (a proxy, say) needs no change here.
/// </summary>
public interface INodeMapTransport
{
    /// <summary>Names the destination in log lines, e.g. "update.g8bpq.net:81".</summary>
    string Description { get; }

    /// <summary>Sends one complete datagram, FCS included.</summary>
    Task SendAsync(ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken);
}

/// <summary>
/// The real transport: a UDP datagram to the map, exactly as LinBPQ's
/// <c>SendReportMsg</c> does. No connection is kept, so a failed report leaves
/// nothing to reconnect.
/// </summary>
public sealed class UdpNodeMapTransport : INodeMapTransport, IAsyncDisposable
{
    /// <summary>The host LinBPQ reports to by default (<c>NodeMapServer</c>).</summary>
    public const string DefaultHost = "update.g8bpq.net";

    /// <summary>The port LinBPQ sends reports to (<c>htons(81)</c>).</summary>
    public const int DefaultPort = 81;

    private readonly UdpClient _client = new(AddressFamily.InterNetwork);
    private readonly string _host;
    private readonly int _port;

    private IPEndPoint? _endpoint;

    public UdpNodeMapTransport(string host = DefaultHost, int port = DefaultPort)
    {
        if (string.IsNullOrWhiteSpace(host))
            throw new ArgumentException("A host is required.", nameof(host));
        if (port is < 1 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        _host = host.Trim();
        _port = port;
    }

    public string Description => $"{_host}:{_port}";

    /// <summary>
    /// Resolves the name on first use and keeps the answer. A later DNS failure
    /// is reported rather than cached, so a network that comes back is used
    /// again on the next cycle.
    /// </summary>
    private async Task<IPEndPoint> ResolveAsync(CancellationToken cancellationToken)
    {
        if (_endpoint is not null) return _endpoint;

        IPAddress? address = null;

        if (IPAddress.TryParse(_host, out var literal))
        {
            address = literal;
        }
        else
        {
            IPAddress[] addresses = await Dns.GetHostAddressesAsync(_host, cancellationToken)
                .ConfigureAwait(false);

            // IPv4 first: LinBPQ resolves an IPv4 address, and a v6-only path to
            // the map is not something this reporter can assume exists.
            address = Array.Find(addresses, a => a.AddressFamily == AddressFamily.InterNetwork)
                ?? addresses.FirstOrDefault();
        }

        if (address is null)
            throw new SocketException((int)SocketError.HostNotFound);

        _endpoint = new IPEndPoint(address, _port);
        return _endpoint;
    }

    public async Task SendAsync(ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken)
    {
        IPEndPoint endpoint = await ResolveAsync(cancellationToken).ConfigureAwait(false);

        await _client.SendAsync(datagram, endpoint, cancellationToken).ConfigureAwait(false);
    }

    public ValueTask DisposeAsync()
    {
        _client.Dispose();
        return ValueTask.CompletedTask;
    }
}
