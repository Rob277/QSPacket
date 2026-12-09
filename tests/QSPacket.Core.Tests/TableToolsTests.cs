namespace QSPacket.Core.Tests;

using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Tables;
using Xunit;

public class TableToolsTests
{
    private static MheardEntry Heard(string call, string port, int minutesAgo, double? dbm = null, int frames = 1)
    {
        return new MheardEntry
        {
            Call = call,
            PortId = port,
            LastHeard = new DateTimeOffset(2026, 12, 9, 14, 0, 0, TimeSpan.Zero).AddMinutes(-minutesAgo),
            SignalLevelDbm = dbm,
            FrameCount = frames,
        };
    }

    // ------------------------------------------------------------- TableSort

    [Fact]
    public void SortAscendingOrdersByKey()
    {
        int[] rows = [3, 1, 2];
        var sorted = TableSort.Apply(rows, r => r);
        Assert.Equal([1, 2, 3], sorted);
    }

    [Fact]
    public void SortDescendingOrdersByKey()
    {
        int[] rows = [3, 1, 2];
        var sorted = TableSort.Apply(rows, r => r, TableSortDirection.Descending);
        Assert.Equal([3, 2, 1], sorted);
    }

    [Fact]
    public void NoKeyLeavesTheOrderAlone()
    {
        string[] rows = ["b", "a", "c"];
        var sorted = TableSort.Apply(rows, null);
        Assert.Equal(rows, sorted);
    }

    [Fact]
    public void AnEmptyValueSortsLastWhenAscending()
    {
        var rows = new[] { new Row { Key = 5 }, new Row { Key = null }, new Row { Key = 1 } };
        var sorted = TableSort.Apply(rows, r => r.Key);
        Assert.Equal([1, 5, null], sorted.Select(r => r.Key).ToArray());
    }

    [Fact]
    public void AnEmptyValueSortsLastWhenDescending()
    {
        // The point of the rule: a station with no measured signal must not top
        // the list when the sysop sorts strongest first.
        var rows = new[] { new Row { Key = 5 }, new Row { Key = null }, new Row { Key = 1 } };
        var sorted = TableSort.Apply(rows, r => r.Key, TableSortDirection.Descending);
        Assert.Equal([5, 1, null], sorted.Select(r => r.Key).ToArray());
    }

    [Fact]
    public void EqualKeysKeepTheirInputOrder()
    {
        var rows = new[] { new Row { Key = 1 }, new Row { Key = 0 }, new Row { Key = 1 }, new Row { Key = 0 } };
        var sorted = TableSort.Apply(rows, r => r.Key);
        Assert.Equal([0, 0, 1, 1], sorted.Select(r => r.Key).ToArray());
        Assert.Same(rows[1], sorted[0]);
        Assert.Same(rows[3], sorted[1]);
    }

    [Fact]
    public void TheInputListIsNotChanged()
    {
        int[] rows = [3, 1, 2];
        _ = TableSort.Apply(rows, r => r);
        Assert.Equal([3, 1, 2], rows);
    }

    // ---------------------------------------------------------- TableSearch

    [Fact]
    public void SearchFindsACallInEitherCase()
    {
        Assert.True(TableSearch.Matches("w1abc", "W1ABC-7", "VHF1"));
    }

    [Fact]
    public void SearchFindsAnAlias()
    {
        Assert.True(TableSearch.Matches("boston", "W1ABC", "BOSTON:BBS"));
    }

    [Fact]
    public void SearchWithNoNeedleMatchesEveryRow()
    {
        Assert.True(TableSearch.Matches("", "W1ABC", null));
        Assert.True(TableSearch.Matches("   ", "W1ABC"));
        Assert.True(TableSearch.Matches(null, "W1ABC"));
    }

    [Fact]
    public void SearchMissesWhenNoFieldMatches()
    {
        Assert.False(TableSearch.Matches("X9XYZ", "W1ABC", null));
    }

    // ----------------------------------------------------------- TableCount

    [Fact]
    public void TheCountLineNamesBothNumbers()
    {
        Assert.Equal("showing 12 of 340", TableCount.Line(12, 340));
        Assert.Equal("showing 0 of 0", TableCount.Line(0, 0));
    }

    // ---------------------------------------------------------- TableExport

    [Fact]
    public void ClipboardTextIsTabSeparatedWithAHeader()
    {
        string text = TableExport.ClipboardText(
            ["Call", "Port"],
            [new[] { "W1ABC", "VHF1" }, new[] { "W1XYZ", "UHF1" }]);

        Assert.Equal("Call\tPort\r\nW1ABC\tVHF1\r\nW1XYZ\tUHF1", text);
    }

    [Fact]
    public void AClipboardFieldCannotBreakTheColumnsWithATab()
    {
        string text = TableExport.ClipboardText(["Call"], [new[] { "W1A\tBC" }]);
        Assert.Equal("Call\r\nW1A BC", text);
    }

    [Fact]
    public void CsvLeavesAPlainFieldAlone()
    {
        string csv = TableExport.Csv(["Call"], [new[] { "W1ABC" }]);
        Assert.Equal("Call\r\nW1ABC\r\n", csv);
    }

    [Fact]
    public void CsvQuotesAFieldWithAComma()
    {
        string csv = TableExport.Csv(["Comment"], [new[] { "QSL, thanks" }]);
        Assert.Contains("\"QSL, thanks\"", csv);
    }

    [Fact]
    public void CsvDoublesAQuoteInsideAQuotedField()
    {
        string csv = TableExport.Csv(["Comment"], [new[] { "said \"hello\"" }]);
        Assert.Contains("\"said \"\"hello\"\"\"", csv);
    }

    [Fact]
    public void CsvQuotesAFieldWithALineBreak()
    {
        string csv = TableExport.Csv(["Comment"], [new[] { "one\ntwo" }]);
        Assert.Contains("\"one\ntwo\"", csv);
    }

    [Fact]
    public void AnEmptyValueWritesAnEmptyCell()
    {
        string csv = TableExport.Csv(["A", "B"], [new[] { (string)null!, "x" }]);
        Assert.Equal("A,B\r\n,x\r\n", csv);
    }

    // ---------------------------------------------------------- MheardSort

    [Fact]
    public void MheardByRecencyPutsTheNewestFirst()
    {
        var rows = new[] { Heard("W1A", "VHF1", 10), Heard("W1B", "VHF1", 1), Heard("W1C", "VHF1", 5) };
        var sorted = MheardSort.ByRecency(rows);
        Assert.Equal(["W1B", "W1C", "W1A"], sorted.Select(r => r.Call).ToArray());
    }

    [Fact]
    public void MheardBySignalPutsTheStrongestFirstAndTheUnmeasuredLast()
    {
        var rows = new[]
        {
            Heard("W1A", "VHF1", 1, -91),
            Heard("W1B", "VHF1", 1, null),
            Heard("W1C", "VHF1", 1, -73),
        };
        var sorted = MheardSort.BySignal(rows);
        Assert.Equal(["W1C", "W1A", "W1B"], sorted.Select(r => r.Call).ToArray());
    }

    [Fact]
    public void MheardByAgePutsTheShortestWaitFirst()
    {
        var rows = new[] { Heard("W1A", "VHF1", 30), Heard("W1B", "VHF1", 2) };
        var now = new DateTimeOffset(2026, 12, 9, 14, 5, 0, TimeSpan.Zero);
        var sorted = MheardSort.ByAge(rows, now);
        Assert.Equal(["W1B", "W1A"], sorted.Select(r => r.Call).ToArray());
    }

    // ------------------------------------------------------- LicenseTooltip

    [Fact]
    public void TheTooltipNamesTheLicenceClassWhenTheCacheHasIt()
    {
        var record = new LicenseRecord { Callsign = "W1AW", Class = LicenseClass.Extra };
        string tip = LicenseTooltip.From(record);
        Assert.StartsWith("W1AW: ", tip);
        Assert.NotEqual(LicenseTooltip.NotLookedUp, tip);
    }

    [Fact]
    public void TheTooltipSaysSoWhenTheCacheHasNothing()
    {
        Assert.Equal("Not looked up", LicenseTooltip.From(null));
    }

    // --------------------------------------------------------- StationViews

    [Fact]
    public void TheStationViewCollectsHeardRoutesAndMail()
    {
        var heard = new[] { Heard("W1ABC-7", "VHF1", 3, -80, 4) };
        var routes = new[]
        {
            new RouteEntry { DestinationCall = "W1ABC", NeighbourCall = "W1XYZ", Quality = 192, PortId = "VHF1" },
        };

        var view = StationViews.Build("W1ABC-7", heard, routes, ["From W1XYZ: hello"]);

        Assert.Equal("W1ABC", view.Call);
        Assert.Contains("VHF1 W1ABC-7, 4 frame(s)", view.Heard[0]);
        Assert.Contains("-80 dBm", view.Heard[0]);
        Assert.Contains("via W1XYZ, quality 192", view.Routes[0]);
        Assert.Single(view.Mail);
    }

    [Fact]
    public void AStationWithNothingSaysSoInEachSection()
    {
        var view = StationViews.Build("W1ABC", [], [], []);

        Assert.Equal(["Not heard on any port."], view.Heard);
        Assert.Equal(["No route names this station."], view.Routes);
        Assert.Equal(["No mail for this station."], view.Mail);
    }

    [Fact]
    public void ARouteThatCarriesTheStationAsANeighbourStillCounts()
    {
        var routes = new[]
        {
            new RouteEntry { DestinationCall = "W9XYZ", NeighbourCall = "W1ABC", Quality = 100, PortId = "VHF1" },
        };

        var view = StationViews.Build("W1ABC", [], routes, []);
        Assert.Contains("W9XYZ via W1ABC", view.Routes[0]);
    }

    private sealed class Row
    {
        public int? Key { get; init; }
    }
}
