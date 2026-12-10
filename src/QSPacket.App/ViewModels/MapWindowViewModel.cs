using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>One choice in the kind filter. A null kind means every kind.</summary>
public sealed record MapKindChoice(MapKind? Kind, string Label)
{
    public override string ToString() => Label;
}

/// <summary>A point as the canvas draws it: pixels from the top left.</summary>
public sealed record MapDot(string Call, string KindWord, string BrushKey, string ToolTip, double Left, double Top)
{
    public bool IsOwn => BrushKey == "AccentBrush";
}

/// <summary>One grid label, placed at a corner or the middle of the plot.</summary>
public sealed record MapGridLabel(string Text, double Left, double Top);

/// <summary>
/// The map window: a plot of the stations this node can place, and the list of
/// the ones it cannot.
/// <para>
/// The projection is done in Core and the pixels here, so the arithmetic is
/// tested once and the window has no opinion about where a station is. The
/// provider is passed in, so a test can draw a fixed map with no node.
/// </para>
/// </summary>
public sealed partial class MapWindowViewModel : ObservableObject
{
    /// <summary>The canvas edge in pixels. The real window can scale it.</summary>
    public const double CanvasSize = 560;

    private readonly Func<MapFilter, string?, MapResult> _provider;

    public MapWindowViewModel(Func<MapFilter, string?, MapResult> provider)
    {
        _provider = provider ?? throw new ArgumentNullException(nameof(provider));

        Kinds.Add(AllKinds);
        Kinds.Add(new MapKindChoice(MapKind.Neighbour, "Neighbours"));
        Kinds.Add(new MapKindChoice(MapKind.Heard, "Heard"));
        Kinds.Add(new MapKindChoice(MapKind.Aprs, "APRS"));

        SelectedKind = AllKinds;

        Refresh();
    }

    public static MapKindChoice AllKinds { get; } = new(null, "All kinds");

    public ObservableCollection<MapKindChoice> Kinds { get; } = [];

    public ObservableCollection<MapDot> Points { get; } = [];

    public ObservableCollection<MapUnplotted> Unplotted { get; } = [];

    public ObservableCollection<MapGridLabel> GridLabels { get; } = [];

    [ObservableProperty] private MapKindChoice? _selectedKind;

    [ObservableProperty] private bool _showWithoutLocator = true;

    [ObservableProperty] private MapUnplotted? _selectedUnplotted;

    [ObservableProperty] private string _ownLine = "";

    [ObservableProperty] private string _summaryLine = "";

    [ObservableProperty] private string _emptyText = "";

    [ObservableProperty] private string _scaleText = "";

    [ObservableProperty] private string _chosenLine = "";

    [ObservableProperty] private string _aprsNote = "";

    /// <summary>True while the plot holds a station, so an empty list can say why.</summary>
    public bool HasPoints => Points.Count > 0;

    /// <summary>True while a station with no locator is listed.</summary>
    public bool HasUnplotted => Unplotted.Count > 0;

    /// <summary>The last reading, kept so a chosen row can re-mark without asking again.</summary>
    private MapResult? _last;

    partial void OnSelectedKindChanged(MapKindChoice? value) => Refresh();

    partial void OnShowWithoutLocatorChanged(bool value) => Refresh();

    partial void OnSelectedUnplottedChanged(MapUnplotted? value) =>
        ChosenLine = value is null ? "" : value.Text;

    /// <summary>Reads the map again. Called once a second while the window is open.</summary>
    public void Refresh()
    {
        MapFilter filter = new(SelectedKind?.Kind, ShowWithoutLocator);

        MapResult map = _provider(filter, null);

        _last = map;

        // The locator here is the grid square the plot is centred on, which is
        // four characters; saying so keeps it from reading as a cut-off locator.
        OwnLine = map.HasOwn
            ? $"{map.OwnCall}  grid {map.OwnLocator}"
            : (map.OwnCall.Length > 0 ? $"{map.OwnCall}  no locator in Setup" : "No callsign yet.");

        SummaryLine = map.SummaryText;
        EmptyText = map.EmptyText;
        ScaleText = map.ScaleText;

        Points.Clear();
        Unplotted.Clear();
        GridLabels.Clear();

        double scale = (CanvasSize / 2) / Math.Max(1, map.WidthKm / 2);

        foreach (MapPoint point in map.Points)
        {
            Points.Add(new MapDot(
                point.Call,
                point.KindWord,
                BrushKey(point.Kind),
                point.Text,
                Math.Round(CanvasSize / 2 + point.X * scale, 1),
                Math.Round(CanvasSize / 2 - point.Y * scale, 1)));
        }

        foreach (MapUnplotted station in map.Unplotted) Unplotted.Add(station);

        // The grid labels sit at the corners of the plot, where a reader looks
        // for them; the exact pixel is not important, the square is.
        for (int i = 0; i < map.GridLabels.Count; i++)
        {
            GridLabels.Add(PlaceLabel(map.GridLabels[i], i, CanvasSize));
        }

        OnPropertyChanged(nameof(HasPoints));
        OnPropertyChanged(nameof(HasUnplotted));

        AprsNote = Points.Any(p => p.KindWord == "APRS") || SelectedKind?.Kind == MapKind.Aprs
            ? ""
            : "APRS positions appear while the APRS gateway is on and hearing beacons.";
    }

    /// <summary>Clears the filters.</summary>
    [RelayCommand]
    private void ClearFilter()
    {
        SelectedKind = AllKinds;
        ShowWithoutLocator = true;
    }

    /// <summary>Marks a station's point, so the list and the plot agree.</summary>
    public void Choose(string? call)
    {
        if (_last is null || string.IsNullOrWhiteSpace(call)) return;

        MapPoint? point = _last.Points.FirstOrDefault(
            p => string.Equals(p.Call, call, StringComparison.OrdinalIgnoreCase));

        if (point is null) return;

        MapResult remade = _provider(new MapFilter(SelectedKind?.Kind, ShowWithoutLocator), call);

        _last = remade;

        Points.Clear();

        double scale = (CanvasSize / 2) / Math.Max(1, remade.WidthKm / 2);

        foreach (MapPoint p in remade.Points)
        {
            Points.Add(new MapDot(
                p.Call,
                p.KindWord,
                BrushKey(p.Kind),
                p.Text,
                Math.Round(CanvasSize / 2 + p.X * scale, 1),
                Math.Round(CanvasSize / 2 - p.Y * scale, 1)));
        }

        ChosenLine = point.Text;
    }

    /// <summary>The palette brush for a kind, so no colour sits in the view.</summary>
    public static string BrushKey(MapKind kind) => kind switch
    {
        MapKind.Own => "AccentBrush",
        MapKind.Neighbour => "UpBrush",
        MapKind.Aprs => "WarnBrush",
        _ => "TextBrush",
    };

    private static MapGridLabel PlaceLabel(string text, int index, double size)
    {
        (double left, double top) = index switch
        {
            0 => (6, size - 22),
            1 => (size - 44, size - 22),
            2 => (size / 2 - 16, size / 2 - 10),
            3 => (6, 6),
            _ => (size - 44, 6),
        };

        return new MapGridLabel(text, left, top);
    }
}
