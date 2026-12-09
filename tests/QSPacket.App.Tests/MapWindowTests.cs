using Xunit;
using QSPacket.App.ViewModels;
using QSPacket.Core.Node;

namespace QSPacket.App.Tests;

/// <summary>
/// The map window's view model, fed with a fixed reading so no node and no
/// radio is needed. What is checked is that the window draws what it is given,
/// passes the sysop's filters through, and says why a plot is empty.
/// </summary>
public class MapWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 12, 0, 0, TimeSpan.Zero);

    private static MapResult Sample(MapFilter filter, string? highlight, bool withStations = true)
    {
        MapStationInput[] stations = withStations
            ?
            [
                new MapStationInput("M0ABC", MapKind.Aprs, "IO91WM", Now),
                new MapStationInput("M0XYZ", MapKind.Heard, "", null),
            ]
            : [];

        return MapPlot.Build("GB7TST", "IO91", stations, filter, Now, highlight);
    }

    [Fact]
    public void TheWindowDrawsWhatTheReadingHolds()
    {
        var vm = new MapWindowViewModel((filter, highlight) => Sample(filter, highlight));

        Assert.Single(vm.Points);
        Assert.Equal("M0ABC", vm.Points[0].Call);
        Assert.Single(vm.Unplotted);
        Assert.Equal("1 placed, 1 with no locator", vm.SummaryLine);
        Assert.Contains("GB7TST", vm.OwnLine);
        Assert.Contains("IO91", vm.OwnLine);
    }

    [Fact]
    public void AnEmptyReadingSaysWhyInTheWindow()
    {
        var vm = new MapWindowViewModel((filter, highlight) => Sample(filter, highlight, withStations: false));

        Assert.Empty(vm.Points);
        Assert.Contains("Nothing is placed yet", vm.EmptyText);
        Assert.Equal("No stations to place.", vm.SummaryLine);
    }

    [Fact]
    public void TheKindFilterIsPassedToTheReading()
    {
        MapFilter? seen = null;

        var vm = new MapWindowViewModel((filter, highlight) =>
        {
            seen = filter;
            return Sample(filter, highlight);
        });

        vm.SelectedKind = vm.Kinds.Single(k => k.Kind == MapKind.Aprs);

        Assert.Equal(MapKind.Aprs, seen!.Kind);
    }

    [Fact]
    public void TheNoLocatorToggleIsPassedToTheReading()
    {
        MapFilter? seen = null;

        var vm = new MapWindowViewModel((filter, highlight) =>
        {
            seen = filter;
            return Sample(filter, highlight);
        });

        vm.ShowWithoutLocator = false;

        Assert.False(seen!.IncludeWithoutLocator);
    }

    [Fact]
    public void PointsLandInsideTheCanvas()
    {
        var vm = new MapWindowViewModel((filter, highlight) => Sample(filter, highlight));

        MapDot dot = vm.Points.Single();

        Assert.InRange(dot.Left, 0, MapWindowViewModel.CanvasSize);
        Assert.InRange(dot.Top, 0, MapWindowViewModel.CanvasSize);

        Assert.All(vm.GridLabels, label =>
        {
            Assert.InRange(label.Left, 0, MapWindowViewModel.CanvasSize);
            Assert.InRange(label.Top, 0, MapWindowViewModel.CanvasSize);
        });
    }

    [Fact]
    public void ChoosingAStationMarksItAndSaysSo()
    {
        string? mark = null;

        var vm = new MapWindowViewModel((filter, highlight) =>
        {
            if (highlight is not null) mark = highlight;
            return Sample(filter, highlight);
        });

        vm.Choose("M0ABC");

        Assert.Equal("M0ABC", mark);
        Assert.Contains("M0ABC", vm.ChosenLine);
        Assert.Contains("APRS", vm.ChosenLine);
    }

    [Fact]
    public void EachKindHasItsOwnPaletteBrush()
    {
        Assert.Equal("AccentBrush", MapWindowViewModel.BrushKey(MapKind.Own));
        Assert.Equal("UpBrush", MapWindowViewModel.BrushKey(MapKind.Neighbour));
        Assert.Equal("WarnBrush", MapWindowViewModel.BrushKey(MapKind.Aprs));
        Assert.Equal("TextBrush", MapWindowViewModel.BrushKey(MapKind.Heard));
    }

    [Fact]
    public void TheAprsNoteAppearsOnlyWhenNothingIsPlotted()
    {
        var withAprs = new MapWindowViewModel((filter, highlight) => Sample(filter, highlight));
        Assert.Equal("", withAprs.AprsNote);

        var without = new MapWindowViewModel((filter, highlight) => Sample(filter, highlight, withStations: false));
        Assert.Contains("APRS gateway", without.AprsNote);
    }

    [Fact]
    public void ClearPutsTheFiltersBack()
    {
        var vm = new MapWindowViewModel((filter, highlight) => Sample(filter, highlight));

        vm.SelectedKind = vm.Kinds.Single(k => k.Kind == MapKind.Heard);
        vm.ShowWithoutLocator = false;

        vm.ClearFilterCommand.Execute(null);

        Assert.Equal(MapWindowViewModel.AllKinds, vm.SelectedKind);
        Assert.True(vm.ShowWithoutLocator);
    }
}
