using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The toolbar above the tables at first load. It binds to the state's visible
/// table, so the window must have one before any tile is clicked: without it the
/// Find box, the row buttons and the empty sentence all stay hidden.
/// </summary>
public sealed class TableToolbarTests
{
    private static NodeStateViewModel State() => new(new NodeRuntime());

    [Fact]
    public void ATableIsReadyBeforeAnyTileIsClicked()
    {
        var state = State();

        Assert.True(state.HasVisibleTable);
        Assert.Same(state.NodeTable, state.VisibleTable);
    }

    [Fact]
    public void TheReadyTableSaysWhatAnEmptyOneMeans()
    {
        var state = State();

        Assert.True(state.VisibleTable!.IsEmpty);
        Assert.False(string.IsNullOrWhiteSpace(state.VisibleTable.EmptyText));
    }

    [Fact]
    public void ChoosingATileStillMovesTheToolbar()
    {
        var state = State();

        state.ShowTable(3);

        Assert.Same(state.MheardTable, state.VisibleTable);

        // The monitor and the dashboard have no table, so the toolbar hides.
        state.ShowTable(6);
        Assert.False(state.HasVisibleTable);

        state.ShowTable(0);
        Assert.Same(state.NodeTable, state.VisibleTable);
    }

    [Fact]
    public void EveryTableHasAnEmptySentenceAndASortToChoose()
    {
        var state = State();

        IRowTable[] tables =
        [
            state.NodeTable, state.RouteTable, state.LinkTable,
            state.MheardTable, state.UserTable,
        ];

        foreach (IRowTable table in tables)
        {
            Assert.False(string.IsNullOrWhiteSpace(table.EmptyText), table.Name);
            Assert.NotEmpty(table.SortOptions);
        }
    }
}
