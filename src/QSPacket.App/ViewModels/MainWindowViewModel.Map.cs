using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Aprs;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The map, as a window.
/// <para>
/// A station gets a place only from a locator it really sent or from one the
/// node was told. A heard station carries no locator, so it is listed with "no
/// locator" and not drawn: a point at a guessed place would be worse than no
/// point at all.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Opens the map window, which refreshes itself.</summary>
    [RelayCommand]
    private void OpenMap() => WindowRequested?.Invoke(this, "map");

    /// <summary>Builds the reading the map draws. Called once a second while it is open.</summary>
    public MapResult BuildMapReport(MapFilter filter, string? highlight)
    {
        QspacketConfig config = Config;

        DateTimeOffset now = DateTimeOffset.Now;

        // One row per call sign. An APRS position beats a neighbour row because
        // it is the only one that carries a place; a neighbour beats a plain
        // heard row because it says how the node can reach the station.
        var byCall = new Dictionary<string, MapStationInput>(StringComparer.OrdinalIgnoreCase);

        void Add(MapStationInput station)
        {
            if (string.IsNullOrWhiteSpace(station.Call)) return;

            if (!byCall.TryGetValue(station.Call, out MapStationInput? existing))
            {
                byCall[station.Call] = station;
                return;
            }

            if (Rank(station.Kind) > Rank(existing.Kind)) byCall[station.Call] = station;
        }

        if (_host is { } host)
        {
            foreach (AprsPosition position in host.AprsPositions.Snapshot(DateTimeOffset.UtcNow))
            {
                Add(new MapStationInput(
                    position.Call,
                    MapKind.Aprs,
                    Maidenhead.FromPosition(position.Latitude, position.Longitude),
                    position.At));
            }

            (_, IReadOnlyList<TopologyNeighbourInput> neighbours) = host.NetRom?.ReadTopology()
                ?? ([], []);

            foreach (TopologyNeighbourInput neighbour in neighbours)
                Add(new MapStationInput(neighbour.Call, MapKind.Neighbour, neighbour.PortId == "" ? "" : "", neighbour.LastHeard));

            foreach (MheardEntry heard in host.Mheard.Entries)
                Add(new MapStationInput(heard.Call, MapKind.Heard, "", heard.LastHeard));
        }

        return MapPlot.Build(config.NodeCall, config.Locator, byCall.Values, filter, now, highlight);
    }

    private static int Rank(MapKind kind) => kind switch
    {
        MapKind.Aprs => 3,
        MapKind.Neighbour => 2,
        MapKind.Heard => 1,
        _ => 0,
    };
}
