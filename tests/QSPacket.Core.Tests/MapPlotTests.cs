using Xunit;
using QSPacket.Core.Node;

namespace QSPacket.Core.Tests;

/// <summary>
/// The map's arithmetic. Distances and bearings can be checked against known
/// squares, so they are: a plot a sysop trusts has to be right, and a wrong
/// bearing sends them looking on the wrong side of the hill.
/// </summary>
public class MapPlotTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("IO91", 51.5, -1.0, "IO91")]
    [InlineData("FN20", 40.5, -75.0, "FN20")]
    [InlineData("AA00", -89.5, -179.0, "AA00")]
    [InlineData("JO62", 52.5, 13.0, "JO62")]
    public void ALocatorGivesTheCentreOfItsSquare(string locator, double lat, double lon, string label)
    {
        Assert.True(MapPlot.TryLocate(locator, out double gotLat, out double gotLon, out string gotLabel));

        Assert.Equal(lat, gotLat, 3);
        Assert.Equal(lon, gotLon, 3);
        Assert.Equal(label, gotLabel);
    }

    [Fact]
    public void AShortLocatorStillHasAPlace()
    {
        Assert.True(MapPlot.TryLocate("io91wm", out double lat, out double lon, out string label));

        Assert.InRange(lat, 51.0, 52.0);
        Assert.InRange(lon, -1.0, 0.0);
        Assert.Equal("IO91", label);
    }

    [Fact]
    public void ALocatorThatIsNotOneIsRefused()
    {
        Assert.False(MapPlot.TryLocate("not a locator", out _, out _, out _));
        Assert.False(MapPlot.TryLocate("", out _, out _, out _));
        Assert.False(MapPlot.TryLocate(null, out _, out _, out _));
    }

    [Fact]
    public void ADueNorthStepIsNorthAndAbout111Km()
    {
        double km = MapPlot.DistanceKm(51.5, -1.0, 52.5, -1.0);

        Assert.InRange(km, 110, 112);
        Assert.Equal(0, MapPlot.BearingDegrees(51.5, -1.0, 52.5, -1.0));
    }

    [Fact]
    public void ADueEastStepIsEastAndNarrowerAtThisLatitude()
    {
        double km = MapPlot.DistanceKm(51.5, -1.0, 51.5, 0.0);

        // One degree of longitude is 111 km times the cosine of the latitude.
        Assert.InRange(km, 68, 70);
        Assert.Equal(90, MapPlot.BearingDegrees(51.5, -1.0, 51.5, 0.0));
    }

    [Theory]
    [InlineData(0, "000 N")]
    [InlineData(45, "045 NE")]
    [InlineData(90, "090 E")]
    [InlineData(225, "225 SW")]
    public void ABearingReadsAsADegreeAndAWord(int bearing, string text)
    {
        Assert.Equal(text, MapPlot.BearingText(bearing));
    }

    [Theory]
    [InlineData(5.25, "5.3 km")]
    [InlineData(53.4, "53 km")]
    [InlineData(0, "0.0 km")]
    public void ADistanceIsShortEnoughToRead(double km, string text)
    {
        Assert.Equal(text, MapPlot.DistanceText(km));
    }

    [Fact]
    public void AStationWithNoLocatorIsListedAndNotPlaced()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [
                new MapStationInput("M0ABC", MapKind.Heard, "IO91WM", Now),
                new MapStationInput("M0XYZ", MapKind.Heard, "", null),
            ],
            MapFilter.All,
            Now);

        Assert.Single(map.Points);
        Assert.Equal("M0ABC", map.Points[0].Call);
        Assert.Single(map.Unplotted);
        Assert.Equal("M0XYZ", map.Unplotted[0].Call);
        Assert.Contains("no locator", map.Unplotted[0].Text);
    }

    [Fact]
    public void AStationWithNoLocatorCanBeLeftOutOfTheList()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [new MapStationInput("M0XYZ", MapKind.Heard, "", null)],
            new MapFilter(null, IncludeWithoutLocator: false),
            Now);

        Assert.Empty(map.Points);
        Assert.Empty(map.Unplotted);
    }

    [Fact]
    public void TheKindFilterLeavesOnlyOneKind()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [
                new MapStationInput("M0ABC", MapKind.Neighbour, "IO91WM", Now),
                new MapStationInput("M0DEF", MapKind.Aprs, "JO01", Now),
            ],
            new MapFilter(MapKind.Aprs, true),
            Now);

        Assert.Single(map.Points);
        Assert.Equal(MapKind.Aprs, map.Points[0].Kind);
        Assert.Equal("APRS", map.Points[0].KindWord);
    }

    [Fact]
    public void RowsAreOrderedByDistance()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [
                new MapStationInput("FAR", MapKind.Heard, "JO01", Now),
                new MapStationInput("NEAR", MapKind.Heard, "IO91WM", Now),
            ],
            MapFilter.All,
            Now);

        Assert.Equal("NEAR", map.Points[0].Call);
        Assert.Equal("FAR", map.Points[1].Call);
        Assert.True(map.Points[0].DistanceKm < map.Points[1].DistanceKm);
    }

    [Fact]
    public void TheChosenCallIsMarked()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [
                new MapStationInput("M0ABC", MapKind.Heard, "IO91WM", Now),
                new MapStationInput("M0DEF", MapKind.Heard, "JO01", Now),
            ],
            MapFilter.All,
            Now,
            highlight: "M0ABC");

        Assert.True(map.Points.Single(p => p.Call == "M0ABC").Highlight);
        Assert.False(map.Points.Single(p => p.Call == "M0DEF").Highlight);
    }

    [Fact]
    public void ANodeWithNoLocatorPlacesNothingAndSaysWhy()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "",
            [new MapStationInput("M0ABC", MapKind.Heard, "IO91WM", Now)],
            MapFilter.All,
            Now);

        Assert.False(map.HasOwn);
        Assert.Empty(map.Points);
        Assert.Single(map.Unplotted);
        Assert.Contains("no locator", map.EmptyText, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AnEmptyNodeSaysSoInWords()
    {
        MapResult map = MapPlot.Build("GB7TST", "IO91", [], MapFilter.All, Now);

        Assert.Empty(map.Points);
        Assert.Contains("Nothing is placed yet", map.EmptyText);
        Assert.Equal("No stations to place.", map.SummaryText);
    }

    [Fact]
    public void TheSummaryCountsBothLists()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [
                new MapStationInput("M0ABC", MapKind.Heard, "IO91WM", Now),
                new MapStationInput("M0XYZ", MapKind.Heard, "", null),
            ],
            MapFilter.All,
            Now);

        Assert.Equal("1 placed, 1 with no locator", map.SummaryText);
    }

    [Theory]
    [InlineData(25, "10 km")]
    [InlineData(50, "20 km")]
    [InlineData(100, "50 km")]
    public void TheScaleBarIsARoundNumber(double extentKm, string text)
    {
        Assert.Equal(text, MapPlot.ScaleText(extentKm));
    }

    [Fact]
    public void ThePlotIsNeverSmallerThanItsMinimum()
    {
        MapResult map = MapPlot.Build("GB7TST", "IO91", [], MapFilter.All, Now);

        Assert.Equal(50, map.WidthKm, 1);
    }

    [Fact]
    public void TheGridIsLabelledRoundTheEdgeAndTheMiddle()
    {
        IReadOnlyList<string> labels = MapPlot.GridLabels(true, 51.5, -1.0, 100);

        Assert.Contains("IO91", labels);
        Assert.True(labels.Count >= 3);
        Assert.All(labels, label => Assert.Equal(4, label.Length));
    }

    [Fact]
    public void AHeardTimeReadsAsAnAge()
    {
        Assert.Equal("heard 5 min ago", MapPlot.HeardText(Now.AddMinutes(-5), Now));
        Assert.Equal("heard 3 h ago", MapPlot.HeardText(Now.AddHours(-3), Now));
        Assert.Equal("heard now", MapPlot.HeardText(Now.AddSeconds(-5), Now));
        Assert.Equal("not in the heard list", MapPlot.HeardText(null, Now));
    }

    [Fact]
    public void TheNodesOwnCallIsNotPlottedTwice()
    {
        MapResult map = MapPlot.Build(
            "GB7TST",
            "IO91",
            [new MapStationInput("gb7tst", MapKind.Heard, "IO91", Now)],
            MapFilter.All,
            Now);

        Assert.Empty(map.Points);
        Assert.Empty(map.Unplotted);
    }
}
