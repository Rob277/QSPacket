using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

public class NodeRuntimeTests
{
    // ------------------------------------------------------------------- ports

    [Fact]
    public void ApplyPortConfig_CreatesPortsAsInactive()
    {
        var runtime = new NodeRuntime();

        runtime.ApplyPortConfig([
            new Core.Config.PortConfig { PortNum = 1, Id = "VHF", Type = "ASYNC", Protocol = "KISS" },
        ]);

        var port = Assert.Single(runtime.Ports);
        Assert.Equal(1, port.PortNum);
        Assert.Equal("VHF", port.Id);
        Assert.False(port.IsActive);
        Assert.NotNull(port.StatusMessage);
    }

    /// <summary>
    /// A config reload must not reset a port's counters: statistics are
    /// cumulative for the life of the process.
    /// </summary>
    [Fact]
    public void ApplyPortConfig_PreservesCountersAcrossAReload()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF" }]);

        runtime.RecordPortTraffic(1, transmitted: true, bytes: 100);
        runtime.RecordPortTraffic(1, transmitted: false, bytes: 50);

        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF renamed" }]);

        var port = Assert.Single(runtime.Ports);
        Assert.Equal(1, port.FramesTx);
        Assert.Equal(1, port.FramesRx);
        Assert.Equal("VHF renamed", port.Id);
    }

    [Fact]
    public void SetPortState_RequiresAReasonWhenGoingDown()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF" }]);

        runtime.SetPortState(1, active: true);
        Assert.True(runtime.FindPort(1)!.IsActive);
        Assert.Null(runtime.FindPort(1)!.StatusMessage);

        runtime.SetPortState(1, active: false);
        Assert.False(runtime.FindPort(1)!.IsActive);
        Assert.NotNull(runtime.FindPort(1)!.StatusMessage);
    }

    [Fact]
    public void SetPortState_WithAReason_ReportsIt()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF" }]);

        runtime.SetPortState(1, active: false, reason: "COM3 not found");

        Assert.Equal("COM3 not found", runtime.FindPort(1)!.StatusMessage);
    }

    [Fact]
    public void RecordPortTraffic_UpdatesCountersAndStats()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF" }]);

        runtime.RecordPortTraffic(1, transmitted: true, bytes: 200);
        runtime.RecordPortTraffic(1, transmitted: false, bytes: 300);

        var port = runtime.FindPort(1)!;
        Assert.Equal(1, port.FramesTx);
        Assert.Equal(200, port.BytesTx);
        Assert.Equal(1, port.FramesRx);
        Assert.Equal(300, port.BytesRx);

        Assert.Equal(1, runtime.Stats.TotalFramesTx);
        Assert.Equal(1, runtime.Stats.TotalFramesRx);
        Assert.Equal(200, runtime.Stats.TotalBytesTx);
        Assert.Equal(300, runtime.Stats.TotalBytesRx);
    }

    [Fact]
    public void RecordPortTraffic_TimestampsEachDirectionSeparately()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF" }]);

        runtime.RecordPortTraffic(1, transmitted: true, bytes: 10);

        var port = runtime.FindPort(1)!;
        Assert.NotNull(port.LastTx);
        Assert.Null(port.LastRx);

        runtime.RecordPortTraffic(1, transmitted: false, bytes: 10);

        Assert.NotNull(port.LastRx);
    }

    [Fact]
    public void RecordPortTraffic_OnUnknownPort_IsIgnored()
    {
        var runtime = new NodeRuntime();
        runtime.RecordPortTraffic(99, transmitted: true, bytes: 10);

        Assert.Equal(0, runtime.Stats.TotalFramesTx);
    }

    // ------------------------------------------------------------------ routes

    [Fact]
    public void RoutingTable_AddsAndFindsRoutes()
    {
        var table = new RoutingTable();

        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ",
            DestinationAlias = "XYZNOD",
            NeighbourCall = "GB7RDG",
            Port = 1,
            Quality = 200,
        });

        Assert.Equal(1, table.NodeCount);
        Assert.Equal(1, table.RouteCount);

        var node = table.FindNode("GB7XYZ");
        Assert.NotNull(node);
        Assert.Equal("XYZNOD", node.Alias);
        Assert.Equal(200, node.Quality);
    }

    [Fact]
    public void RoutingTable_SelectsTheHighestQualityRoute()
    {
        var table = new RoutingTable();

        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7ABC", Port = 2, Quality = 120,
        });
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });

        var best = table.FindBestRoute("GB7XYZ");

        Assert.NotNull(best);
        Assert.Equal("GB7RDG", best.NeighbourCall);
        Assert.Equal(200, best.Quality);
    }

    [Fact]
    public void RoutingTable_UpdatingARoute_ResetsItsObsolescence()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });

        table.AgeRoutes(obsolescenceLimit: 5);
        Assert.Equal(1, table.AllRoutes.First().ObsolescenceCount);

        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });

        Assert.Equal(0, table.AllRoutes.First().ObsolescenceCount);
    }

    [Fact]
    public void RoutingTable_agesOutStaleRoutes()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });

        int dropped = table.AgeRoutes(obsolescenceLimit: 3);

        Assert.Equal(0, dropped);
        Assert.Equal(1, table.NodeCount);

        dropped = table.AgeRoutes(obsolescenceLimit: 3);
        dropped = table.AgeRoutes(obsolescenceLimit: 3);
        dropped = table.AgeRoutes(obsolescenceLimit: 3);

        Assert.Equal(1, dropped);
        Assert.Equal(0, table.NodeCount);
    }

    [Fact]
    public void RoutingTable_KeepsFixedRoutesRegardlessOfAge()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1,
            Quality = 200, IsFixed = true,
        });

        for (int i = 0; i < 20; i++) table.AgeRoutes(obsolescenceLimit: 3);

        Assert.Equal(1, table.NodeCount);
    }

    [Fact]
    public void RoutingTable_RemovesASpecificRoute()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7ABC", Port = 2, Quality = 150,
        });

        bool removed = table.RemoveRoute("GB7XYZ", "GB7RDG", 1);

        Assert.True(removed);
        Assert.Equal(1, table.RouteCount);
        Assert.Equal("GB7ABC", table.FindBestRoute("GB7XYZ")!.NeighbourCall);
    }

    [Fact]
    public void RoutingTable_RemovingTheLastRoute_RemovesTheNode()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });

        table.RemoveRoute("GB7XYZ", "GB7RDG", 1);

        Assert.Equal(0, table.NodeCount);
    }

    [Fact]
    public void RoutingTable_RecomputesBestQualityAfterARouteGoes()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7ABC", Port = 2, Quality = 150,
        });

        Assert.Equal(200, table.FindNode("GB7XYZ")!.Quality);

        table.RemoveRoute("GB7XYZ", "GB7RDG", 1);

        Assert.Equal(150, table.FindNode("GB7XYZ")!.Quality);
    }

    [Fact]
    public void RoutingTable_IgnoresRoutesWithoutADestination()
    {
        var table = new RoutingTable();
        bool changed = table.AddOrUpdateRoute(new RouteEntry { DestinationCall = "" });

        Assert.False(changed);
        Assert.Equal(0, table.NodeCount);
    }

    [Fact]
    public void RoutingTable_IsCaseInsensitiveOnCallsigns()
    {
        var table = new RoutingTable();
        table.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ", NeighbourCall = "GB7RDG", Port = 1, Quality = 200,
        });

        Assert.NotNull(table.FindNode("gb7xyz"));
    }

    // ----------------------------------------------------------------- mheard

    [Fact]
    public void Mheard_RecordsAndUpdates()
    {
        var list = new MheardList();

        list.Record(new MheardEntry { Call = "W1ABC", Port = 1 });
        list.Record(new MheardEntry { Call = "W1ABC", Port = 1 });

        var entry = Assert.Single(list.Entries);
        Assert.Equal(2, entry.FrameCount);
    }

    [Fact]
    public void Mheard_TracksPortsSeparately()
    {
        var list = new MheardList();

        list.Record(new MheardEntry { Call = "W1ABC", Port = 1 });
        list.Record(new MheardEntry { Call = "W1ABC", Port = 2 });

        Assert.Equal(2, list.Count);
    }

    [Fact]
    public void Mheard_KeepsMostRecentFirst()
    {
        var list = new MheardList();

        list.Record(new MheardEntry { Call = "FIRST", Port = 1 });
        list.Record(new MheardEntry { Call = "SECOND", Port = 1 });

        Assert.Equal("SECOND", list.Entries[0].Call);
    }

    [Fact]
    public void Mheard_HonoursCapacity()
    {
        var list = new MheardList { Capacity = 3 };

        for (int i = 0; i < 10; i++)
            list.Record(new MheardEntry { Call = $"CALL{i}", Port = 1 });

        Assert.Equal(3, list.Count);
    }

    [Fact]
    public void Mheard_SearchesByPrefix()
    {
        var list = new MheardList();
        list.Record(new MheardEntry { Call = "W1ABC", Port = 1 });
        list.Record(new MheardEntry { Call = "W1XYZ", Port = 1 });
        list.Record(new MheardEntry { Call = "K2DEF", Port = 1 });

        Assert.Equal(2, list.Search("W1").Count());
        Assert.Single(list.Search("K2"));
        Assert.Empty(list.Search("N9"));
    }

    /// <summary>
    /// Signal level is null when not measured, never zero: the UI must be able
    /// to show "unknown" rather than inventing a reading.
    /// </summary>
    [Fact]
    public void Mheard_LeavesUnmeasuredSignalAsNull()
    {
        var list = new MheardList();
        list.Record(new MheardEntry { Call = "W1ABC", Port = 1 });

        Assert.Null(list.Entries[0].SignalLevelDbm);
        Assert.Null(list.Entries[0].Quality);
    }

    // ------------------------------------------------------------------ links

    [Fact]
    public void Links_AreAddedAndRemoved()
    {
        var runtime = new NodeRuntime();

        runtime.AddOrUpdateLink(new LinkStatus { RemoteCall = "W1ABC", Port = 1, State = "Connected" });
        Assert.Single(runtime.Links);
        Assert.Equal(1, runtime.Stats.ActiveCircuits);

        runtime.RemoveLink("W1ABC", 1);
        Assert.Empty(runtime.Links);
        Assert.Equal(0, runtime.Stats.ActiveCircuits);
    }

    [Fact]
    public void Links_UpdateInPlace()
    {
        var runtime = new NodeRuntime();

        runtime.AddOrUpdateLink(new LinkStatus
        {
            RemoteCall = "W1ABC", Port = 1, State = "Connecting", FramesOutstanding = 3,
        });
        runtime.AddOrUpdateLink(new LinkStatus
        {
            RemoteCall = "W1ABC", Port = 1, State = "Connected", FramesOutstanding = 0,
        });

        var link = Assert.Single(runtime.Links);
        Assert.Equal("Connected", link.State);
        Assert.Equal(0, link.FramesOutstanding);
    }

    // ------------------------------------------------------------------ users

    [Fact]
    public void Users_DefaultToOrdinaryUserRole()
    {
        var runtime = new NodeRuntime();
        runtime.AddUser(new UserSession { Call = "W1ABC", Port = 1 });

        Assert.Equal(UserRole.User, Assert.Single(runtime.Users).Role);
    }

    /// <summary>
    /// Sysop privilege is granted only by the explicit core path. There is no
    /// way for an LLM-driven action or an inbound command to set it.
    /// </summary>
    [Fact]
    public void Sysop_IsGrantedOnlyExplicitly()
    {
        var runtime = new NodeRuntime();
        runtime.AddUser(new UserSession { Call = "W1ABC", Port = 1 });
        runtime.AddUser(new UserSession { Call = "K2DEF", Port = 1 });

        runtime.GrantSysop(1, "W1ABC");

        Assert.Equal(UserRole.Sysop,
            runtime.Users.First(u => u.Call == "W1ABC").Role);
        Assert.Equal(UserRole.User,
            runtime.Users.First(u => u.Call == "K2DEF").Role);
    }

    [Fact]
    public void Users_CanBeRemoved()
    {
        var runtime = new NodeRuntime();
        runtime.AddUser(new UserSession { Call = "W1ABC", Port = 1 });
        runtime.RemoveUser(1, "W1ABC");

        Assert.Empty(runtime.Users);
    }

    // ---------------------------------------------------------------- summary

    [Fact]
    public void Summary_ReportsRealNumbers()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyConfig(new Core.Config.QspacketConfig
        {
            NodeCall = "W4RSW-7",
            Ports =
            [
                new Core.Config.PortConfig { PortNum = 1, Id = "VHF" },
                new Core.Config.PortConfig { PortNum = 2, Id = "HF" },
            ],
        });

        runtime.SetPortState(1, active: true);

        string summary = runtime.Summary();

        Assert.Contains("W4RSW-7", summary);
        Assert.Contains("1/2 ports up", summary);
    }

    [Fact]
    public void ApplyConfig_CopiesIdentity()
    {
        var runtime = new NodeRuntime();

        runtime.ApplyConfig(new Core.Config.QspacketConfig
        {
            NodeCall = "W4RSW-7",
            NodeAlias = "W4RSW",
            Locator = "FN20",
            MapComment = "Test node",
        });

        Assert.Equal("W4RSW-7", runtime.Identity.NodeCall);
        Assert.Equal("W4RSW", runtime.Identity.NodeAlias);
        Assert.Equal("FN20", runtime.Identity.Locator);
        Assert.Equal("Test node", runtime.Identity.MapComment);
    }

    [Fact]
    public void StateChanged_FiresOnPortChanges()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new Core.Config.PortConfig { PortNum = 1, Id = "VHF" }]);

        int fired = 0;
        runtime.StateChanged += (_, _) => fired++;

        runtime.SetPortState(1, active: true);
        runtime.RecordPortTraffic(1, transmitted: true, bytes: 10);

        Assert.Equal(1, fired);
    }
}
