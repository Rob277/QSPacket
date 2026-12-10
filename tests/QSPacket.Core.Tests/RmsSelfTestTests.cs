using QSPacket.Core.Bbs;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The gateway proving itself: RMS TEST dials the real telnet listener, the
/// real gateway and a real mailbox over loopback, and the transcript it prints
/// is a corpus file that reproduces the same bytes when replayed.
/// </summary>
public sealed class RmsSelfTestTests : IDisposable
{
    private const string Gateway = "GB7TST-10";
    private const string Caller = "N0CALL";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-rmsselftest-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>
    /// The self-test opens a loopback listener and talks to it. On a loaded
    /// machine the connect or the first read can miss its window, which says
    /// nothing about the gateway. One retry is allowed, and only for that
    /// timeout wording: a real protocol failure is returned at once and still
    /// fails the test.
    /// </summary>
    private static async Task<RmsSelfTestReport> RunAsync()
    {
        var first = await RmsSelfTest.RunAsync(Gateway, Caller);
        if (first.Passed)
        {
            return first;
        }

        var text = string.Join("; ", first.Failures);
        bool timedOut = text.Contains("timed out", StringComparison.OrdinalIgnoreCase)
            || text.Contains("timeout", StringComparison.OrdinalIgnoreCase)
            || text.Contains("refused", StringComparison.OrdinalIgnoreCase);

        return timedOut ? await RmsSelfTest.RunAsync(Gateway, Caller) : first;
    }

    [Fact]
    public async Task The_Gateway_Passes_Its_Own_Telnet_Session()
    {
        var report = await RunAsync();

        Assert.True(report.Passed, string.Join("; ", report.Failures) + "\n" + report.Transcript);
        Assert.Equal("PASS", report.Result);

        // Both directions really happened, and the session ended the way a
        // client expects rather than on a timeout.
        Assert.Contains("> ", report.Transcript);
        Assert.Contains("< [", report.Transcript);
        Assert.Contains("FQ\\r", report.Transcript);
    }

    /// <summary>
    /// A SID that arrives in the same read as the greeting still counts. Two
    /// writes can become one read on a loaded machine, and the check used to look
    /// at whole reads, so it failed on a gateway that had identified itself. That
    /// is the failure a sysop would have believed.
    /// </summary>
    [Fact]
    public void A_Sid_Read_Together_With_The_Greeting_Still_Counts()
    {
        Assert.True(RmsSelfTest.HasGatewaySid(["[PDN-1.0-B2FHM$]\rde GB7TST-10>"]));
        Assert.True(RmsSelfTest.HasGatewaySid(["[PDN-1.0-B2FHM$]\r", "de GB7TST-10>"]));
        Assert.False(RmsSelfTest.HasGatewaySid(["de GB7TST-10>"]));
        Assert.False(RmsSelfTest.HasGatewaySid([]));
    }

    /// <summary>
    /// The printed transcript is a corpus file, not just a log. Parsing it gives
    /// back the same session byte for byte - which is what lets a sysop's
    /// self-test transcript become a regression test.
    /// </summary>
    [Fact]
    public async Task The_Printed_Transcript_Parses_Back_Into_The_Session()
    {
        var report = await RunAsync();

        var file = RmsTranscriptFile.Parse(report.Transcript);

        Assert.Equal(Gateway, file.Gateway);
        Assert.Equal(Caller, file.Peer);
        Assert.Equal(RmsSelfTest.WaitingMid, Assert.Single(file.Mail).Mid);
        Assert.NotEmpty(file.Transcript.Chunks);
        Assert.True(file.Transcript.EndedWithFq, file.Render());

        // Rendered again, it is identical: nothing was lost in the escapes.
        Assert.Equal(report.Transcript, file.Render());
    }

    /// <summary>
    /// Replaying the self-test's own transcript through the gateway must produce
    /// the same gateway bytes. If the format and the recorder ever disagree,
    /// every corpus file is worthless, and this catches it first.
    /// </summary>
    [Fact]
    public async Task The_Self_Test_Transcript_Replays_Through_The_Gateway()
    {
        var report = await RunAsync();
        var file = RmsTranscriptFile.Parse(report.Transcript);

        Directory.CreateDirectory(_dir);

        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), file.Gateway);
        await store.LoadAsync();

        foreach (var mail in file.Mail)
        {
            await store.StoreAsync(new BbsMessage
            {
                Mid = mail.Mid,
                From = mail.From,
                To = [mail.To],
                Subject = mail.Subject,
                Body = mail.Body,
                Date = mail.Date,
            });
        }

        var exchange = new RmsExchange(store, file.Gateway, file.Peer);
        var actual = new List<byte>();

        actual.AddRange((await exchange.StartAsync()).Chunks.SelectMany(chunk => chunk));

        foreach (var chunk in file.Transcript.Chunks.Where(chunk => chunk.FromPeer))
        {
            var update = await exchange.ReceiveAsync(chunk.Data);
            actual.AddRange(update.Chunks.SelectMany(sent => sent));
        }

        byte[] expected = [.. file.Transcript.Chunks
            .Where(chunk => !chunk.FromPeer)
            .SelectMany(chunk => chunk.Data)];

        Assert.Equal(expected, actual.ToArray());
    }
}
