using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

public sealed class TopologyWindowTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 9, 15, 0, 0, TimeSpan.Zero);

    private static TopologyReport Report(TopologyFilter filter)
    {
        var source = new TopologySource(
            "W4RSW-7", "BLUBRD", "EM76",
            [new TopologyNeighbourInput("GB7TST", 1, "2m", 200, null, Now.AddMinutes(-3))],
            [
                new TopologyRouteInput("M0AAA", "NORTH", "GB7TST", 1, "2m", 200, 4, null, null),
                new TopologyRouteInput("M0BBB", "", "GB7TST", 2, "70cm", 120, 5, null, null),
            ],
            [],
            10, 6, false);

        return TopologyView.Build(source, filter, Now);
    }

    [Fact]
    public void TheWindowFillsItselfFromTheReading()
    {
        var vm = new TopologyWindowViewModel(Report);

        Assert.Equal(2, vm.Routes.Count);
        Assert.Equal("W4RSW-7  BLUBRD  EM76", vm.LocalLine);
        Assert.Contains("2 destinations", vm.SummaryLine);
        Assert.True(vm.AnyRoutes);
        Assert.True(vm.AnyNeighbours);
        Assert.False(vm.AnyChanges);
        Assert.Equal("No routing change in the last hour.", vm.ChangesEmpty);
        Assert.False(string.IsNullOrWhiteSpace(vm.UpdatedAt));
    }

    [Fact]
    public void AFilterChangeReadsAgainAndNarrowsTheList()
    {
        var seen = new List<TopologyFilter>();

        var vm = new TopologyWindowViewModel(filter =>
        {
            seen.Add(filter);
            return Report(filter);
        });

        vm.SelectedPort = vm.Ports.Single(p => p.Number == 2);

        Assert.Equal(1, vm.Routes.Count);
        Assert.Equal("M0BBB", vm.Routes[0].Destination);
        Assert.Equal("showing 1 of 2 route(s)", vm.RouteCountLine);

        // The first read is the unfiltered one, so the count line and the port
        // list describe the whole table before the filter is touched.
        Assert.Null(seen[0].Port);
        Assert.Equal(2, seen[^1].Port);
    }

    [Fact]
    public void ThePortListKeepsEveryPortInTheTable()
    {
        var vm = new TopologyWindowViewModel(Report);

        Assert.Contains(vm.Ports, p => p.Number is null);
        Assert.Contains(vm.Ports, p => p.Number == 1);
        Assert.Contains(vm.Ports, p => p.Number == 2);

        // Filtering to one port must not remove the other from the list, or the
        // sysop could not get back to it.
        vm.SelectedPort = vm.Ports.Single(p => p.Number == 2);

        Assert.Contains(vm.Ports, p => p.Number == 1);
        Assert.Equal("M0BBB", Assert.Single(vm.Routes).Destination);
    }

    [Fact]
    public void AQualityFloorThatMatchesNothingShowsTheFilterSentence()
    {
        var vm = new TopologyWindowViewModel(filter =>
        {
            var source = new TopologySource(
                "W4RSW-7", "", "",
                [],
                [new TopologyRouteInput("M0AAA", "", "GB7TST", 1, "2m", 100, 4, null, null)],
                [],
                10, 6, false);

            return TopologyView.Build(source, filter, Now);
        });

        vm.SelectedQuality = vm.Qualities.Single(q => q.MinQuality == 192);

        Assert.Empty(vm.Routes);
        Assert.False(vm.AnyRoutes);
        Assert.Contains("No route matches the filter", vm.RoutesEmpty);
    }

    [Fact]
    public void ClearGoesBackToEverything()
    {
        var vm = new TopologyWindowViewModel(Report);

        vm.Search = "nothing-matches";
        Assert.Empty(vm.Routes);

        vm.ClearFilterCommand.Execute(null);

        Assert.Equal("", vm.Search);
        Assert.Null(vm.SelectedPort?.Number);
        Assert.Equal(0, vm.SelectedQuality?.MinQuality);
        Assert.Equal(2, vm.Routes.Count);
    }
}
