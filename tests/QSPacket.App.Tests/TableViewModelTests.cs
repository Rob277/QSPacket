using QSPacket.App.ViewModels;
using Xunit;



namespace QSPacket.App.Tests;

/// <summary>A row shaped like the real ones, so the table's rules can be checked without a node.</summary>
public sealed record SampleRow(string Call, string Alias, int Quality);

public sealed class TableViewModelTests
{
    private static TableViewModel<SampleRow> Build() => new(
        "Test",
        "Nothing here.",
        r => $"{r.Call} {r.Alias}",
        r => r.Call,
        r => r.Call,
        ["Call", "Alias", "Qual"],
        r => [r.Call, r.Alias, r.Quality.ToString()],
        new Dictionary<string, Func<SampleRow, IComparable?>>
        {
            ["Call"] = r => r.Call,
            ["Qual"] = r => r.Quality,
        });

    private static TableViewModel<SampleRow> Filled(params SampleRow[] rows)
    {
        var table = Build();
        table.SetSource(rows);
        return table;
    }

    private static readonly SampleRow[] Three =
    [
        new("W1ABC", "ALPHA", 190),
        new("K2DEF", "BRAVO", 90),
        new("N3GHI", "", 140),
    ];

    [Fact]
    public void SearchMatchesTheCallsign()
    {
        var table = Filled(Three);

        table.Search = "k2";

        Assert.Single(table.Rows);
        Assert.Equal("K2DEF", table.Rows[0].Call);
    }

    [Fact]
    public void SearchMatchesTheAliasToo()
    {
        var table = Filled(Three);

        table.Search = "bravo";

        Assert.Single(table.Rows);
        Assert.Equal("K2DEF", table.Rows[0].Call);
    }

    [Fact]
    public void SearchIgnoresCaseAndSurroundingSpaces()
    {
        var table = Filled(Three);

        table.Search = "  W1abc  ";

        Assert.Single(table.Rows);
    }

    [Fact]
    public void TheCountSaysHowManyAreHidden()
    {
        var table = Filled(Three);

        Assert.Equal("showing 3 of 3", table.CountText);

        table.Search = "N3";

        Assert.Equal("showing 1 of 3", table.CountText);
    }

    [Fact]
    public void ASearchWithNoMatchLeavesAnEmptyTableWithItsSentence()
    {
        var table = Filled(Three);

        table.Search = "ZZ9";

        Assert.True(table.IsEmpty);
        Assert.Equal("Nothing here.", table.EmptyText);
        Assert.Equal("showing 0 of 3", table.CountText);
    }

    [Fact]
    public void SortingPutsTheSmallestFirst()
    {
        var table = Filled(Three);

        table.SortBy("Qual");

        Assert.Equal(90, table.Rows[0].Quality);
        Assert.Equal(190, table.Rows[^1].Quality);
        Assert.Equal("Qual", table.SortColumn);
        Assert.False(table.SortDescending);
    }

    [Fact]
    public void TheSameColumnAgainReversesTheOrder()
    {
        var table = Filled(Three);

        table.SortBy("Qual");
        table.SortBy("Qual");

        Assert.Equal(190, table.Rows[0].Quality);
        Assert.True(table.SortDescending);
    }

    [Fact]
    public void ANewColumnStartsAscendingAgain()
    {
        var table = Filled(Three);

        table.SortBy("Qual");
        table.SortBy("Qual");
        table.SortBy("Call");

        Assert.Equal("K2DEF", table.Rows[0].Call);
        Assert.False(table.SortDescending);
    }

    [Fact]
    public void AnUnknownColumnChangesNothing()
    {
        var table = Filled(Three);

        table.SortBy("Nonsense");

        Assert.Null(table.SortColumn);
        Assert.Equal("W1ABC", table.Rows[0].Call);
    }

    [Fact]
    public void ClearingTheSearchBringsTheRowsBack()
    {
        var table = Filled(Three);

        table.Search = "K2";
        table.ClearSearch();

        Assert.Equal(3, table.Rows.Count);
    }

    [Fact]
    public void TheSelectionFollowsItsRowThroughARefresh()
    {
        var table = Filled(Three);
        table.Selected = table.Rows[1];

        // A refresh hands over new instances, as the runtime does.
        table.SetSource([new SampleRow("K2DEF", "BRAVO", 95)]);

        Assert.NotNull(table.Selected);
        Assert.Equal("K2DEF", table.Selected!.Call);
        Assert.Equal(95, table.Selected.Quality);
    }

    [Fact]
    public void TheSelectionGoesWhenTheRowDoes()
    {
        var table = Filled(Three);
        table.Selected = table.Rows[1];

        table.SetSource([new SampleRow("W1ABC", "ALPHA", 190)]);

        Assert.Null(table.Selected);
        Assert.False(table.HasSelection);
    }

    [Fact]
    public void TheExportIsCsvWithAHeaderAndOneLinePerVisibleRow()
    {
        var table = Filled(Three);
        table.Search = "W1";

        string[] lines = table.ToText()
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.Equal("Call,Alias,Qual", lines[0]);
        Assert.Equal("W1ABC,ALPHA,190", lines[1]);
    }

    [Fact]
    public void ACopiedRowIsTabSeparatedSoItPastesIntoASpreadsheet()
    {
        var table = Filled(Three);
        table.Selected = table.Rows[0];

        string[] lines = table.SelectedText()
            .Split("\r\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(2, lines.Length);
        Assert.Equal("Call\tAlias\tQual", lines[0]);
        Assert.Equal("W1ABC\tALPHA\t190", lines[1]);
    }

    [Fact]
    public void TheSelectedTextIsEmptyWithNoSelection()
    {
        var table = Filled(Three);

        Assert.Equal("", table.SelectedText());
        Assert.False(table.HasSelection);
    }

    [Fact]
    public void TheSelectedTextCarriesTheHeader()
    {
        var table = Filled(Three);
        table.Selected = table.Rows[2];

        string text = table.SelectedText();

        Assert.StartsWith("Call\tAlias\tQual", text);
        Assert.Contains("N3GHI", text);
    }

}

public sealed class StationPanelTests
{
    [Fact]
    public void AnEmptyPanelKeepsTheSentencesCoreGivesIt()
    {
        var panel = new StationPanelViewModel(
            "W1ABC-7",
            "Licence: General",
            ["Not heard on any port."],
            ["No route names this station."],
            ["No mail for this station."]);

        Assert.Single(panel.Heard);
        Assert.Equal("Not heard on any port.", panel.Heard[0]);
        Assert.Single(panel.Routes);
        Assert.Single(panel.Mail);
    }

    [Fact]
    public void APanelShowsEveryLineItIsGiven()
    {
        var panel = new StationPanelViewModel(
            "W1ABC",
            "Licence: Extra",
            ["KISS W1ABC, 12 frame(s), last 14:05:11, -73 dBm"],
            ["W1ABC via K2DEF, quality 190, KISS, 1 interval(s) old"],
            ["From K2DEF: hello"]);

        Assert.Contains("14:05:11", panel.Heard[0]);
        Assert.Contains("via K2DEF", panel.Routes[0]);
        Assert.Equal("Licence: Extra", panel.Licence);
    }

    [Fact]
    public void DismissingRunsTheOwnersCloseAction()
    {
        var panel = new StationPanelViewModel("W1ABC", "", [], [], []);
        bool closed = false;
        panel.OnClose = () => closed = true;

        panel.DismissCommand.Execute(null);

        Assert.True(closed);
    }
}
