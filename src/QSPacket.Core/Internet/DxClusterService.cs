using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace QSPacket.Core.Internet;

/// <summary>A spot as the cluster reported it.</summary>
public sealed record DxSpot(DateTimeOffset At, string Spotter, double FrequencyKhz, string DxCall, string Comment)
{
    /// <summary>The band the frequency falls in, or empty for the non-amateur ones.</summary>
    public string Band => BandOf(FrequencyKhz);

    /// <summary>One line, in the order an operator reads it.</summary>
    public string Format() =>
        $"{Band,-4} {FrequencyKhz:0.0} {DxCall} {Comment} ({Spotter}, {At:HH:mm}Z)".TrimStart();

    /// <summary>Amateur band plan, near enough to label a spot without a table.</summary>
    public static string BandOf(double khz) => khz switch
    {
        >= 1800 and <= 2000 => "160M",
        >= 3500 and <= 4000 => "80M",
        >= 5000 and <= 5500 => "60M",
        >= 7000 and <= 7300 => "40M",
        >= 10100 and <= 10150 => "30M",
        >= 14000 and <= 14350 => "20M",
        >= 18068 and <= 18168 => "17M",
        >= 21000 and <= 21450 => "15M",
        >= 24890 and <= 24990 => "12M",
        >= 28000 and <= 29700 => "10M",
        >= 50000 and <= 54000 => "6M",
        >= 144000 and <= 148000 => "2M",
        >= 430000 and <= 440000 => "70CM",
        _ => "",
    };
}

/// <summary>
/// A connection to a DX cluster, with the spots it has sent.
/// <para>
/// Clusters speak human text over telnet: log in with a callsign and they send
/// lines, including <c>DX de SPOTTER: 14025.0 K1ABC CW</c>. That is why the
/// service is a line reader and not an API client: there is no key, no account
/// and no schema to break, and the node shows what the cluster said.
/// </para>
/// <para>
/// The connection is kept up in the background with a retry loop. A cluster
/// that is down must not stop the node answering its radio; a station asking
/// DX is told the feed is offline and shown the spots already held.
/// </para>
/// </summary>
public sealed class DxClusterService : IAsyncDisposable
{
    /// <summary>Spots kept for stations to read. More than this is not read on RF.</summary>
    public const int MaxSpots = 100;

    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    private static readonly Regex SpotLine = new(
        @"^DX de\s+(?<spotter>[A-Z0-9/.-]+)\s*:\s+(?<freq>\d+(?:\.\d+)?)\s+(?<dx>[A-Z0-9/.-]+)\s+(?<comment>.*)$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly Regex TrailingTime = new(
        @"\s+\d{3,4}Z\s*$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _host;
    private readonly int _port;
    private readonly string _login;
    private readonly Func<DateTimeOffset> _clock;
    private readonly List<DxSpot> _spots = [];
    private readonly object _gate = new();

    private CancellationTokenSource? _cts;
    private Task? _loop;

    /// <summary>
    /// The live connection's writer, or null when the feed is down. A spot is
    /// posted through the same socket the spots arrive on, which is what the
    /// cluster expects: there is no separate submission channel.
    /// </summary>
    private StreamWriter? _writer;

    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public DxClusterService(string host, int port, string login, Func<DateTimeOffset>? clock = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _port = port;
        _login = login ?? "";
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public string Host => _host;
    public int Port => _port;

    /// <summary>What the feed is doing, in words for the sysop's console.</summary>
    public string Status { get; private set; } = "not started";

    /// <summary>True while the cluster connection is up.</summary>
    public bool IsConnected => Status == "connected";

    /// <summary>The last failure, or null when nothing has failed.</summary>
    public string? LastError { get; private set; }

    /// <summary>The newest spots, newest first.</summary>
    public IReadOnlyList<DxSpot> Recent(int count = 20)
    {
        lock (_gate) return _spots.Take(count).ToList();
    }

    /// <summary>Spots matching a band such as 20M, or a callsign fragment.</summary>
    public IReadOnlyList<DxSpot> Matching(string? filter, int count = 20)
    {
        string wanted = (filter ?? "").Trim().ToUpperInvariant();

        if (wanted.Length == 0) return Recent(count);

        lock (_gate)
        {
            return _spots
                .Where(spot => spot.Band == wanted ||
                               spot.DxCall.Contains(wanted, StringComparison.OrdinalIgnoreCase) ||
                               spot.Spotter.Contains(wanted, StringComparison.OrdinalIgnoreCase))
                .Take(count)
                .ToList();
        }
    }

    /// <summary>Starts the background connection. Safe to call twice.</summary>
    public void Start()
    {
        if (_loop is not null) return;

        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => LoopAsync(_cts.Token));
    }

    /// <summary>
    /// Posts a spot through the live connection.
    /// <para>
    /// The cluster decides whether it is acceptable; this only refuses what it
    /// cannot even send - a malformed callsign, an impossible frequency, an
    /// empty or control-laden comment - and says why. A refusal from the server
    /// arrives as ordinary text on the feed, so nothing here pretends to know
    /// the spot was accepted further than the socket.
    /// </para>
    /// </summary>
    /// <returns>One sentence for the station: what happened, or why not.</returns>
    public async Task<string> SendSpotAsync(
        string dxCall, double frequencyKhz, string comment, CancellationToken cancellationToken = default)
    {
        string call = (dxCall ?? "").Trim().ToUpperInvariant();

        if (call.Length is < 3 or > 12 ||
            !call.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '/'))
            return $"'{dxCall}' is not a callsign.";

        if (frequencyKhz is < 1 or > 99999)
            return $"{frequencyKhz:0.0} kHz is not a frequency.";

        string text = new((comment ?? "").Where(c => !char.IsControl(c)).ToArray());
        text = text.Trim();

        if (text.Length == 0)
            return "A spot needs a comment: the cluster rejects an empty one.";

        if (text.Length > 100) text = text[..100];

        StreamWriter? writer = _writer;

        if (writer is null || !IsConnected)
            return "The DX cluster feed is not connected, so nothing was posted.";

        await _writeGate.WaitAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            await writer.WriteLineAsync(
                $"DX {frequencyKhz:0.0} {call} {text}").ConfigureAwait(false);
            await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or SocketException)
        {
            LastError = ex.Message;
            return $"The cluster connection dropped before the spot was sent: {ex.Message}";
        }
        finally
        {
            _writeGate.Release();
        }

        return $"Posted {call} on {frequencyKhz:0.0} kHz.";
    }

    /// <summary>
    /// One cluster line into a spot, or null for anything else. Cluster banners,
    /// prompts and talk between operators are not spots and are dropped.
    /// </summary>
    public static DxSpot? ParseLine(string line, DateTimeOffset at)
    {
        var match = SpotLine.Match((line ?? "").TrimEnd());

        if (!match.Success) return null;

        if (!double.TryParse(match.Groups["freq"].Value, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out double khz))
            return null;

        string comment = TrailingTime.Replace(match.Groups["comment"].Value.Trim(), "").Trim();

        return new DxSpot(at, match.Groups["spotter"].Value, khz, match.Groups["dx"].Value, comment);
    }

    private async Task LoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                using var client = new TcpClient();
                await client.ConnectAsync(_host, _port, cancellationToken).ConfigureAwait(false);

                using var stream = client.GetStream();
                using var writer = new StreamWriter(stream, Encoding.ASCII, leaveOpen: true) { AutoFlush = true };
                using var reader = new StreamReader(stream, Encoding.ASCII, leaveOpen: true);

                // Clusters take the login as a bare line. The node's own call is
                // what should appear in the spotter list.
                if (_login.Length > 0) await writer.WriteLineAsync(_login).ConfigureAwait(false);

                // The writer must be in place before the status says connected:
                // a station that reads IsConnected and posts straight away
                // would otherwise be told the feed is down while it is up.
                _writer = writer;

                Status = "connected";
                LastError = null;

                while (!cancellationToken.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

                    if (line is null) break;

                    var spot = ParseLine(line, _clock());

                    if (spot is not null) Add(spot);
                }

                Status = "disconnected";
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                Status = "offline";
                LastError = ex.Message;
            }
            finally
            {
                // A writer from a dead socket must never be used to post.
                _writer = null;
            }

            try
            {
                await Task.Delay(RetryDelay, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        Status = "stopped";
    }

    private void Add(DxSpot spot)
    {
        lock (_gate)
        {
            _spots.Insert(0, spot);
            if (_spots.Count > MaxSpots) _spots.RemoveRange(MaxSpots, _spots.Count - MaxSpots);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_cts is null) return;

        try { await _cts.CancelAsync(); } catch (ObjectDisposedException) { }
        if (_loop is not null) { try { await _loop; } catch (OperationCanceledException) { } }

        _cts.Dispose();
        _cts = null;
        _loop = null;
        _writer = null;
        _writeGate.Dispose();
    }
}
