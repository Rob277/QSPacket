using System.Text;
using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The node map report is a byte-for-byte copy of LinBPQ's, so these tests pin
/// the bytes rather than describing them: a frame the map does not understand
/// is a node that silently never appears.
/// <para>
/// The layout under test comes from LinBPQ's <c>CommonCode.c</c>
/// (<c>SendLocation</c>, <c>SendReportMsg</c>) and <c>LinBPQ.c</c>
/// (<c>REPORTINTERVAL</c>), not from a specification guessed at here.
/// </para>
/// </summary>
public sealed class NodeMapTests
{
    private const string NodeCall = "GB7TST";
    private const string Locator = "IO91WM";

    private static NodeMapReport Report() => new()
    {
        NodeCall = NodeCall,
        Locator = Locator,
        Comment = "Test node",
        Version = "0.1",
        Platform = 'L',
    };

    // ------------------------------------------------------------------ frame

    [Fact]
    public void TheFrameUsesTheLinBpqAddressesAndHeaders()
    {
        byte[] frame = NodeMapReporter.BuildFrame(Report());

        // Destination is DUMMY-1, as LinBPQ sends it: callsign shifted left one
        // bit, padded with spaces, SSID 1, command bit set and end-of-address
        // clear (0xE2).
        Assert.Equal(new byte[] { 0x88, 0xAA, 0x9A, 0x9A, 0xB2, 0x40, 0xE2 },
            frame[..7]);

        // Origin is the node call with the end-of-address bit set and no SSID
        // (0x61).
        Assert.Equal(new byte[] { 0x8E, 0x84, 0x6E, 0xA8, 0xA6, 0xA8, 0x61 },
            frame[7..14]);

        // UI, no layer 3.
        Assert.Equal(0x03, frame[14]);
        Assert.Equal(0xF0, frame[15]);

        // Locator, a space, the platform letter, the version, <br>, the comment.
        Assert.Equal("IO91WM L0.1<br>Test node",
            Encoding.ASCII.GetString(frame, 16, frame.Length - 16 - 2));
    }

    /// <summary>
    /// The appended FCS is the complement of the CRC, low byte first, as
    /// <c>SendReportMsg</c> writes it. Checking the standard AX.25 residue is
    /// the independent test: a frame carrying a correct FCS leaves 0xF0B8 in
    /// the register when the whole frame, FCS included, is run through it.
    /// </summary>
    [Fact]
    public void TheAppendedFcsChecksOut()
    {
        byte[] frame = NodeMapReporter.BuildFrame(Report());

        Assert.Equal(0xF0B8, NodeMapReporter.ComputeFcs(frame));
    }

    [Fact]
    public void TheInformationFieldIsCappedAtTheLinBpqLimit()
    {
        var report = Report() with { Comment = new string('X', 400) };

        byte[] frame = NodeMapReporter.BuildFrame(report);

        Assert.Equal(NodeMapReporter.MaximumInformationLength,
            frame.Length - 16 - 2);
    }

    [Fact]
    public void TheReportCarriesThePlatformLetterAndVersion()
    {
        Assert.Equal("IO91WM WQSPacket 0.1<br>Node",
            NodeMapReporter.BuildInformation(new NodeMapReport
            {
                NodeCall = NodeCall,
                Locator = "IO91WM",
                Comment = "Node",
                Platform = 'W',
                Version = "QSPacket 0.1",
            }));

        // A caller with no version still gets a usable string.
        Assert.Contains(" L" + NodeMapReporter.QSPacketVersion,
            NodeMapReporter.BuildInformation(Report() with { Version = "" }));
    }

    [Fact]
    public void ThePlatformLetterIsOneTheMapKnows()
    {
        Assert.Contains(NodeMapReport.DefaultPlatform, "WLM F");
    }

    // ---------------------------------------------------------------- running

    [Fact]
    public async Task AReportIsSentAfterTheStartupDelay()
    {
        var transport = new FakeTransport();
        var sent = new List<string>();

        await using var reporter = new NodeMapReporter(
            transport, Report,
            interval: TimeSpan.FromHours(1),
            startupDelay: TimeSpan.Zero,
            log: sent.Add);

        reporter.Start();

        await WaitUntilAsync(() => transport.Datagrams.Count > 0);

        Assert.Equal(1, reporter.ReportsSent);
        Assert.NotNull(reporter.LastReportAt);
        Assert.Equal(NodeMapReporter.BuildDatagram(Report()), transport.Datagrams[0]);
        Assert.Contains(sent, line => line.Contains("reported GB7TST", StringComparison.Ordinal));
    }

    /// <summary>
    /// A transport that fails once must not end the loop: a node whose network
    /// blips on startup should appear on the map a minute later, not never.
    /// </summary>
    [Fact]
    public async Task ATransportFailureIsLoggedAndTheNextReportStillGoes()
    {
        var transport = new FakeTransport { FailuresRemaining = 1 };
        var sent = new List<string>();

        await using var reporter = new NodeMapReporter(
            transport, Report,
            interval: TimeSpan.FromMilliseconds(40),
            startupDelay: TimeSpan.Zero,
            log: line => { lock (sent) sent.Add(line); });

        reporter.Start();

        await WaitUntilAsync(() => transport.Datagrams.Count > 0);

        Assert.Contains(sent, line => line.Contains("report failed", StringComparison.Ordinal));
        Assert.Contains(sent, line => line.Contains("reported GB7TST", StringComparison.Ordinal));
        Assert.True(reporter.IsRunning);
    }

    [Fact]
    public async Task ReportsRepeatOnTheInterval()
    {
        var transport = new FakeTransport();

        await using var reporter = new NodeMapReporter(
            transport, Report,
            interval: TimeSpan.FromMilliseconds(40),
            startupDelay: TimeSpan.Zero);

        reporter.Start();

        await WaitUntilAsync(() => transport.Datagrams.Count >= 3);
        await reporter.StopAsync();

        int afterStop = transport.Datagrams.Count;
        await Task.Delay(150);

        Assert.False(reporter.IsRunning);
        Assert.InRange(transport.Datagrams.Count, afterStop - 1, afterStop);
    }

    /// <summary>
    /// The report is read before every send, so a sysop who edits the comment
    /// does not have to restart the node.
    /// </summary>
    [Fact]
    public async Task TheReportIsReadFreshForEverySend()
    {
        var transport = new FakeTransport();
        string comment = "first";

        await using var reporter = new NodeMapReporter(
            transport, () => Report() with { Comment = comment },
            interval: TimeSpan.FromMilliseconds(40),
            startupDelay: TimeSpan.Zero);

        reporter.Start();
        await WaitUntilAsync(() => transport.Datagrams.Count >= 1);

        comment = "second";
        await WaitUntilAsync(() => transport.Datagrams.Count >= 2);

        Assert.Contains("first", Encoding.ASCII.GetString(transport.Datagrams[0]));
        Assert.Contains("second", Encoding.ASCII.GetString(transport.Datagrams[^1]));
    }

    // ------------------------------------------------------------- refusals

    [Fact]
    public async Task ANodeWithoutALocatorIsRefusedAtStart()
    {
        var transport = new FakeTransport();

        await using var reporter = new NodeMapReporter(transport, () => Report() with { Locator = "" });

        var error = Assert.Throws<InvalidOperationException>(() => reporter.Start());

        Assert.Contains("LOCATOR", error.Message);
        Assert.Empty(transport.Datagrams);
    }

    [Fact]
    public async Task ANodeWithoutACallsignIsRefusedAtStart()
    {
        await using var reporter = new NodeMapReporter(
            new FakeTransport(), () => Report() with { NodeCall = "" });

        Assert.Throws<InvalidOperationException>(() => reporter.Start());
    }

    [Fact]
    public void ABadIntervalIsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NodeMapReporter(new FakeTransport(), Report, interval: TimeSpan.Zero));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NodeMapReporter(new FakeTransport(), Report, startupDelay: TimeSpan.FromSeconds(-1)));
    }

    // -------------------------------------------------------------- helpers

    private static async Task WaitUntilAsync(Func<bool> condition, int milliseconds = 5000)
    {
        DateTime deadline = DateTime.UtcNow.AddMilliseconds(milliseconds);

        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(20);
        }

        Assert.Fail($"Condition was not met within {milliseconds} ms.");
    }

    private sealed class FakeTransport : INodeMapTransport
    {
        private readonly object _gate = new();

        public string Description => "map.test:81";

        /// <summary>How many sends should fail before one succeeds.</summary>
        public int FailuresRemaining { get; set; }

        public List<byte[]> Datagrams { get; } = [];

        public Task SendAsync(ReadOnlyMemory<byte> datagram, CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (FailuresRemaining > 0)
                {
                    FailuresRemaining--;
                    throw new IOException("simulated network failure");
                }

                Datagrams.Add(datagram.ToArray());
            }

            return Task.CompletedTask;
        }
    }
}
