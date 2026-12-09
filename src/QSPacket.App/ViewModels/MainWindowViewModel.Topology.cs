using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;
using QSPacket.Core.Node;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The NET/ROM topology, as a window.
/// <para>
/// A reading of the routing table the node already keeps, plus the routing
/// lines in the runtime log. It changes no route, sends no broadcast and does
/// not touch INP3, so opening it can never put a frame on the air.
/// </para>
/// </summary>
public sealed partial class MainWindowViewModel
{
    /// <summary>Opens the topology window, which refreshes itself.</summary>
    [RelayCommand]
    private void OpenTopology() => WindowRequested?.Invoke(this, "topology");

    /// <summary>
    /// Builds the view's reading from the live node. Called once a second while
    /// the window is open; a node that is not running answers with an empty
    /// table rather than a blank box, because "no routes" is information.
    /// </summary>
    public TopologyReport BuildTopologyReport(TopologyFilter filter)
    {
        QspacketConfig config = Config;

        IReadOnlyList<TopologyRouteInput> routes = [];
        IReadOnlyList<TopologyNeighbourInput> neighbours = [];

        if (_host?.NetRom is { } netRom)
        {
            (routes, neighbours) = netRom.ReadTopology();
        }

        var events = (_host?.Events.Snapshot() ?? [])
            .Select(e => new TopologyEventInput(e.At, e.Message))
            .ToList();

        var source = new TopologySource(
            config.NodeCall,
            config.NodeAlias,
            config.Locator,
            neighbours,
            routes,
            events,
            config.NodesIntervalMinutes,
            config.NetRomObsInit,
            config.Inp3Enabled);

        return TopologyView.Build(source, filter, DateTimeOffset.Now);
    }
}
