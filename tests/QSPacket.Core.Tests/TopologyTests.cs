using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

public sealed class TopologyViewTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static TopologyRouteInput Route(
        string destination,
        string neighbour = "GB7TST",
        int port = 1,
        string portId = "2m",
        int quality = 200,
        int obsolescence = 5,
        uint? inp3Ms = null,
        int? hops = null,
        string alias = "") =>
        new(destination, alias, neighbour, port, portId, quality, obsolescence, inp3Ms, hops);

    private static TopologySource Source(
        IReadOnlyList<TopologyRouteInput>? routes = null,
        IReadOnlyList<TopologyNeighbourInput>? neighbours = null,
        IReadOnlyList<TopologyEventInput>? events = null,
        int interval = 10,
        int obsInit = 6,
        bool inp3On = false) =>
        new("W4RSW-7", "BLUBRD", "EM76", neighbours ?? [], routes ?? [], events ?? [], interval, obsInit, inp3On);

    [Fact]
    public void ANeighbourRowNamesItsPortAndItsQuietness()
    {
        var report = TopologyView.Build(
            Source(neighbours: [
                new TopologyNeighbourInput("GB7TST", 2, "70cm", 200, null, Now.AddMinutes(-5)),
                new TopologyNeighbourInput("GB7XYZ", 1, "2m", 150, 340, null),
            ]),
            TopologyFilter.All,
            Now);

        Assert.Equal(2, report.Neighbours.Count);

        // Ordered by port, so the 2m neighbour is first even though it was
        // added second.
        var first = report.Neighbours[0];
        Assert.Equal("GB7XYZ", first.Call);
        Assert.Contains("port 1 (2m)", first.Text);
        Assert.Contains("q 150", first.Text);
        Assert.Contains("340 ms (INP3)", first.Text);

        // Not in the heard list, so it must not claim a time it does not have.
        Assert.Contains("not in the heard list", first.Text);
        Assert.Contains("heard 5 min ago", report.Neighbours[1].Text);
        Assert.Contains("not measured", report.Neighbours[1].Text);
    }

    [Fact]
    public void RoutesAreOrderedByDestinationThenQuality()
    {
        var report = TopologyView.Build(
            Source(routes: [
                Route("M0ZZZ", quality: 100),
                Route("M0AAA", quality: 120),
                Route("M0AAA", neighbour: "GB7ABC", quality: 200),
            ]),
            TopologyFilter.All,
            Now);

        Assert.Equal(["M0AAA", "M0AAA", "M0ZZZ"], report.Routes.Select(r => r.Destination));
        Assert.Equal(200, report.Routes[0].Quality);
        Assert.Equal(120, report.Routes[1].Quality);
    }

    [Fact]
    public void AnInp3RouteShowsItsMeasuredTimeAndABroadcastRouteDoesNot()
    {
        var report = TopologyView.Build(
            Source(routes: [
                Route("M0AAA", inp3Ms: 900, hops: 2),
                Route("M0BBB", quality: 180),
            ]),
            TopologyFilter.All,
            Now);

        TopologyRouteRow inp3 = report.Routes.Single(r => r.Destination == "M0AAA");
        Assert.Equal("INP3", inp3.SourceText);
        Assert.Equal("900 ms", inp3.TimeText);
        Assert.Equal("2 hop(s)", inp3.HopsText);

        TopologyRouteRow broadcast = report.Routes.Single(r => r.Destination == "M0BBB");
        Assert.Equal("broadcast", broadcast.SourceText);
        Assert.Equal("not measured", broadcast.TimeText);

        // Hops are only known from an INP3 metric; a broadcast route must not
        // borrow a number for them.
        Assert.Equal("hops not known", broadcast.HopsText);
    }

    [Fact]
    public void SortingByHopsIsNumericAndAPlainRouteGoesLast()
    {
        var report = TopologyView.Build(
            Source(routes: [
                Route("M0TEN", inp3Ms: 500, hops: 10),
                Route("M0TWO", inp3Ms: 400, hops: 2),
                Route("M0PLAIN", quality: 180),
            ]),
            TopologyFilter.All,
            Now);

        // The grid sorts on SortHops, so 2 must come before 10, and a route with
        // no measured count must not borrow a number.
        var byHops = report.Routes.OrderBy(r => r.SortHops).Select(r => r.Destination);
        Assert.Equal(["M0TWO", "M0TEN", "M0PLAIN"], byHops);
    }

    [Fact]
    public void SortingByExpiryPutsTheRouteDueSoonestFirst()
    {
        var report = TopologyView.Build(
            Source(routes: [
                Route("M0LAST", obsolescence: 6),
                Route("M0SOON", obsolescence: 1),
            ]),
            TopologyFilter.All,
            Now);

        var byExpiry = report.Routes.OrderBy(r => r.SortExpiryMinutes).Select(r => r.Destination);

        Assert.Equal(["M0SOON", "M0LAST"], byExpiry);
        Assert.True(report.Routes.Single(r => r.Destination == "M0SOON").SortExpiryMinutes
                    < report.Routes.Single(r => r.Destination == "M0LAST").SortExpiryMinutes);
    }

    [Theory]
    [InlineData(6, "6 interval(s) left (about 1h 00m)")]
    [InlineData(3, "3 interval(s) left (about 30 min)")]
    public void ExpiryReadsAsIntervalsAndMinutes(int obsolescence, string expected)
    {
        var report = TopologyView.Build(
            Source(routes: [Route("M0AAA", obsolescence: obsolescence)], interval: 10, obsInit: 6),
            TopologyFilter.All,
            Now);

        Assert.Equal(expected, report.Routes[0].ExpiryText);
        Assert.False(report.Routes[0].InObsolescence);
    }

    [Fact]
    public void ARouteWithOneIntervalLeftIsInTheCountdown()
    {
        var report = TopologyView.Build(
            Source(routes: [Route("M0AAA", obsolescence: 1)]),
            TopologyFilter.All,
            Now);

        Assert.True(report.Routes[0].InObsolescence);
        Assert.Contains("1 interval(s) left", report.Routes[0].ExpiryText);
        Assert.Contains("1 route in the expiry countdown", report.SummarySecondLine);
    }

    [Fact]
    public void ARouteAtZeroSaysDueNowAndIsCounted()
    {
        var report = TopologyView.Build(
            Source(routes: [Route("M0AAA", obsolescence: 0)]),
            TopologyFilter.All,
            Now);

        Assert.Equal("due to expire now (0 intervals left)", report.Routes[0].ExpiryText);
        Assert.Contains("already due", report.SummarySecondLine);
    }

    [Fact]
    public void WithNoNodesIntervalThereIsNoExpiryToShow()
    {
        var report = TopologyView.Build(
            Source(routes: [Route("M0AAA")], interval: 0),
            TopologyFilter.All,
            Now);

        Assert.Contains("no expiry", report.Routes[0].ExpiryText);
    }

    [Fact]
    public void ThePortFilterKeepsOnePortAndThePortListStaysWhole()
    {
        var report = TopologyView.Build(
            Source(routes: [
                Route("M0AAA", port: 1),
                Route("M0BBB", port: 2, portId: "70cm"),
            ]),
            new TopologyFilter(2, 0, ""),
            Now);

        Assert.Equal(["M0BBB"], report.Routes.Select(r => r.Destination));

        // The filter offers every port in the table, so a sysop can always get
        // back out of a filter.
        Assert.Equal([1, 2], report.Ports);
        Assert.Equal("showing 1 of 2 route(s)", report.RouteCountLine);
    }

    [Fact]
    public void TheQualityFloorIncludesTheBoundary()
    {
        var source = Source(routes: [
            Route("M0AAA", quality: 120),
            Route("M0BBB", quality: 128),
            Route("M0CCC", quality: 200),
        ]);

        var report = TopologyView.Build(source, new TopologyFilter(null, 128, ""), Now);

        Assert.Equal(["M0BBB", "M0CCC"], report.Routes.Select(r => r.Destination));
    }

    [Fact]
    public void TheSearchMatchesADestinationAnAliasOrANextHop()
    {
        var source = Source(routes: [
            Route("M0AAA", alias: "NORTH"),
            Route("M0BBB", neighbour: "GB7XYZ"),
            Route("M0CCC"),
        ]);

        Assert.Equal(["M0AAA"], TopologyView.Build(source, new TopologyFilter(null, 0, "north"), Now)
            .Routes.Select(r => r.Destination));

        Assert.Equal(["M0BBB"], TopologyView.Build(source, new TopologyFilter(null, 0, "xyz"), Now)
            .Routes.Select(r => r.Destination));
    }

    [Fact]
    public void TheSummaryCountsDestinationsRoutesInp3AndNeighbours()
    {
        var report = TopologyView.Build(
            Source(
                routes: [
                    Route("M0AAA", inp3Ms: 500),
                    Route("M0AAA", neighbour: "GB7ABC", quality: 120),
                    Route("M0BBB"),
                ],
                neighbours: [new TopologyNeighbourInput("GB7TST", 1, "2m", 200, null, Now)],
                inp3On: true),
            TopologyFilter.All,
            Now);

        Assert.Equal("2 destinations, 3 routes, 1 neighbour", report.SummaryLine);
        Assert.Contains("1 learned with INP3", report.SummarySecondLine);
        Assert.DoesNotContain("INP3 is off", report.SummarySecondLine);
    }

    [Fact]
    public void AnEmptyTableSaysWhatToDoAboutIt()
    {
        var report = TopologyView.Build(Source(), TopologyFilter.All, Now);

        Assert.False(report.AnyRoutes);
        Assert.False(report.AnyNeighbours);
        Assert.Contains("route table is empty", report.RoutesEmpty);
        Assert.Contains("No neighbour", report.NeighboursEmpty);

        var bare = TopologyView.Build(TopologySource.Empty, TopologyFilter.All, Now);
        Assert.Contains("no node callsign", bare.LocalLine);
    }

    [Fact]
    public void AFilledTableWithNoMatchSaysTheFilterIsTheReason()
    {
        var report = TopologyView.Build(
            Source(routes: [Route("M0AAA")]),
            new TopologyFilter(null, 0, "nothing-matches"),
            Now);

        Assert.False(report.AnyRoutes);
        Assert.Contains("No route matches the filter", report.RoutesEmpty);
    }

    [Fact]
    public void TheChangeListKeepsRoutingLinesFromTheLastHourNewestFirst()
    {
        var report = TopologyView.Build(
            Source(
                routes: [Route("M0AAA")],
                events: [
                    new TopologyEventInput(Now.AddMinutes(-10), "Route to M0AAA learned via GB7TST."),
                    new TopologyEventInput(Now.AddHours(-2), "Route to M0BBB expired."),
                    new TopologyEventInput(Now.AddMinutes(-5), "Mailbox: 3 messages held."),
                    new TopologyEventInput(Now.AddMinutes(-2), "INP3 probe to GB7ABC timed out."),
                ]),
            TopologyFilter.All,
            Now);

        Assert.Equal(
            ["INP3 probe to GB7ABC timed out.", "Route to M0AAA learned via GB7TST."],
            report.Changes.Select(c => c.Message));
        Assert.StartsWith("14:58:00", report.Changes[0].Text);
        Assert.True(report.AnyRoutes);
    }

    [Fact]
    public void TheChangeListIsCappedAndSaysWhenItIsEmpty()
    {
        var many = Enumerable.Range(0, TopologyView.MaxChanges + 25)
            .Select(i => new TopologyEventInput(Now.AddSeconds(-i), $"Route change {i}."))
            .ToList();

        var capped = TopologyView.Build(Source(routes: [Route("M0AAA")], events: many), TopologyFilter.All, Now);
        Assert.Equal(TopologyView.MaxChanges, capped.Changes.Count);

        var empty = TopologyView.Build(Source(routes: [Route("M0AAA")]), TopologyFilter.All, Now);
        Assert.False(empty.AnyChanges);
        Assert.Equal("No routing change in the last hour.", empty.ChangesEmpty);
    }
}
