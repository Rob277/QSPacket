using System.Collections.ObjectModel;
using System.ComponentModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using QSPacket.Core.Tables;

namespace QSPacket.App.ViewModels;

/// <summary>
/// What the shared toolbar above whichever table is showing needs to know.
/// <para>
/// The five tables hold different row types, so the bar cannot bind to one of
/// them. It binds to this instead: the visible table is handed over as this
/// interface whenever the sysop picks a different tile, and the bar is written
/// once rather than five times.
/// </para>
/// </summary>
public interface IRowTable : INotifyPropertyChanged
{
    /// <summary>The table's name, as the tile calls it.</summary>
    string Name { get; }

    string Search { get; set; }

    string? SortColumn { get; set; }

    bool SortDescending { get; set; }

    IReadOnlyList<string> SortOptions { get; }

    string CountText { get; }

    string EmptyText { get; }

    bool IsEmpty { get; }

    bool HasSelection { get; }

    /// <summary>The selected row's call sign, or an empty string. Used in actions.</summary>
    string SelectedCall { get; }

    void SortBy(string column);

    void ClearSearch();

    /// <summary>The visible rows as CSV, header first.</summary>
    string ToText();

    /// <summary>The selected row as tab-separated text, header first.</summary>
    string SelectedText();
}

/// <summary>
/// One table's view: a search, a sort, and the rows that survive both.
/// <para>
/// Sorting and filtering live here rather than in the grid so that a live node
/// cannot lose them. A grid that sorts itself keeps that sort until the next
/// update replaces the collection, which on a busy node is every few seconds;
/// the sysop's chosen order would quietly disappear. Rebuilding the visible rows
/// from the same rules each time means the order is still theirs afterwards.
/// </para>
/// <para>
/// The rules themselves are in <c>QSPacket.Core.Tables</c>, so the text a table
/// copies and the count it shows read the same as every other table's.
/// </para>
/// </summary>
public sealed partial class TableViewModel<T> : ObservableObject, IRowTable
    where T : class
{
    private readonly List<T> _source = [];
    private readonly Func<T, string> _searchFields;
    private readonly Func<T, string> _keyOf;
    private readonly Func<T, string?> _callOf;
    private readonly Func<T, string[]> _columns;
    private readonly Dictionary<string, Func<T, IComparable?>> _sortKeys;

    public TableViewModel(
        string name,
        string emptyText,
        Func<T, string> searchFields,
        Func<T, string> keyOf,
        Func<T, string?> callOf,
        IReadOnlyList<string> headers,
        Func<T, string[]> columns,
        Dictionary<string, Func<T, IComparable?>> sortKeys)
    {
        Name = name;
        EmptyText = emptyText;
        _searchFields = searchFields;
        _keyOf = keyOf;
        _callOf = callOf;
        _columns = columns;
        _sortKeys = sortKeys;
        Headers = headers;
    }

    public string Name { get; }
    public string EmptyText { get; }
    public IReadOnlyList<string> Headers { get; }

    public ObservableCollection<T> Rows { get; } = [];

    public IReadOnlyList<string> SortOptions => _sortKeys.Keys.ToList();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(IsEmpty))]
    private string _search = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountText), nameof(IsEmpty))]
    private string? _sortColumn;

    [ObservableProperty] private bool _sortDescending;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectedCall))]
    private T? _selected;

    public string CountText => TableCount.Line(Rows.Count, _source.Count);

    public bool IsEmpty => Rows.Count == 0;

    public bool HasSelection => Selected is not null;

    public string SelectedCall => Selected is null ? "" : _callOf(Selected) ?? "";

    partial void OnSearchChanged(string value) => Apply();

    partial void OnSortColumnChanged(string? value) => Apply();

    partial void OnSortDescendingChanged(bool value) => Apply();

    /// <summary>
    /// Replaces the source rows. The selection follows its key, so a refresh
    /// does not close the station panel on someone who is still connected.
    /// </summary>
    public void SetSource(IEnumerable<T> rows)
    {
        // The node tables are refreshed from the node's own threads — a port
        // going down, a session closing. The rows are bound to a grid, so they
        // are replaced on the window's thread; doing it from another thread
        // threw and took the whole process with it.
        if (QSPacket.App.Services.UiDispatch.WindowExists && !Dispatcher.UIThread.CheckAccess())
        {
            QSPacket.App.Services.UiDispatch.Run(() => SetSource(rows));
            return;
        }

        string? selectedKey = Selected is null ? null : _keyOf(Selected);

        _source.Clear();
        _source.AddRange(rows);

        Apply();

        if (selectedKey is null) return;

        Selected = Rows.FirstOrDefault(r => _keyOf(r) == selectedKey);
    }

    /// <summary>
    /// Sorts by a column name. The same column flips the direction, so a second
    /// click on "Qual" is the only way to ask for the weakest routes first.
    /// </summary>
    public void SortBy(string column)
    {
        if (!_sortKeys.ContainsKey(column)) return;

        if (string.Equals(SortColumn, column, StringComparison.Ordinal))
        {
            SortDescending = !SortDescending;
            return;
        }

        SortColumn = column;
        SortDescending = false;
    }

    public void ClearSearch() => Search = "";

    private void Apply()
    {
        IEnumerable<T> rows = _source;

        string search = Search.Trim();
        if (search.Length > 0)
            rows = rows.Where(r => TableSearch.Matches(search, _searchFields(r)));

        if (SortColumn is { } column && _sortKeys.TryGetValue(column, out var key))
        {
            rows = TableSort.Apply(
                rows.ToList(),
                key,
                SortDescending ? TableSortDirection.Descending : TableSortDirection.Ascending);
        }

        var wanted = rows.ToList();

        Rows.Clear();
        foreach (var row in wanted) Rows.Add(row);

        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));

        // The instances come from the runtime, so a row that is still present
        // usually keeps its identity; if it does not, drop the selection rather
        // than show a row that is no longer on screen.
        if (Selected is not null && !wanted.Contains(Selected)) Selected = null;
    }

    public string SelectedText() => Selected is null
        ? ""
        : TableExport.ClipboardText(Headers, [_columns(Selected)]);

    public string ToText() =>
        TableExport.Csv(Headers, Rows.Select(_columns).ToList());
}
