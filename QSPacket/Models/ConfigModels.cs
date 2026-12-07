namespace QSPacket.Models;

public class QspacketConfig
{
    public List<PortConfig> Ports { get; set; } = new();
    public List<ApplicationConfig> Applications { get; set; } = new();
    public string NodeCall { get; set; } = "";
    public string NodeAlias { get; set; } = "";
    public string Locator { get; set; } = "";
    public string MapComment { get; set; } = "";
    public Dictionary<string, string> GlobalSettings { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<string> UnmappedDirectives { get; set; } = new();

    // Pure RF baseline: all external/IP bridges and telemetry disabled by default
    public bool AprsIsGateEnabled { get; set; } = false;
    public bool InternetGatewayEnabled { get; set; } = false;
    public bool WinlinkRmsEnabled { get; set; } = false;
    public bool DxClusterEnabled { get; set; } = false;
    public bool NodeMapEnabled { get; set; } = false;
    public bool SnmpEnabled { get; set; } = false;
    public bool AxipUdpEnabled { get; set; } = false;
}

public class PortConfig
{
    public int PortNum { get; set; }
    public string Id { get; set; } = "";
    public string Type { get; set; } = "ASYNC";
    public string Protocol { get; set; } = "KISS";
    public string ComPort { get; set; } = "";
    public string IpAddr { get; set; } = "";
    public int? TcpPort { get; set; }
    public int? UdpPort { get; set; }
    public int? Quality { get; set; }
    public int? MaxFrame { get; set; }
    public int? TxDelay { get; set; }
    public int? SlotTime { get; set; }
    public int? Persist { get; set; }
    public string Driver { get; set; } = "";
    public string BaudRate { get; set; } = "9600";
    public List<string> Warnings { get; set; } = new();
    public List<string> UnmappedDirectives { get; set; } = new();
}

public class ApplicationConfig
{
    public int ApplNum { get; set; }
    public string Callsign { get; set; } = "";
    public string Alias { get; set; } = "";
    public List<string> Warnings { get; set; } = new();
    public List<string> UnmappedDirectives { get; set; } = new();
}

// ViewModel helper models
public class PortViewModel
{
    public int PortNum { get; set; }
    public string Id { get; set; } = "";
    public int ProtocolIndex { get; set; } = 0;
    public string ComPort { get; set; } = "";
    public string BaudRate { get; set; } = "9600";
    public int? TcpPort { get; set; }
    public int? Quality { get; set; }
}

public class ApplicationViewModel
{
    public int ApplNum { get; set; }
    public string Callsign { get; set; } = "";
    public string Alias { get; set; } = "";
}
