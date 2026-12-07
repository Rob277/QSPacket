namespace QSPacket.Core;

public class RouteEntry
{
    public string DestinationCall { get; set; } = "";
    public string DestinationAlias { get; set; } = "";
    public int Quality { get; set; } = 0;
    public int Port { get; set; }
    public int ObsolescenceCount { get; set; }
    public bool IsFixed { get; set; }
    public bool NoKeepalives { get; set; }
    public DateTime LastHeard { get; set; }
}

public class NodeEntry
{
    public string Callsign { get; set; } = "";
    public string Alias { get; set; } = "";
    public int Quality { get; set; }
    public List<RouteEntry> Routes { get; set; } = new();
}

public class RoutingTable
{
    public Dictionary<string, RouteEntry> Routes { get; } = new();
    public Dictionary<string, NodeEntry> Nodes { get; } = new();

    public void AddRoute(RouteEntry route) { Routes[route.DestinationCall] = route; }
    public void UpdateQuality(string dest, int quality) { if (Routes.ContainsKey(dest)) Routes[dest].Quality = quality; }
    public RouteEntry? FindBestRoute(string destCall) { return Routes.Values.Where(r => r.DestinationCall == destCall).OrderByDescending(r => r.Quality).FirstOrDefault(); }
    public void AgeRoutes() { foreach (var r in Routes.Values) { r.ObsolescenceCount++; } }
    public void ProcessNodesBroadcast(string originCall, string originAlias, int quality, int port) { /* TODO */ }
}

public class PortStatus
{
    public int PortNum { get; set; }
    public string Id { get; set; } = "";
    public string Type { get; set; } = "";
    public string Protocol { get; set; } = "";
    public bool IsActive { get; set; }
    public int Quality { get; set; }
    public int FramesTx { get; set; }
    public int FramesRx { get; set; }
}

public class LinkStatus
{
    public string RemoteCall { get; set; } = "";
    public int Port { get; set; }
    public string State { get; set; } = "";
    public int Quality { get; set; }
    public int FramesOutstanding { get; set; }
}

public class NodeIdentity
{
    public string NodeCall { get; set; } = "";
    public string NodeAlias { get; set; } = "";
    public string Locator { get; set; } = "";
    public string MapComment { get; set; } = "";
    public int TxPowerWatts { get; set; }
    public List<string> Operators { get; set; } = new();
    public string Frequency { get; set; } = "";
}

public class MheardEntry
{
    public string Call { get; set; } = "";
    public int Port { get; set; }
    public DateTime LastHeard { get; set; }
    public int SignalQuality { get; set; }
}

public class MheardList
{
    public List<MheardEntry> Entries { get; } = new();
}

public class UserSession
{
    public string Call { get; set; } = "";
    public int Port { get; set; }
    public DateTime ConnectedAt { get; set; }
    public string Mode { get; set; } = "";
    public string UserRole { get; set; } = "User"; // User, Sysop, Admin
}

public class SystemStats
{
    public int FreeBuffers { get; set; }
    public int TotalBuffers { get; set; }
    public int ActiveCircuits { get; set; }
    public int MaxCircuits { get; set; }
    public long TotalFramesTx { get; set; }
    public long TotalFramesRx { get; set; }
}

public interface INodeRuntime
{
    RoutingTable RoutingTable { get; }
    List<PortStatus> PortStatuses { get; }
    List<LinkStatus> ActiveLinks { get; }
    MheardList Mheard { get; }
    NodeIdentity Identity { get; }
    List<UserSession> ActiveUsers { get; }
    SystemStats Stats { get; }
}
