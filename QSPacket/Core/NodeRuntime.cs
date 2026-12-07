using QSPacket.Core;

namespace QSPacket.Core;

public class NodeRuntime : INodeRuntime
{
    public RoutingTable RoutingTable { get; } = new();
    public List<PortStatus> PortStatuses { get; } = new();
    public List<LinkStatus> ActiveLinks { get; } = new();
    public MheardList Mheard { get; } = new();
    public NodeIdentity Identity { get; } = new();
    public List<UserSession> ActiveUsers { get; } = new();
    public SystemStats Stats { get; } = new();
}
