using QSPacket.Core.Config;
using QSPacket.Core.Logs;
using Xunit;
using QSPacket.Core.Node;
using QSPacket.Core.Notice;

namespace QSPacket.Core.Tests;

/// <summary>The log reader, its filters and the diagnostics sections.</summary>
public sealed class LogViewTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("qspacket-log-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private string Write(string name, string text)
    {
        string path = Path.Combine(_dir, name);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void ALineIsParsedIntoTimeSeverityAndMessage()
    {
        var entry = LogRead.ParseLine("2026-12-09 14:00:49 INFO    Port 1: up");

        Assert.NotNull(entry);
        Assert.Equal("INFO", entry!.Severity);
        Assert.Equal("Port 1: up", entry.Text);
        Assert.Equal("Port", entry.Category);
        Assert.Equal("14:00:49", entry.Time);
    }

    [Fact]
    public void ALongerSeverityWordIsRead()
    {
        var entry = LogRead.ParseLine("2026-12-09 14:00:49 WARNING Port 2 down: no route");

        Assert.Equal("WARNING", entry!.Severity);
        Assert.Equal(1, LogRead.SeverityRank(entry.Severity));
        Assert.Equal("Port 2 down: no route", entry.Text);
    }

    [Fact]
    public void ALineWithoutATimeIsStillShown()
    {
        var entry = LogRead.ParseLine("BBS started: W4RSW-1");

        Assert.NotNull(entry);
        Assert.Null(entry!.At);
        Assert.Equal("BBS", entry.Category);

        // Words, not a row of dashes: a dash row reads as a broken column.
        Assert.Equal("no time", entry.Time);
    }

    [Fact]
    public void AWordThatIsNotASeverityStaysInTheMessage()
    {
        var entry = LogRead.ParseLine("2026-12-09 14:00:49 Hello there");

        Assert.Equal("INFO", entry!.Severity);
        Assert.Equal("Hello there", entry.Text);
    }

    [Fact]
    public void TheCategoryComesFromTheFirstWordAndNeverFromALookalike()
    {
        Assert.Equal("Port", LogCategories.Classify("Port 2 down"));
        Assert.Equal("Forward", LogCategories.Classify("Scheduled forward to GB7ABC"));
        Assert.Equal("Licence", LogCategories.Classify("License database: cache"));
        Assert.Equal(LogCategories.Other, LogCategories.Classify("Portable radio arrived"));
        Assert.Equal(LogCategories.Other, LogCategories.Classify(""));
    }

    [Fact]
    public void AMissingFileIsSaidSoAndIsNotAnError()
    {
        var snapshot = LogRead.Read(Path.Combine(_dir, "not-there.log"));

        Assert.Empty(snapshot.Lines);
        Assert.NotNull(snapshot.Problem);
        Assert.Contains("not there yet", snapshot.Problem);
    }

    [Fact]
    public void AHalfWrittenLastLineIsDropped()
    {
        string path = Write("qspacket.log",
            "2026-12-09 14:00:00 INFO    one\n2026-12-09 14:00:01 INFO    two\n2026-12-09 14:00:0");

        var snapshot = LogRead.Read(path);

        Assert.Equal(2, snapshot.Lines.Count);
        Assert.Equal("two", snapshot.Lines[1].Text);
    }

    [Fact]
    public void OnlyTheLastLinesAreKeptAndTheSnapshotSaysSo()
    {
        string text = string.Concat(
            Enumerable.Range(0, 10).Select(i => $"2026-12-09 14:00:{i:00} INFO    line {i}\n"));

        string path = Write("qspacket.log", text);

        var snapshot = LogRead.Read(path, maxLines: 3);

        Assert.True(snapshot.Truncated);
        Assert.Equal(10, snapshot.Total);
        Assert.Equal(3, snapshot.Lines.Count);
        Assert.Equal("line 9", snapshot.Lines[^1].Text);
    }

    [Fact]
    public void TheFileIsReadWhileTheNodeStillWritesIt()
    {
        string path = Write("qspacket.log", "2026-12-09 14:00:00 INFO    one\n");

        using var writer = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);

        var snapshot = LogRead.Read(path);

        Assert.Single(snapshot.Lines);
        Assert.Null(snapshot.Problem);
    }

    [Fact]
    public void SeverityAndCategoryAndSearchCombine()
    {
        string path = Write("qspacket.log",
            "2026-12-09 14:00:00 INFO    Port 1: up\n" +
            "2026-12-09 14:00:01 WARNING Port 2 down: no route\n" +
            "2026-12-09 14:00:02 ERROR   BBS: mail store refused the write\n" +
            "2026-12-09 14:00:03 INFO    Port 3 down: no route\n");

        var lines = LogRead.Read(path).Lines;

        Assert.Equal(2, new LogFilter(Severity: "Warnings").Apply(lines).Count);
        Assert.Single(new LogFilter(Severity: "Errors").Apply(lines));
        Assert.Equal(3, new LogFilter(Category: "Port").Apply(lines).Count);
        Assert.Equal(2, new LogFilter(Search: "no route").Apply(lines).Count);
        Assert.Empty(new LogFilter(Category: "Port", Severity: "Errors").Apply(lines));
        Assert.Single(new LogFilter(Category: "BBS", Severity: "Warnings").Apply(lines));
    }

    [Fact]
    public void AnUnsetFilterKeepsEveryLine()
    {
        var lines = new List<LogEntry>
        {
            new(DateTimeOffset.Now, "INFO", "one", "Other"),
            new(DateTimeOffset.Now, "ERROR", "two", "Other"),
        };

        var filter = new LogFilter();

        Assert.False(filter.IsSet);
        Assert.Equal(2, filter.Apply(lines).Count);
    }

    [Fact]
    public void CategoriesOfferedComeFromTheLinesPresent()
    {
        var lines = new List<LogEntry>
        {
            new(DateTimeOffset.Now, "INFO", "Port 1: up", "Port"),
            new(DateTimeOffset.Now, "INFO", "BBS started", "BBS"),
            new(DateTimeOffset.Now, "INFO", "something", "Other"),
        };

        var categories = LogCategories.From(lines);

        Assert.Contains("Port", categories);
        Assert.Contains("BBS", categories);
        Assert.Contains(LogCategories.Other, categories);
    }

    private static PortDiagnostics Port(int num, bool up, string reason = "") => new(
        num, $"p{num}", up, up ? "Up" : "Down", reason,
        "10:00:00", "never", "idle", "idle", "KISS TCP to 127.0.0.1:8001",
        "not used", "not set, so the modem decides", "none", "none");

    [Fact]
    public void ThePortsSectionNamesEachPortAndSaysWhyOneIsDown()
    {
        string text = SupportSections.Ports([Port(1, true), Port(2, false, "no route to host")]);

        Assert.Contains("---- Ports ----", text);
        Assert.Contains("PORT 1", text);
        Assert.Contains("why no route to host", text);
    }

    [Fact]
    public void ANodeWithNoPortsSaysSo()
    {
        Assert.Contains("no ports", SupportSections.Ports([]));
    }

    [Fact]
    public void AnEmptyTraceIsASentence()
    {
        string text = SupportSections.Trace([]);

        Assert.Contains("---- Traffic trace ----", text);
        Assert.Contains("trace is empty", text);
    }

    [Fact]
    public void TheTraceKeepsOnlyTheLastFrames()
    {
        var frames = Enumerable.Range(0, 5)
            .Select(i => new MonitorFrame
            {
                Time = DateTimeOffset.Now.AddSeconds(i),
                PortNum = 1,
                PortId = "p1",
                Flow = MonitorFlow.Received,
                Raw = [],
                Parsed = false,
                Problem = $"frame {i}",
            })
            .ToList();

        string text = SupportSections.Trace(frames, max: 2);

        Assert.Contains("The last 2 frame", text);
        Assert.Contains("frame 3", text);
        Assert.Contains("frame 4", text);
        Assert.DoesNotContain("frame 1", text);
    }
}

/// <summary>What raises a notice, and what stays quiet.</summary>
public sealed class NoticeTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-12-09T15:00:00Z");

    private static NoticeSample Sample(
        int mail = 0,
        string from = "",
        IReadOnlyList<NoticeSession>? sessions = null,
        IReadOnlyList<NoticePort>? ports = null,
        IReadOnlyList<RuntimeEvent>? events = null) =>
        new(mail, from, sessions ?? [], ports ?? [], events ?? []);

    private static NoticePort Up(int num) => new(num, true, "", $"p{num}");

    private static NoticePort Down(int num, string reason = "") => new(num, false, reason, $"p{num}");

    [Fact]
    public void TheFirstSampleOnlySetsTheBaseline()
    {
        var sampler = new NoticeSampler();

        var first = sampler.Sample(
            Sample(5, "GB7ABC", [new("W1ABC-9", 2, false)], [Down(2, "no route")]),
            new NoticeSettings(),
            Now);

        Assert.Empty(first);
    }

    [Fact]
    public void MoreMailRaisesOneNoticeNamingTheSender()
    {
        var sampler = new NoticeSampler();
        sampler.Sample(Sample(2), new NoticeSettings(), Now);

        var notices = sampler.Sample(
            Sample(3, "GB7ABC"), new NoticeSettings(), Now.AddSeconds(1));

        var notice = Assert.Single(notices);
        Assert.Equal(NoticeKind.NewMail, notice.Kind);
        Assert.Equal("New mail from GB7ABC", notice.Text);
    }

    [Fact]
    public void MailThatDidNotChangeRaisesNothing()
    {
        var sampler = new NoticeSampler();
        sampler.Sample(Sample(2), new NoticeSettings(), Now);

        Assert.Empty(sampler.Sample(Sample(2), new NoticeSettings(), Now.AddSeconds(1)));
    }

    [Fact]
    public void AnInboundSessionRaisesOneAndAnOutboundOneDoesNot()
    {
        var sampler = new NoticeSampler();
        sampler.Sample(Sample(), new NoticeSettings(), Now);

        var inbound = sampler.Sample(
            Sample(sessions: [new("W1ABC-9", 2, false)]),
            new NoticeSettings(),
            Now.AddSeconds(1));

        Assert.Equal("W1ABC-9 connected on port 2", Assert.Single(inbound).Text);

        var other = new NoticeSampler();
        other.Sample(Sample(), new NoticeSettings(), Now);

        Assert.Empty(other.Sample(
            Sample(sessions: [new("W4RSW-10", 1, true)]),
            new NoticeSettings(),
            Now.AddSeconds(1)));
    }

    [Fact]
    public void APortGoingDownRaisesOneAndStayingDownRaisesNone()
    {
        var sampler = new NoticeSampler();
        sampler.Sample(Sample(ports: [Up(2)]), new NoticeSettings(), Now);

        var down = sampler.Sample(
            Sample(ports: [Down(2, "no route to host")]), new NoticeSettings(), Now.AddSeconds(1));

        Assert.Equal("Port 2 p2 down: no route to host", Assert.Single(down).Text);

        Assert.Empty(sampler.Sample(
            Sample(ports: [Down(2, "no route to host")]),
            new NoticeSettings(),
            Now.AddMinutes(5)));
    }

    [Fact]
    public void TheSameNoticeIsHeldBackForAFewSeconds()
    {
        var sampler = new NoticeSampler();
        sampler.Sample(Sample(ports: [Up(2)]), new NoticeSettings(), Now);

        // Down, up, down again within seconds: a flapping link.
        sampler.Sample(Sample(ports: [Down(2)]), new NoticeSettings(), Now.AddSeconds(1));
        sampler.Sample(Sample(ports: [Up(2)]), new NoticeSettings(), Now.AddSeconds(2));

        Assert.Empty(sampler.Sample(Sample(ports: [Down(2)]), new NoticeSettings(), Now.AddSeconds(3)));
    }

    [Fact]
    public void AForwardResultRaisesOneOnlyWhenItIsOn()
    {
        var at = Now.AddMinutes(1);
        var result = new RuntimeEvent(at, DiagnosticSeverity.Info, "Node", "Forward to GB7ABC: 3 sent, 1 received");

        var off = new NoticeSampler();
        off.Sample(Sample(), new NoticeSettings(), Now);
        Assert.Empty(off.Sample(Sample(events: [result]), new NoticeSettings(), at));

        var on = new NoticeSampler();
        on.Sample(Sample(), new NoticeSettings { Forward = true }, Now);

        var noticed = on.Sample(
            Sample(events: [result]), new NoticeSettings { Forward = true }, at);

        var notice = Assert.Single(noticed);
        Assert.Equal(NoticeKind.Forward, notice.Kind);
        Assert.Equal("GB7ABC", notice.Subject);
        Assert.Contains("3 sent", notice.Text);
    }

    [Fact]
    public void AFailedForwardIsNamedAsTheNodeWroteIt()
    {
        var at = Now.AddMinutes(1);
        var failed = new RuntimeEvent(at, DiagnosticSeverity.Warning, "Node", "Forward to GB7ABC failed: timeout");

        var sampler = new NoticeSampler();
        sampler.Sample(Sample(), new NoticeSettings { Forward = true }, Now);

        var notice = Assert.Single(sampler.Sample(
            Sample(events: [failed]), new NoticeSettings { Forward = true }, at));

        Assert.Contains("failed: timeout", notice.Text);
    }

    [Fact]
    public void ADisabledKindRaisesNothing()
    {
        var sampler = new NoticeSampler();
        sampler.Sample(Sample(2, ports: [Up(1)]), new NoticeSettings(), Now);

        var settings = new NoticeSettings { NewMail = false, PortDown = false };

        Assert.Empty(sampler.Sample(
            Sample(9, "GB7ABC", ports: [Down(1)]), settings, Now.AddSeconds(1)));
    }
}
