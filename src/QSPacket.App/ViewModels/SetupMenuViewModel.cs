using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Ports;
using QSPacket.Core.Rms;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The setup menu: the same settings as the wizard, reachable at any time.
/// <para>
/// The wizard exists to get a new node running; this exists to change it
/// afterwards. They edit the same configuration, so a setting cannot be
/// reachable in one and not the other.
/// </para>
/// <para>
/// Apply saves and reloads without closing; OK saves and closes; Cancel
/// discards. The working copy is separate from the live config until one of the
/// first two is pressed, so Cancel genuinely changes nothing.
/// </para>
/// </summary>
public sealed partial class SetupMenuViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    /// <summary>
    /// The configuration this window is editing. It is a copy: the fields on
    /// screen are separate values, and the copy is the only object this window
    /// writes, so no keystroke can reach the live config and Cancel has nothing
    /// to undo. Apply writes the copy to the file; the reload then reads it back.
    /// </summary>
    private readonly QspacketConfig _working;

    public SetupMenuViewModel(MainWindowViewModel main)
    {
        _main = main;
        _working = CopyOf(main.Config);

        NodeCall = _working.NodeCall;
        NodeAlias = _working.NodeAlias;
        Locator = _working.Locator;
        MapComment = _working.MapComment;

        IdleTimeoutMinutes = _working.IdleTimeoutMinutes;
        SysopPassword = _working.SysopPassword;
        ConnectText = _working.ConnectText;

        AprsIsGate = _working.AprsIsGateEnabled;
        WinlinkRms = _working.WinlinkRmsEnabled;
        RmsAccessKey = _working.RmsAccessKey;
        CmsPassword = _working.CmsPassword;
        CmsHost = _working.CmsHost;
        CmsPort = _working.CmsPort.ToString();
        CmsPollMinutes = _working.CmsPollMinutes > 0
            ? _working.CmsPollMinutes.ToString()
            : "0";
        RmsTelnetPort = _working.RmsTelnetPort > 0 ? _working.RmsTelnetPort.ToString() : "";
        RmsTelnetBind = _working.RmsTelnetBind;
        RmsTelnetPassword = _working.RmsTelnetPassword;
        Ardop = _working.ArdopEnabled;
        ArdopCallsign = _working.ArdopCallsign;
        ArdopModem = _working.ArdopModem;
        ArdopCapture = _working.ArdopCapture;
        ArdopPlayback = _working.ArdopPlayback;
        ArdopPtt = _working.ArdopPtt;
        ArdopPttPort = _working.ArdopPttPort;
        ArdopGrid = _working.ArdopGrid;
        ArdopHost = _working.ArdopHost;
        ArdopCommandPort = _working.ArdopCommandPort.ToString();
        ArdopDataPort = _working.ArdopDataPort.ToString();
        ArdopBandwidth = _working.ArdopBandwidth.ToString();
        ArdopBusyBlock = _working.ArdopBusyBlock;
        DxCluster = _working.DxClusterEnabled;
        DxClusterHost = _working.DxClusterHost;
        DxClusterPort = _working.DxClusterPort.ToString();
        NodeMap = _working.NodeMapEnabled;
        Snmp = _working.SnmpEnabled;
        AxipUdp = _working.AxipUdpEnabled;
        Telnet = _working.TelnetEnabled;
        TelnetPort = _working.TelnetPort > 0 ? _working.TelnetPort.ToString() : "";
        TelnetBind = _working.TelnetBind;
        WebPort = _working.WebStatusPort > 0 ? _working.WebStatusPort.ToString() : "";
        WebBind = _working.WebStatusBind;
        WebToken = _working.WebStatusToken;
        AprsIsHost = _working.AprsIsHost;
        AprsIsPort = _working.AprsIsPort.ToString();
        AprsIsFilter = _working.AprsIsFilter;
        AprsRfPort = _working.AprsRfPort > 0 ? _working.AprsRfPort.ToString() : "";
        NodeMapServer = _working.NodeMapServer;
        NodeMapPort = _working.NodeMapPort.ToString();
        NodeMapInterval = _working.NodeMapIntervalMinutes.ToString();
        SnmpPort = _working.SnmpPort.ToString();
        SnmpBind = _working.SnmpBind;
        SnmpCommunity = _working.SnmpCommunity;
        NetRomOnHf = _working.NetRomOnHfEnabled;
        Inp3 = _working.Inp3Enabled;
        NetRomObsInit = _working.NetRomObsInit;
        NetRomObsMin = _working.NetRomObsMin;
        NetRomMinQuality = _working.NetRomMinQuality;
        NetRomMaxNodes = _working.NetRomMaxNodes;
        NetRomNodesPacLen = _working.NetRomNodesPacLen ?? 0;
        StatsRetentionDays = _working.StatisticsRetentionDays;
        NodesIntervalMinutes = _working.NodesIntervalMinutes;

        LlmEnabled = _working.LlmEnabled;
        LlmModelPath = _working.LlmModelPath;
        DireWolfPath = _working.DireWolfPath;

        Ports = new ObservableCollection<PortEditRow>(_working.Ports.Select(PortEditRow.From));
        RefreshValidation();
        RefreshEffectiveValues();

        // Every field is checked as it is typed, so a problem is beside the box
        // that caused it rather than at the bottom of a long window.
        PropertyChanged += (_, _) =>
        {
            if (!_validating) RefreshValidation();
            RefreshDirty();
        };

        Licenses = new LicenseSettingsViewModel(main);
        Models = new AssistantModelsViewModel(main.ConfigPath);
        Theme = new ThemeSettingsViewModel(main);

        // The assistant's model list needs the folder the Models tab uses, so
        // it is built after that view model exists. Selecting a choice writes
        // through to LlmModelPath, which stays the one value that is saved.
        BuildModelChoices();
        SelectChoiceFor(LlmModelPath);

        Models.UseModelRequested += path =>
        {
            LlmModelPath = path;
            SelectChoiceFor(path);
            OnPropertyChanged(nameof(LlmStatus));
        };

        // A file that comes or goes changes the list. If the model in use was the
        // one deleted, the override falls back to Automatic rather than pointing
        // at a file that no longer exists.
        Models.ModelsChanged += removed =>
        {
            if (removed is not null &&
                string.Equals(removed, LlmModelPath.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                LlmModelPath = "";
            }

            BuildModelChoices();
            SelectChoiceFor(LlmModelPath);
            OnPropertyChanged(nameof(LlmStatus));
        };

        Models.SetSelected(LlmModelPath);

        SelectedPort = Ports.FirstOrDefault();

        // The live channels, so a VARA row can say what its modem is doing.
        _live = main.LivePorts;
        if (_live is not null) _live.PortStateChanged += OnLivePortChanged;
        RefreshVaraStates();

        // What the file would say if nothing else changed. Taken last, when
        // every panel this window owns already exists, so opening the window is
        // clean and can close without a question.
        _cleanText = CurrentText();
        IsDirty = false;
    }

    private readonly PortManager? _live;

    /// <summary>Stops the live updates; called when the window closes.</summary>
    public void Close()
    {
        if (_live is not null) _live.PortStateChanged -= OnLivePortChanged;
    }

    private void OnLivePortChanged(object? sender, PortStateChangedEventArgs e) =>
        Dispatcher.UIThread.Post(RefreshVaraStates);

    /// <summary>
    /// Copies each VARA channel's live state onto its row. A port that is not
    /// open has no state to report, so the row stays quiet rather than saying
    /// "down" when the node is simply stopped.
    /// </summary>
    private void RefreshVaraStates()
    {
        foreach (var row in Ports.Where(p => p.UsesVara))
        {
            row.VaraState = _live?.VaraStateText(row.PortNum) ?? "";
        }
    }

    public string ConfigPath => _main.ConfigPath;

    /// <summary>
    /// True shows the settings most sysops never touch: tunnel links, routing
    /// timers, the HF modem, SNMP and the telnet console. Off is Basic, which is
    /// the window a new sysop should meet first.
    /// </summary>
    [ObservableProperty] private bool _showAdvanced;

    // ------------------------------------------------------------- search

    /// <summary>The text typed in the search box.</summary>
    [ObservableProperty] private string _searchText = "";

    /// <summary>Settings that match the search, with the tab each one lives on.</summary>
    public ObservableCollection<SettingHit> SearchResults { get; } = [];

    /// <summary>True while there is something to show under the box.</summary>
    public bool HasSearchResults => SearchResults.Count > 0;

    partial void OnSearchTextChanged(string value) => Search(value);

    /// <summary>
    /// Fills the result list for a search. Case does not matter, and a hit
    /// matches on the label a sysop reads, the directive name in the file, or
    /// the tab name. An empty search clears the list rather than matching all.
    /// </summary>
    public void Search(string text)
    {
        SearchResults.Clear();

        string query = (text ?? "").Trim();

        if (query.Length > 0)
        {
            foreach (var hit in Catalogue)
                if (Contains(hit.Label, query) || Contains(hit.Directive, query) || Contains(hit.Tab, query))
                    SearchResults.Add(hit);
        }

        OnPropertyChanged(nameof(HasSearchResults));
    }

    private static bool Contains(string value, string query) =>
        value.Contains(query, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The real settings of this window, by the label a sysop reads and the
    /// directive the file uses. Kept here rather than read from the XAML so the
    /// matching is testable; tab names are the TabItem headers, and a test
    /// holds the two together.
    /// </summary>
    /// <summary>
    /// The settings as command-palette entries, so Ctrl+K reaches a field by the
    /// name a sysop knows or the directive in the file. Built from the same
    /// catalogue the window's own search uses: one list, two doors.
    /// </summary>
    public static IReadOnlyList<QSPacket.Core.Shell.PaletteItem> PaletteEntries() =>
        Catalogue
            .Where(hit => hit.Directive != "action")
            .Select(hit => QSPacket.Core.Shell.PaletteItem.Setting(hit.Label, hit.Tab, hit.Directive))
            .ToList();

    public static IReadOnlyList<SettingHit> Catalogue =>
    [
        new("Node callsign", "NODECALL", "Station"),
        new("Node alias", "NODEALIAS", "Station"),
        new("Locator", "LOCATOR", "Station"),
        new("Description", "MAPCOMMENT", "Station"),
        new("Idle timeout", "IDLETIMEOUTMINUTES", "Station"),
        new("Sysop password", "SYSOPPASSWORD", "Station"),
        new("Connect text", "CONNECTTEXT", "Station"),
        // The Start tab is actions, not settings in the file, so it has no
        // directive to search for; the label is the only name it has.
        new("Starting points", "action", "Start"),
        new("Import a BPQ configuration", "action", "Start"),
        new("Dire Wolf program", "DIREWOLFPATH", "Ports"),
        new("Port name", "ID", "Ports"),
        new("Serial port", "COMPORT", "Ports"),
        new("Baud rate", "SPEED", "Ports"),
        new("Modem address", "IPADDR", "Ports"),
        new("Modem port", "TCPPORT", "Ports"),
        new("UDP port", "UDPPORT", "Ports"),
        new("Audio device", "AUDIODEVICE", "Ports"),
        new("Modem speed", "MODEMSPEED", "Ports"),
        new("PTT method", "PTTMETHOD", "Ports"),
        new("PTT serial port", "PTTPORT", "Ports"),
        new("GPIO pin", "PTTGPIO", "Ports"),
        new("FX.25 transmit", "FX25TX", "Ports"),
        new("IL2P transmit", "IL2PTX", "Ports"),
        new("VARA modem program", "VARAPROGRAM", "Ports"),
        new("VARA data port", "VARADATAPORT", "Ports"),
        new("VARA role", "VARAROLE", "Ports"),
        new("Band", "BAND", "Ports"),
        new("Allow restricted licence classes", "ALLOWRESTRICTEDCLASSES", "Ports"),
        new("Always allow", "ALLOWCALLS", "Ports"),
        new("Always deny", "DENYCALLS", "Ports"),
        new("NET/ROM quality", "QUALITY", "Ports"),
        new("TX delay", "TXDELAY", "Ports"),
        new("Slot time", "SLOTTIME", "Ports"),
        new("Persistence", "PERSIST", "Ports"),
        new("Beacon", "BEACON", "Beacons"),
        new("Beacon text", "BEACONTEXT", "Beacons"),
        new("Beacon interval", "BEACONINTERVAL", "Beacons"),
        new("Radio group", "BEACONRADIO", "Beacons"),
        new("APRS-IS gateway", "APRSISGATE", "Network"),
        new("APRS-IS server", "APRSISHOST", "Network"),
        new("APRS-IS port", "APRSISNETPORT", "Network"),
        new("APRS-IS filter", "APRSISFILTER", "Network"),
        new("APRS radio port", "APRSISRFPORT", "Network"),
        new("Winlink RMS", "WINLINKRMS", "Network"),
        new("Winlink API access key", "RMSACCESSKEY", "Network"),
        new("Winlink account password", "CMSPASSWORD", "Network"),
        new("CMS host", "CMSHOST", "Network"),
        new("CMS port", "CMSPORT", "Network"),
        new("CMS poll interval", "CMSPOLL", "Network"),
        new("Winlink telnet P2P port", "RMSTELNETPORT", "Network"),
        new("Winlink telnet P2P address", "RMSTELNETBIND", "Network"),
        new("Winlink telnet P2P password", "RMSTELNETPASSWORD", "Network"),
        new("Status page port", "WEBPORT", "Network"),
        new("Status page address", "WEBBIND", "Network"),
        new("Status page token", "WEBTOKEN", "Network"),
        new("Winlink HF (ARDOP)", "ARDOPENABLED", "Network"),
        new("HF gateway callsign", "ARDOPCALL", "Network"),
        new("ARDOP modem", "ARDOPMODEM", "Network"),
        new("Capture device", "ARDOPCAPTURE", "Network"),
        new("Playback device", "ARDOPPLAYBACK", "Network"),
        new("ARDOP PTT", "ARDOPPTT", "Network"),
        new("ARDOP PTT serial port", "ARDOPPTTPORT", "Network"),
        new("ARDOP locator", "ARDOPGRID", "Network"),
        new("ARDOP host", "ARDOPHOST", "Network"),
        new("ARDOP command port", "ARDOPCMDPORT", "Network"),
        new("ARDOP data port", "ARDOPDATAPORT", "Network"),
        new("ARQ bandwidth", "ARDOPBW", "Network"),
        new("Wait while the channel is busy", "ARDOPBUSYBLOCK", "Network"),
        new("DX cluster", "DXCLUSTER", "Network"),
        new("DX cluster host", "DXCLUSTERHOST", "Network"),
        new("DX cluster port", "DXCLUSTERPORT", "Network"),
        new("Node map registration", "NODEMAP", "Network"),
        new("Node map server", "NODEMAPSERVER", "Network"),
        new("Node map port", "NODEMAPPORT", "Network"),
        new("Node map interval", "NODEMAPINTERVAL", "Network"),
        new("SNMP counters", "SNMP", "Network"),
        new("SNMP port", "SNMPPORT", "Network"),
        new("SNMP address", "SNMPBIND", "Network"),
        new("SNMP community", "SNMPCOMMUNITY", "Network"),
        new("AXIP/AXUDP tunnelling", "AXIPUDP", "Network"),
        new("Telnet console", "TELNET", "Network"),
        new("Telnet console port", "TELNETPORT", "Network"),
        new("Telnet console address", "TELNETBIND", "Network"),
        new("Run NET/ROM on HF ports", "NETROMONHF", "Network"),
        new("INP3 routing", "INP3", "Network"),
        new("Route freshness", "OBSINIT", "Network"),
        new("When a route stops being advertised", "OBSMIN", "Network"),
        new("Worst route quality kept", "MINQUAL", "Network"),
        new("Routing table size", "MAXNODES", "Network"),
        new("NODES broadcast length", "NODESPACLEN", "Network"),
        new("NODES broadcast interval", "NODESINTERVAL", "Network"),
        new("Statistics retention", "STATSRETENTION", "Network"),
        new("Callsign database mode", "CALLSIGNDBMODE", "Callsigns"),
        new("Look up unknown callsigns", "CALLSIGNDBLOOKUP", "Callsigns"),
        new("Licence refresh interval", "CALLSIGNDBREFRESH", "Callsigns"),
        new("Enable the assistant", "LLMENABLED", "Models"),
        new("Model to use", "LLMMODEL", "Models"),
        new("Theme", "THEME", "Theme"),
    ];

    // ---------------------------------------------------- effective values

    /// <summary>
    /// What the node will use where a box is blank, in one block: the
    /// addresses and ports a sysop would otherwise have to find in the parser.
    /// Read from the working copy, which is what Apply writes.
    /// </summary>
    public string EffectiveValues { get; private set; } = "";

    /// <summary>
    /// Rebuilds the effective-value lines from the working copy's own fallbacks.
    /// Called at open and after Apply, so the panel never describes a file that
    /// has not been written yet.
    /// </summary>
    public void RefreshEffectiveValues()
    {
        var lines = new List<string>();

        lines.Add(Telnet && _working.TelnetPort > 0
            ? $"Telnet console: {Where(_working.TelnetBind, "127.0.0.1", _working.TelnetPort)}"
            : "Telnet console: off");

        lines.Add(Snmp && _working.SnmpPort > 0
            ? $"SNMP: {Where(_working.SnmpBind, "127.0.0.1", _working.SnmpPort)}, " +
              $"community {(SnmpCommunity.Trim().Length > 0 ? SnmpCommunity.Trim() : "public")}"
            : "SNMP: off");

        lines.Add($"Winlink CMS: {(_working.CmsHost.Length > 0 ? _working.CmsHost : "cms.winlink.org")}" +
                  $":{(_working.CmsPort > 0 ? _working.CmsPort : 8772)}");

        lines.Add(_working.RmsTelnetPort > 0
            ? $"Winlink telnet P2P: {Where(_working.RmsTelnetBind, "127.0.0.1", _working.RmsTelnetPort)}"
            : "Winlink telnet P2P: off");

        int.TryParse(WebPort.Trim(), out int webPagePort);
        lines.Add(webPagePort > 0
            ? $"Status page: {QSPacket.Core.Internet.WebStatusServer.Url(WebBind, webPagePort)}"
            : "Status page: off");

        lines.Add($"ARDOP modem ({(_working.ArdopModem.Length > 0 ? _working.ArdopModem : "EXTERNAL")}): " +
                  $"{(_working.ArdopHost.Length > 0 ? _working.ArdopHost : "127.0.0.1")}" +
                  $":{(_working.ArdopCommandPort > 0 ? _working.ArdopCommandPort : 8515)}" +
                  $" and {(_working.ArdopDataPort > 0 ? _working.ArdopDataPort : 8516)}");

        lines.Add("A blank address means 127.0.0.1. A blank or 0 port means the listener is off.");

        EffectiveValues = string.Join("\n", lines);
        OnPropertyChanged(nameof(EffectiveValues));
    }

    private static string Where(string bind, string fallback, int port) =>
        $"{(bind.Trim().Length > 0 ? bind.Trim() : fallback)}:{port}";

    /// <summary>The Callsigns tab: database mode, import and download.</summary>
    public LicenseSettingsViewModel Licenses { get; }

    /// <summary>The Models tab: the catalogue, grouped by hardware tier.</summary>
    public AssistantModelsViewModel Models { get; }

    /// <summary>The Theme tab: the window's colours.</summary>
    public ThemeSettingsViewModel Theme { get; }

    /// <summary>
    /// The section on screen. The list on the left and a search result both set
    /// it, so there is one answer to "which section is open".
    /// </summary>
    [ObservableProperty] private string _selectedSection = "Station";

    // ------------------------------------------------------------- station

    [ObservableProperty] private string _nodeCall = "";
    [ObservableProperty] private string _nodeAlias = "";
    [ObservableProperty] private string _locator = "";
    [ObservableProperty] private string _mapComment = "";

    [ObservableProperty] private int _idleTimeoutMinutes = 15;
    [ObservableProperty] private string _sysopPassword = "";

    /// <summary>Shows the sysop password on purpose, for reading it back aloud.</summary>
    [ObservableProperty] private bool _showSysopPassword;
    [ObservableProperty] private string _connectText = "";

    // -------------------------------------------------------------- ports

    public ObservableCollection<PortEditRow> Ports { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPort))]
    private PortEditRow? _selectedPort;

    public bool HasSelectedPort => SelectedPort is not null;

    [RelayCommand]
    private void AddPort()
    {
        int next = Ports.Count == 0 ? 1 : Ports.Max(p => p.PortNum) + 1;
        var row = PortEditRow.New(next);
        Ports.Add(row);
        SelectedPort = row;
    }

    /// <summary>What the last port block export or import did, for the window.</summary>
    [ObservableProperty] private string _portBlockMessage = "";

    /// <summary>
    /// The saved settings of one port as a block file, or empty when that port
    /// has none yet. Taken from the file: the block is what the node runs, not
    /// what a half-typed form says.
    /// </summary>
    public string ExportPortBlock(int portNum)
    {
        try
        {
            if (!File.Exists(ConfigPath)) return "";

            return QSPacket.Core.Config.PortBlock.Export(File.ReadAllText(ConfigPath), portNum);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

    /// <summary>
    /// Stages one port block in the working copy, replacing the port with the
    /// same number. Nothing is written here: the normal Apply path saves it, as
    /// it saves every other edit in this window, so an import cannot save edits
    /// the sysop has not applied.
    /// </summary>
    public string ImportPortBlock(string text)
    {
        int? number = QSPacket.Core.Config.PortBlock.PortNumber(text);

        if (number is null)
            return "That file does not describe a port, so nothing was changed.";

        var parser = new ConfigParser();
        QspacketConfig staged = parser.Parse(
            QSPacket.Core.Config.PortBlock.Replace(parser.Serialize(_working), text));

        PortConfig? imported = staged.Ports.FirstOrDefault(p => p.PortNum == number);

        if (imported is null)
            return $"The block names port {number} but could not be read, so nothing was changed.";

        int index = _working.Ports.FindIndex(p => p.PortNum == number);
        if (index >= 0) _working.Ports[index] = imported;
        else _working.Ports.Add(imported);

        var row = PortEditRow.From(imported);

        int rowIndex = -1;
        for (int i = 0; i < Ports.Count; i++)
            if (Ports[i].PortNum == number) { rowIndex = i; break; }

        if (rowIndex >= 0) Ports[rowIndex] = row;
        else Ports.Add(row);

        SelectedPort = row;
        RefreshValidation();
        RefreshDirty();

        return $"Port {number} is on screen. Press Apply to save it.";
    }

    [RelayCommand]
    private void RemovePort()
    {
        if (SelectedPort is null) return;
        int index = Ports.IndexOf(SelectedPort);
        Ports.Remove(SelectedPort);
        SelectedPort = Ports.Count > 0 ? Ports[Math.Min(index, Ports.Count - 1)] : null;
    }

    // ------------------------------------------------------------ network

    [ObservableProperty] private bool _aprsIsGate;
    [ObservableProperty] private bool _winlinkRms;

    /// <summary>Winlink CMS access key, empty until Winlink issues one.</summary>
    [ObservableProperty] private string _rmsAccessKey = "";

    /// <summary>The gateway account's Winlink password, used by the CMS relay.</summary>
    [ObservableProperty] private string _cmsPassword = "";

    /// <summary>CMS host for the relay. cms.winlink.org by default.</summary>
    [ObservableProperty] private string _cmsHost = "cms.winlink.org";

    [ObservableProperty] private string _cmsPort = "8772";

    /// <summary>Minutes between CMS exchanges; 0 leaves the relay off.</summary>
    [ObservableProperty] private string _cmsPollMinutes = "0";

    /// <summary>TCP port for Winlink P2P telnet sessions, empty or 0 for off.</summary>
    [ObservableProperty] private string _rmsTelnetPort = "";

    /// <summary>Address the telnet listener binds to.</summary>
    [ObservableProperty] private string _rmsTelnetBind = "127.0.0.1";

    /// <summary>Password Pat's telnet handshake expects, empty for any caller.</summary>
    [ObservableProperty] private string _rmsTelnetPassword = "";

    /// <summary>TCP port for the telnet console, empty or 0 for off.</summary>
    [ObservableProperty] private string _telnetPort = "";

    /// <summary>Address the telnet console binds to.</summary>
    [ObservableProperty] private string _telnetBind = "127.0.0.1";

    /// <summary>TCP port for the read-only status page, empty or 0 for off.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WebPageUrl))]
    [NotifyPropertyChangedFor(nameof(CanOpenWebPage))]
    private string _webPort = "";

    /// <summary>Address the status page binds to. Loopback unless changed.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WebPageUrl))]
    private string _webBind = "127.0.0.1";

    /// <summary>The token a caller sends when the page answers beyond loopback.</summary>
    [ObservableProperty] private string _webToken = "";

    /// <summary>APRS-IS server the gateway logs in to.</summary>
    [ObservableProperty] private string _aprsIsHost = "rotate.aprs2.net";

    /// <summary>APRS-IS server port.</summary>
    [ObservableProperty] private string _aprsIsPort = "14580";

    /// <summary>Optional server-side filter, e.g. r/51.5/-0.1/200.</summary>
    [ObservableProperty] private string _aprsIsFilter = "";

    /// <summary>The radio port APRS is gated on; empty means no port.</summary>
    [ObservableProperty] private string _aprsRfPort = "";

    /// <summary>Node map server host.</summary>
    [ObservableProperty] private string _nodeMapServer = "update.g8bpq.net";

    /// <summary>Node map UDP port.</summary>
    [ObservableProperty] private string _nodeMapPort = "81";

    /// <summary>Minutes between node map reports.</summary>
    [ObservableProperty] private string _nodeMapInterval = "15";

    /// <summary>SNMP agent UDP port.</summary>
    [ObservableProperty] private string _snmpPort = "161";

    /// <summary>Address the SNMP agent binds to.</summary>
    [ObservableProperty] private string _snmpBind = "127.0.0.1";

    /// <summary>Read community; empty makes the agent refuse to start.</summary>
    [ObservableProperty] private string _snmpCommunity = "public";

    /// <summary>Winlink on HF through ARDOP, with an external ardopcf modem.</summary>
    [ObservableProperty] private bool _ardop;

    /// <summary>The callsign the HF gateway answers on, usually the RMS call with -10.</summary>
    [ObservableProperty] private string _ardopCallsign = "";

    /// <summary>EXTERNAL for ardopcf, INTERNAL for this program's own modem.</summary>
    [ObservableProperty] private string _ardopModem = "EXTERNAL";

    /// <summary>Capture device for the internal modem: an index or part of its name.</summary>
    [ObservableProperty] private string _ardopCapture = "0";

    /// <summary>Playback device for the internal modem: an index or part of its name.</summary>
    [ObservableProperty] private string _ardopPlayback = "0";

    /// <summary>VOX, or a serial RTS/DTR keying line, for the internal modem.</summary>
    [ObservableProperty] private string _ardopPtt = "VOX";

    /// <summary>The serial port carrying RTS or DTR, such as COM3.</summary>
    [ObservableProperty] private string _ardopPttPort = "";

    /// <summary>Maidenhead locator sent in ARDOP ID frames; optional.</summary>
    [ObservableProperty] private string _ardopGrid = "";

    /// <summary>Where ardopcf listens. Loopback when it runs on this computer.</summary>
    [ObservableProperty] private string _ardopHost = "127.0.0.1";

    [ObservableProperty] private string _ardopCommandPort = "8515";
    [ObservableProperty] private string _ardopDataPort = "8516";

    /// <summary>ARQ bandwidth in Hz: 200, 500, 1000 or 2000.</summary>
    [ObservableProperty] private string _ardopBandwidth = "2000";

    /// <summary>Do not transmit over a channel the modem hears as busy.</summary>
    [ObservableProperty] private bool _ardopBusyBlock = true;

    [ObservableProperty] private bool _dxCluster;

    /// <summary>The cluster the DX application connects to.</summary>
    [ObservableProperty] private string _dxClusterHost = "";
    [ObservableProperty] private string _dxClusterPort = "7373";
    [ObservableProperty] private bool _nodeMap;
    [ObservableProperty] private bool _snmp;
    [ObservableProperty] private bool _axipUdp;
    [ObservableProperty] private bool _telnet;
    [ObservableProperty] private bool _netRomOnHf;
    [ObservableProperty] private bool _inp3;

    // NET/ROM routing tuning. These were file-only settings until now: OBSINIT,
    // OBSMIN and MINQUAL decide how long a route lives and how poor a route is
    // still kept, so a new sysop needs them in front of them, under Advanced.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetRomTuningWarning))]
    [NotifyPropertyChangedFor(nameof(HasNetRomTuningWarning))]
    private int _netRomObsInit = 6;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NetRomTuningWarning))]
    [NotifyPropertyChangedFor(nameof(HasNetRomTuningWarning))]
    private int _netRomObsMin = 4;

    [ObservableProperty] private int _netRomMinQuality;
    [ObservableProperty] private int _netRomMaxNodes = 1024;

    /// <summary>NODESPACLEN: the most octets of NODES information. Zero means the default.</summary>
    [ObservableProperty] private int _netRomNodesPacLen;

    /// <summary>NODESINTERVAL: minutes between NODES broadcasts.</summary>
    [ObservableProperty] private int _nodesIntervalMinutes = 30;

    /// <summary>How many days of statistics are kept. Zero keeps today only.</summary>
    [ObservableProperty] private int _statsRetentionDays = QSPacket.Core.Node.StatisticsLimits.DefaultRetentionDays;

    /// <summary>
    /// Set when OBSMIN is above OBSINIT. A route refreshed by a NODES broadcast
    /// starts at OBSINIT, so it would never reach OBSMIN and so would never be
    /// advertised to neighbours, and the node would look silent to them.
    /// </summary>
    public string NetRomTuningWarning => NetRomObsMin > NetRomObsInit
        ? "OBSMIN is above OBSINIT, so no learned route would ever be advertised. Set OBSMIN at or below OBSINIT."
        : "";

    public bool HasNetRomTuningWarning => NetRomTuningWarning.Length > 0;

    public string NetRomOnHfWarning => NetRomOnHf
        ? "Not generally advised on HF: NET/ROM broadcasts its NODES table regularly, which " +
          "occupies a narrow, shared band and is slow for everyone. Leave this off and run " +
          "NET/ROM on VHF/UHF unless you have a reason."
        : "Not generally advised on HF: NET/ROM broadcasts its NODES table regularly, which costs " +
          "air time on a narrow band shared with distant stations.";

    partial void OnNetRomOnHfChanged(bool value) => OnPropertyChanged(nameof(NetRomOnHfWarning));

    // ---------------------------------------------------------- callsigns

    // The database settings live on LicenseSettingsViewModel, which owns the
    // import and download operations as well as the mode. It is applied from
    // ApplyToConfig below so there is one place that writes configuration.

    // ----------------------------------------------------------- assistant

    [ObservableProperty] private bool _llmEnabled;
    [ObservableProperty] private string _llmModelPath = "";

    /// <summary>
    /// The models offered for the assistant, from the catalogue and from the
    /// models folder, plus the two escape hatches a catalogue cannot cover:
    /// a GGUF the sysop already has, and a remote OpenAI-compatible endpoint.
    /// </summary>
    public ObservableCollection<ModelChoice> ModelChoices { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsModelPathField))]
    private ModelChoice? _selectedModelChoice;

    /// <summary>True for the two choices that need somewhere to type a path or URL.</summary>
    public bool ShowsModelPathField =>
        SelectedModelChoice?.Kind is ModelChoiceKind.Custom or ModelChoiceKind.Remote;

    /// <summary>Set while the initial choice is being restored, so nothing is rewritten.</summary>
    private bool _restoringChoice;

    /// <summary>Set by the window, so "Browse…" can open a file picker.</summary>
    public Func<PickerRequest, Task<string?>>? RequestPathAsync { get; set; }

    [RelayCommand]
    private async Task BrowseForModelAsync()
    {
        if (RequestPathAsync is null) return;

        string? picked = await RequestPathAsync(new PickerRequest
        {
            Title = "Choose a model file",
            Placeholder = "*.gguf",
        });

        if (picked is null) return;

        _restoringChoice = true;
        LlmModelPath = picked;
        SelectedModelChoice = ModelChoices.FirstOrDefault(c => c.Kind == ModelChoiceKind.Custom);
        _restoringChoice = false;

        OnPropertyChanged(nameof(LlmStatus));
    }

    /// <summary>
    /// Rebuilds the list from the catalogue and from whatever is in the models
    /// folder. An entry that is not installed is still listed, so the choice
    /// exists before the download; the status line then says it is missing,
    /// which is a truthful answer rather than a hidden option.
    /// </summary>
    private void BuildModelChoices()
    {
        ModelChoices.Clear();
        ModelChoices.Add(new ModelChoice
        {
            Kind = ModelChoiceKind.Automatic,
            Label = "Automatic — use the installed model",
        });

        foreach (var entry in ModelCatalog.Entries)
        {
            bool installed = File.Exists(Path.Combine(Models.ModelsFolder, entry.FileName));
            ModelChoices.Add(new ModelChoice
            {
                Kind = ModelChoiceKind.Catalogued,
                FileName = entry.FileName,
                Label = $"{entry.DisplayName} — {entry.Licence}"
                        + (installed ? " (installed)" : " (not installed)"),
            });
        }

        foreach (string file in OtherModelFiles())
        {
            ModelChoices.Add(new ModelChoice
            {
                Kind = ModelChoiceKind.InFolder,
                FileName = file,
                Label = $"{file} — in the models folder",
            });
        }

        ModelChoices.Add(new ModelChoice
        {
            Kind = ModelChoiceKind.Custom,
            Label = "Custom model file…",
        });

        ModelChoices.Add(new ModelChoice
        {
            Kind = ModelChoiceKind.Remote,
            Label = "Remote endpoint (URL)…",
        });
    }

    /// <summary>GGUF files in the models folder the catalogue does not describe.</summary>
    private IEnumerable<string> OtherModelFiles()
    {
        try
        {
            if (!Directory.Exists(Models.ModelsFolder)) return [];

            return Directory
                .GetFiles(Models.ModelsFolder, "*.gguf")
                .Select(Path.GetFileName)
                .Where(name => name is { Length: > 0 })
                .Select(name => name!)
                .Where(name => ModelCatalog.ByFileName(name) is null)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    /// <summary>Points the selection at whatever the saved path currently means.</summary>
    private void SelectChoiceFor(string path)
    {
        string trimmed = path.Trim();

        ModelChoice choice;

        if (trimmed.Length == 0)
        {
            choice = Choice(ModelChoiceKind.Automatic);
        }
        else if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            choice = Choice(ModelChoiceKind.Remote);
        }
        else
        {
            string? name = Path.GetFileName(trimmed);

            choice = ModelChoices.FirstOrDefault(c =>
                         c.FileName is { Length: > 0 } file &&
                         string.Equals(file, name, StringComparison.OrdinalIgnoreCase))
                     ?? Choice(ModelChoiceKind.Custom);
        }

        ModelChoice Choice(ModelChoiceKind kind) =>
            ModelChoices.First(c => c.Kind == kind);

        _restoringChoice = true;
        SelectedModelChoice = choice;
        _restoringChoice = false;
    }

    partial void OnSelectedModelChoiceChanged(ModelChoice? value)
    {
        if (_restoringChoice || value is null) return;

        // Automatic clears the override; a catalogue or folder entry writes its
        // full path; Custom and Remote leave whatever is in the box alone so a
        // half-typed URL is not replaced while it is being typed.
        switch (value.Kind)
        {
            case ModelChoiceKind.Automatic:
                LlmModelPath = "";
                break;

            case ModelChoiceKind.Catalogued:
            case ModelChoiceKind.InFolder:
                LlmModelPath = Path.Combine(Models.ModelsFolder, value.FileName);
                break;

            case ModelChoiceKind.Remote when !LlmModelPath.StartsWith("http", StringComparison.OrdinalIgnoreCase):
                LlmModelPath = "https://";
                break;

            case ModelChoiceKind.Custom when LlmModelPath.StartsWith("http", StringComparison.OrdinalIgnoreCase):
                LlmModelPath = "";
                break;
        }

        OnPropertyChanged(nameof(LlmStatus));
    }

    /// <summary>
    /// Picks the Dire Wolf program for the soundcard ports. The binary is the
    /// one thing a new soundcard setup cannot guess, so it should not need a
    /// text editor to point at it.
    /// </summary>
    [RelayCommand]
    private async Task BrowseForDireWolfAsync()
    {
        if (RequestPathAsync is null) return;

        string? picked = await RequestPathAsync(new PickerRequest
        {
            Title = "Choose the Dire Wolf program",
            Placeholder = "direwolf",
            Patterns = ["*"],
            TypeName = "Programs",
        });

        if (picked is not null) DireWolfPath = picked;
    }

    /// <summary>
    /// Opens the folder that holds the Dire Wolf the node will use, so a sysop
    /// can see whether the program is there at all. A bare name is resolved the
    /// same way the port open resolves it, so the folder shown is the one that
    /// will be run.
    /// </summary>
    [RelayCommand]
    private void OpenDireWolfFolder()
    {
        string resolved = QSPacket.Core.Ports.DireWolfLocator.Resolve(DireWolfPath);
        string? folder = Path.GetDirectoryName(resolved);

        try
        {
            if (OperatingSystem.IsWindows() && File.Exists(resolved))
            {
                System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{resolved}\"");
                DireWolfFolderNote = $"Shown in Explorer: {resolved}";
            }
            else if (folder is { Length: > 0 } && Directory.Exists(folder))
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(folder)
                {
                    UseShellExecute = true,
                });
                DireWolfFolderNote = $"Opened {folder}";
            }
            else
            {
                DireWolfFolderNote =
                    $"No Dire Wolf found at {resolved}. Use Browse... to pick the program file.";
            }
        }
        catch (Exception ex)
        {
            DireWolfFolderNote = $"Could not open the folder: {ex.Message}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDireWolfFolderNote))]
    private string _direWolfFolderNote = "";

    public bool HasDireWolfFolderNote => DireWolfFolderNote.Length > 0;

    [ObservableProperty] private string _direWolfPath = "";

    // ------------------------------------------------------- tests and warnings

    /// <summary>What the last CMS login test found.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCmsTestResult))]
    private string _cmsTestResult = "";

    [ObservableProperty] private bool _isTestingCms;

    public bool HasCmsTestResult => CmsTestResult.Length > 0;

    /// <summary>
    /// The one CMS problem that stops the relay before it reaches the network,
    /// shown under the password box rather than in a list at the bottom.
    /// </summary>
    public string CmsWarning =>
        WinlinkRms && CmsPassword.Trim().Length == 0
            ? "Winlink RMS is on, but no password is set, so the CMS relay will not start. "
              + "Packet peer-to-peer mail needs no password."
            : "";

    public bool HasCmsWarning => CmsWarning.Length > 0;

    partial void OnCmsPasswordChanged(string value)
    {
        OnPropertyChanged(nameof(CmsWarning));
        OnPropertyChanged(nameof(HasCmsWarning));
    }

    partial void OnWinlinkRmsChanged(bool value)
    {
        OnPropertyChanged(nameof(CmsWarning));
        OnPropertyChanged(nameof(HasCmsWarning));
    }

    /// <summary>A Dire Wolf path that names a folder or a file that is not there.</summary>
    public string DireWolfWarning
    {
        get
        {
            string path = DireWolfPath.Trim();

            // A bare name is looked up on PATH, and the only way to check that
            // is to run it.
            if (path.Length == 0 || (!path.Contains('/') && !path.Contains('\\'))) return "";

            return File.Exists(path) ? "" : $"No file exists at {path}.";
        }
    }

    public bool HasDireWolfWarning => DireWolfWarning.Length > 0;

    partial void OnDireWolfPathChanged(string value)
    {
        OnPropertyChanged(nameof(DireWolfWarning));
        OnPropertyChanged(nameof(HasDireWolfWarning));

        DireWolfFolderNote = "";
    }

    /// <summary>
    /// Proves the Winlink account password: TLS, the secure login and the
    /// forwarder list, then disconnect. No mail is offered, stored or marked
    /// sent, so this is safe to run whenever a password is entered.
    /// </summary>
    [RelayCommand]
    private async Task TestCmsAsync()
    {
        string password = CmsPassword.Trim();

        if (password.Length == 0)
        {
            CmsTestResult = "Enter the Winlink account password first. Peer-to-peer packet mail needs no password.";
            return;
        }

        string call = _working.Applications
            .FirstOrDefault(a => a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase))
            ?.Callsign.Trim().ToUpperInvariant() is { Length: > 0 } rmsCall
                ? rmsCall
                : _working.NodeCall.Trim().ToUpperInvariant();

        if (call.Length == 0)
        {
            CmsTestResult = "Set the node callsign, or the RMS application's, first.";
            return;
        }

        string host = CmsHost.Trim().Length > 0 ? CmsHost.Trim() : "cms.winlink.org";
        int port = int.TryParse(CmsPort.Trim(), out int parsedPort) && parsedPort is > 0 and <= 65535
            ? parsedPort
            : 8772;

        IsTestingCms = true;
        CmsTestResult = $"Contacting {host}:{port} as {call}. No mail is sent.";

        try
        {
            CmsResult result = await CmsClient.ProbeLoginAsync(new CmsOptions(call, password, host, port));

            CmsTestResult = result.Success
                ? $"Login accepted for {call}. "
                  + (result.Forwarders.Count > 0
                      ? $"Forwarders: {string.Join(' ', result.Forwarders)}. "
                      : "No forwarder list was sent. ")
                  + "No mail was exchanged."
                : $"Login was not accepted: {result.Failure ?? "the CMS refused the session"}";
        }
        catch (Exception ex)
        {
            CmsTestResult = $"The test could not run: {ex.Message}";
        }
        finally
        {
            IsTestingCms = false;
        }
    }

    /// <summary>
    /// Opens one port with the settings on screen, then closes it again. Nothing
    /// is transmitted. For a soundcard port this starts Dire Wolf, which is the
    /// only way to prove the binary, the audio device and the PTT line exist.
    /// </summary>
    [RelayCommand]
    private async Task TestPortAsync(PortEditRow? row)
    {
        if (row is null) return;

        if (_main.IsPortRunning(row.PortNum))
        {
            row.TestResult = $"Port {row.PortNum} is running on the node, so it was not disturbed. "
                             + "Change its settings and press Apply to restart it.";
            return;
        }

        row.IsTesting = true;
        row.TestResult = "Opening...";

        // Test with the settings on screen, not the last saved ones, so the
        // result belongs to the box the sysop is looking at. A blank box means
        // the same default that Apply writes.
        string direWolf = DireWolfPath.Trim().Length > 0 ? DireWolfPath.Trim() : "direwolf";

        try
        {
            await using var transport = PortManager.CreateTransport(row.ToConfig(), direWolf);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            await transport.OpenAsync(timeout.Token);

            row.TestResult = $"Opened: {transport.Description}. Nothing was transmitted.";
        }
        catch (OperationCanceledException)
        {
            row.TestResult = "The test timed out before the port opened.";
        }
        catch (Exception ex)
        {
            string used = row.Kind == PortKind.SoundCard ? $" (Dire Wolf: {direWolf})" : "";
            row.TestResult = $"Could not open{used}: {ex.Message}";
        }
        finally
        {
            row.IsTesting = false;
        }
    }

    /// <summary>
    /// Keys RTS or DTR for one second, which puts a carrier on the air with no
    /// data. That is the only honest proof the line works. The work lives on the
    /// row, so this window and the wizard run one copy of it.
    /// </summary>
    [RelayCommand]
    private async Task TestPttAsync(PortEditRow? row)
    {
        if (row is null) return;

        await row.TestPttAsync(ConfirmAsync);
    }

    // ------------------------------------------------------------ first run

    /// <summary>The starting points, in the order a new sysop should read them.</summary>
    public IReadOnlyList<StartPreset> StartPresets => StartPreset.All;

    /// <summary>The starting point chosen in the list, if any.</summary>
    [ObservableProperty] private StartPreset? _selectedPreset;

    /// <summary>
    /// True when a starting point replaces what is on screen. False adds it
    /// instead. Stated as a choice because both actions are useful and only one
    /// can be undone by looking at the list afterwards. The "add" button binds
    /// to the same value with a not.
    /// </summary>
    [ObservableProperty] private bool _replaceAllPreset = true;

    /// <summary>What the last starting point did, or why it did nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPresetMessage))]
    private string _presetMessage = "";

    public bool HasPresetMessage => PresetMessage.Length > 0;

    /// <summary>What the last import did, or why it did nothing.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasImportMessage))]
    private string _importMessage = "";

    public bool HasImportMessage => ImportMessage.Length > 0;

    /// <summary>
    /// Applications to write on the next save, or null to leave the saved ones
    /// alone. Setup has no Application editor of its own, so a starting point or
    /// an imported file carries its applications here until Apply writes them.
    /// </summary>
    private List<ApplicationConfig>? _pendingApplications;

    /// <summary>
    /// Puts a starting point into the fields on screen. The preview goes through
    /// the same confirmation as a save, so the ports and applications that will
    /// replace the current ones are seen first, and nothing is written until the
    /// ordinary Apply.
    /// </summary>
    [RelayCommand]
    private async Task ApplyPresetAsync()
    {
        if (SelectedPreset is not { } preset)
        {
            PresetMessage = "Choose a starting point in the list first.";
            return;
        }

        // The applications are named after the node's own call, so a preset
        // before a callsign would make a node that nothing can reach.
        if (preset.NeedsCallsign && NodeCall.Trim().Length == 0)
        {
            PresetMessage = "Type your node callsign on the Station tab first. " +
                "This starting point names the applications after it: the BBS is your call with -1.";
            return;
        }

        var parser = new ConfigParser();
        string before;
        QspacketConfig preview;
        int existingPorts;
        int existingApplications;

        try
        {
            preview = PreviewConfig();
            before = parser.Serialize(preview);
            existingPorts = preview.Ports.Count;
            existingApplications = preview.Applications.Count;

            if (ReplaceAllPreset) preset.Apply(preview);
            else preset.Add(preview);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            PresetMessage = $"The settings on screen could not be read: {ex.Message}";
            return;
        }

        string summary = ConfigDiff.Describe(before, parser.Serialize(preview));

        // The counts come first: they are the difference a sysop must read before
        // agreeing, and the diff below is the detail.
        string change = ReplaceAllPreset
            ? $"Replaces the {Amount(existingPorts, "port")} and " +
              $"{Amount(existingApplications, "application")} on screen with " +
              $"{Amount(preset.Ports.Count, "port")} and " +
              $"{Amount(preset.Applications.Count, "application")}."
            : $"Adds {Amount(preset.Ports.Count, "port")} and " +
              $"{Amount(preset.Applications.Count, "application")} to what you have. " +
              "Nothing is removed.";

        string message = change + "\n\n"
            + (summary.Length > 0 ? summary : "Nothing on screen would change.")
            + "\n\nNothing is saved until you press Apply.";

        if (ConfirmAsync is not null &&
            !await ConfirmAsync(new ConfirmRequest
            {
                Title = preset.Name,
                Message = message,
                ConfirmLabel = ReplaceAllPreset ? "Replace them" : "Add them",
            }))
        {
            PresetMessage = "Starting point cancelled. Nothing was changed.";
            return;
        }

        LoadFrom(preview);
        PresetMessage = $"\"{preset.Name}\" is on screen. Press Apply to save it.";
    }

    /// <summary>"1 port", "2 ports", "no ports".</summary>
    private static string Amount(int count, string noun) => count switch
    {
        0 => $"no {noun}s",
        1 => $"1 {noun}",
        _ => $"{count} {noun}s",
    };

    /// <summary>The result of reading a file as a configuration, before it is used.</summary>
    public sealed record ImportPreview(bool Usable, string Message, QspacketConfig? Config);

    /// <summary>
    /// Reads a bpq32.cfg with the same parser the node uses at load and says
    /// what would change. A file that names no port, no application and no node
    /// callsign is refused: it is not a node configuration, and replacing a
    /// working one with it would take the node off the air.
    /// </summary>
    public ImportPreview PreviewImport(string name, string text)
    {
        var parser = new ConfigParser();
        QspacketConfig parsed;

        try
        {
            parsed = parser.Parse(text);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return new ImportPreview(false,
                $"{name} could not be read as a configuration: {ex.Message}", null);
        }

        if (parsed.Ports.Count == 0 && parsed.Applications.Count == 0 &&
            parsed.NodeCall.Trim().Length == 0)
        {
            return new ImportPreview(false,
                $"{name} does not look like a bpq32.cfg: it names no port, no application " +
                "and no node callsign. Nothing was changed.", null);
        }

        string before;

        try
        {
            before = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            before = "";
        }

        string summary = ConfigDiff.Describe(before, parser.Serialize(parsed));

        string message = $"{name} describes {parsed.Ports.Count} port(s) and " +
            $"{parsed.Applications.Count} application(s).\n\n"
            + (summary.Length > 0 ? summary : "The file would not change.")
            + DescribeImportProblems(parsed)
            + "\n\nA copy of the old file is kept beside it.";

        return new ImportPreview(true, message, parsed);
    }

    /// <summary>The lines of an imported file that the parser could not use.</summary>
    private static string DescribeImportProblems(QspacketConfig parsed)
    {
        var problems = parsed.Diagnostics
            .Where(d => d.Severity != DiagnosticSeverity.Info)
            .ToList();

        if (problems.Count == 0) return "";

        var sb = new System.Text.StringBuilder();
        sb.Append("\n\nLines this program could not use, or that look wrong:");

        foreach (var problem in problems.Take(6))
            sb.Append("\n  ").Append(problem);

        if (problems.Count > 6) sb.Append($"\n  and {problems.Count - 6} more");

        return sb.ToString();
    }

    [RelayCommand]
    private async Task ImportConfigAsync()
    {
        if (RequestPathAsync is null) return;

        string? path = await RequestPathAsync(new PickerRequest
        {
            Title = "Choose a bpq32.cfg or a qspacket.cfg",
            Placeholder = "bpq32.cfg",
            TypeName = "Node configuration",
            Patterns = ["*.cfg", "*.txt"],
        });

        if (path is null) return;

        string text;

        try
        {
            text = await File.ReadAllTextAsync(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ImportMessage = $"That file could not be read: {ex.Message}";
            return;
        }

        ImportMessage = await ImportConfigAsync(Path.GetFileName(path), text);
    }

    /// <summary>
    /// Replaces the saved configuration with an imported file, after the preview
    /// is confirmed. The old file is kept as a backup, as for any save.
    /// <para>
    /// This is the one part of this window that writes before Apply, and the
    /// confirm text says so. The alternative, putting the import on screen and
    /// waiting for Apply, would lose every line the editor does not show: Apply
    /// rebuilds the ports from its rows, so an unmapped directive, a comment or
    /// MAXFRAME, TXTAIL and FULLDUP would be dropped from the imported file.
    /// </para>
    /// <para>
    /// The write itself goes through the main window's save, the same one Apply
    /// uses, so a backup is kept and the text is written in one way.
    /// </para>
    /// </summary>
    public async Task<string> ImportConfigAsync(string name, string text)
    {
        ImportPreview preview = PreviewImport(name, text);

        if (!preview.Usable || preview.Config is null) return preview.Message;

        string message = preview.Message +
            "\n\nThe file is written when you press \"Write and reload\", not when you press " +
            "Apply. Unsaved edits on the other tabs of this window are discarded.";

        if (ConfirmAsync is not null &&
            !await ConfirmAsync(new ConfirmRequest
            {
                Title = $"Import {name}?",
                Message = message,
                ConfirmLabel = "Write and reload",
            }))
        {
            return "Import cancelled. Nothing was changed.";
        }

        try
        {
            await _main.SaveConfigAsync(preview.Config);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"The configuration could not be written: {ex.Message}";
        }

        await _main.ReloadConfigAsync();
        LoadFrom(_main.Config);

        return $"Wrote {preview.Config.Ports.Count} port(s) and " +
            $"{preview.Config.Applications.Count} application(s) from {name}. " +
            "The old file is kept as a backup, and the node reloaded.";
    }

    /// <summary>
    /// Puts a configuration into the fields on screen without saving it: the
    /// reverse of <see cref="ApplyToConfig"/>. A starting point is shown before
    /// it is written, so Cancel still changes nothing.
    /// <para>
    /// An import calls this after it has written the file, to put the new
    /// configuration on screen. It keeps only what the editor models; the file
    /// itself keeps everything.</para>
    /// </summary>
    public void LoadFrom(QspacketConfig source)
    {
        // One refresh at the end, not one per field: a configuration has a lot
        // of fields, and each one would otherwise re-check the whole preview.
        _validating = true;

        try
        {
            NodeCall = source.NodeCall;
            NodeAlias = source.NodeAlias;
            Locator = source.Locator;
            MapComment = source.MapComment;

            IdleTimeoutMinutes = source.IdleTimeoutMinutes;
            SysopPassword = source.SysopPassword;
            ConnectText = source.ConnectText;

            AprsIsGate = source.AprsIsGateEnabled;
            WinlinkRms = source.WinlinkRmsEnabled;
            RmsAccessKey = source.RmsAccessKey;
            CmsPassword = source.CmsPassword;
            CmsHost = source.CmsHost;
            CmsPort = source.CmsPort.ToString();
            CmsPollMinutes = source.CmsPollMinutes.ToString();
            RmsTelnetPort = source.RmsTelnetPort > 0 ? source.RmsTelnetPort.ToString() : "";
            RmsTelnetBind = source.RmsTelnetBind;
            RmsTelnetPassword = source.RmsTelnetPassword;

            Ardop = source.ArdopEnabled;
            ArdopCallsign = source.ArdopCallsign;
            ArdopModem = source.ArdopModem;
            ArdopCapture = source.ArdopCapture;
            ArdopPlayback = source.ArdopPlayback;
            ArdopPtt = source.ArdopPtt;
            ArdopPttPort = source.ArdopPttPort;
            ArdopGrid = source.ArdopGrid;
            ArdopHost = source.ArdopHost;
            ArdopCommandPort = source.ArdopCommandPort.ToString();
            ArdopDataPort = source.ArdopDataPort.ToString();
            ArdopBandwidth = source.ArdopBandwidth.ToString();
            ArdopBusyBlock = source.ArdopBusyBlock;

            DxCluster = source.DxClusterEnabled;
            DxClusterHost = source.DxClusterHost;
            DxClusterPort = source.DxClusterPort.ToString();
            NodeMap = source.NodeMapEnabled;
            Snmp = source.SnmpEnabled;
            AxipUdp = source.AxipUdpEnabled;
            Telnet = source.TelnetEnabled;
            TelnetPort = source.TelnetPort > 0 ? source.TelnetPort.ToString() : "";
            TelnetBind = source.TelnetBind;

            AprsIsHost = source.AprsIsHost;
            AprsIsPort = source.AprsIsPort.ToString();
            AprsIsFilter = source.AprsIsFilter;
            AprsRfPort = source.AprsRfPort > 0 ? source.AprsRfPort.ToString() : "";
            NodeMapServer = source.NodeMapServer;
            NodeMapPort = source.NodeMapPort.ToString();
            NodeMapInterval = source.NodeMapIntervalMinutes.ToString();
            SnmpPort = source.SnmpPort.ToString();
            SnmpBind = source.SnmpBind;
            SnmpCommunity = source.SnmpCommunity;
            NetRomOnHf = source.NetRomOnHfEnabled;
            Inp3 = source.Inp3Enabled;
            NetRomObsInit = source.NetRomObsInit;
            NetRomObsMin = source.NetRomObsMin;
            NetRomMinQuality = source.NetRomMinQuality;
            NetRomMaxNodes = source.NetRomMaxNodes;
            NetRomNodesPacLen = source.NetRomNodesPacLen ?? 0;
            NodesIntervalMinutes = source.NodesIntervalMinutes;
            StatsRetentionDays = source.StatisticsRetentionDays;

            LlmEnabled = source.LlmEnabled;
            LlmModelPath = source.LlmModelPath;
            DireWolfPath = source.DireWolfPath;

            Ports.Clear();
            foreach (var port in source.Ports.OrderBy(p => p.PortNum))
                Ports.Add(PortEditRow.From(port));

            SelectedPort = Ports.FirstOrDefault();
            _pendingApplications = source.Applications
                .Select(app => new ApplicationConfig
                {
                    ApplNum = app.ApplNum,
                    Callsign = app.Callsign,
                    Alias = app.Alias,
                    Quality = app.Quality,
                    AnswersOnSsid = app.AnswersOnSsid,
                    ShowsOnMainScreen = app.ShowsOnMainScreen,
                    UsesBpqForm = app.UsesBpqForm,
                    Expansion = app.Expansion,
                    AdvertisedAlias = app.AdvertisedAlias,
                    Extra = app.Extra,
                    Comment = app.Comment,
                })
                .ToList();
        }
        finally
        {
            _validating = false;
        }

        SelectChoiceFor(LlmModelPath);
        RefreshValidation();
        RefreshEffectiveValues();
        OnPropertyChanged(nameof(LlmStatus));
    }

    // ----------------------------------------------------------- validation

    /// <summary>What is wrong with the settings on screen, worst first.</summary>
    public ObservableCollection<SetupNote> ValidationNotes { get; } = [];

    public bool HasValidationNotes => ValidationNotes.Count > 0;

    /// <summary>True when a problem would stop the node working, so saving is refused.</summary>
    public bool HasValidationErrors => ValidationNotes.Any(note => note.Error);

    /// <summary>Why the last Apply did or did not save.</summary>
    [ObservableProperty] private string _saveMessage = "";

    /// <summary>The line under the node callsign field; empty when it is usable.</summary>
    [ObservableProperty] private string _nodeCallError = "";

    /// <summary>The line under the locator field; empty when it is usable.</summary>
    [ObservableProperty] private string _locatorError = "";

    private bool _validating;

    /// <summary>
    /// The settings on screen as the node would read them. Built from a copy and
    /// put through the same serialise-and-parse round trip as the file, so the
    /// defaults are the real ones and checking a field cannot change the node.
    /// </summary>
    private QspacketConfig PreviewConfig()
    {
        var parser = new ConfigParser();
        var copy = parser.Parse(parser.Serialize(_main.Config));

        ApplyToConfig(copy, includeLicenses: false);
        return copy;
    }

    /// <summary>
    /// The lines that differ between the running configuration and the settings
    /// on screen, named as the file names them. Empty when nothing changed.
    /// </summary>
    public string DescribePendingChanges()
    {
        try
        {
            var parser = new ConfigParser();
            string before = parser.Serialize(_main.Config);
            string after = parser.Serialize(PreviewConfig());

            return ConfigDiff.Describe(before, after);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return "";
        }
    }

    /// <summary>What a save does behind the sysop's back: every service is rebuilt.</summary>
    public static string RestartSentence =>
        "Applying restarts the ports, NET/ROM and the beacons, the mailbox and the HF gateway, " +
        "and the network services. Stations connected now will be disconnected.";

    /// <summary>
    /// Checks the settings on screen and lists what is wrong. Errors block a
    /// save; warnings are things the node will survive but the sysop should see.
    /// </summary>
    private void RefreshValidation()
    {
        if (_validating) return;
        _validating = true;

        try
        {
            QspacketConfig preview = PreviewConfig();

            NodeCallError = CallProblem(preview.NodeCall);
            LocatorError = LocatorProblem(preview.Locator);

            var notes = new List<SetupNote>();

            if (NodeCallError.Length > 0)
                notes.Add(new SetupNote($"Node callsign: {NodeCallError}", Error: true));
            else if (preview.NodeCall.Trim().Length == 0)
                notes.Add(new SetupNote(
                    "The node has no callsign, so it will not go on the air. Set one on the Station tab.",
                    Error: false));

            if (LocatorError.Length > 0)
                notes.Add(new SetupNote($"Locator: {LocatorError}", Error: true));

            foreach (var app in preview.Applications)
            {
                string problem = CallProblem(app.Callsign);

                if (app.Callsign.Trim().Length > 0 && problem.Length > 0)
                    notes.Add(new SetupNote($"{app.Alias} callsign: {problem}", Error: true));
            }

            if (preview.ArdopEnabled)
            {
                string call = CallProblem(preview.ArdopCallsign);
                if (call.Length > 0)
                    notes.Add(new SetupNote($"ARDOP callsign: {call}", Error: true));

                string grid = LocatorProblem(preview.ArdopGrid);
                if (preview.ArdopGrid.Trim().Length > 0 && grid.Length > 0)
                    notes.Add(new SetupNote($"ARDOP locator: {grid}", Error: true));
            }

            notes.AddRange(ListenerCollisions(preview));

            if (preview.TelnetEnabled && preview.TelnetPort == 0)
                notes.Add(new SetupNote(
                    "The telnet console is on but has no port, so no listener will open.", Error: false));

            if (preview.SnmpEnabled && preview.SnmpCommunity.Trim().Length == 0)
                notes.Add(new SetupNote(
                    "SNMP is on with no community, so the agent will refuse every request.", Error: false));

            if (WebPort.Trim().Length > 0 &&
                !(int.TryParse(WebPort.Trim(), out int webPagePort) && webPagePort is >= 0 and <= 65535))
            {
                notes.Add(new SetupNote(
                    "The status page port must be a whole number from 0 to 65535. 0 turns the page off.",
                    Error: true));
            }
            else if (preview.WebStatusPort > 0 &&
                     WebToken.Trim().Length == 0 &&
                     !QSPacket.Core.Internet.WebStatusServer.IsLoopbackBind(preview.WebStatusBind))
            {
                notes.Add(new SetupNote(
                    "The status page answers beyond this machine and has no token, so the node will " +
                    "refuse to start it. Add a token, or use 127.0.0.1.",
                    Error: false));
            }

            if (preview.Ports.Any(port =>
                    port.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase)) &&
                DireWolfWarning.Length > 0)
                notes.Add(new SetupNote($"Dire Wolf: {DireWolfWarning}", Error: true));

            // The parser's own per-port problems, so one list holds everything.
            foreach (var port in preview.Ports)
                foreach (var diagnostic in port.Diagnostics)
                    notes.Add(new SetupNote(
                        $"Port {port.PortNum} ({port.Id}): {diagnostic.Message}",
                        Error: diagnostic.Severity == DiagnosticSeverity.Error));

            ValidationNotes.Clear();
            foreach (var note in notes) ValidationNotes.Add(note);

            // The port editor shows its own problems, as it always has.
            foreach (var row in Ports)
            {
                var config = _working.Ports.FirstOrDefault(port => port.PortNum == row.PortNum);

                row.Validation = config is null
                    ? ""
                    : string.Join(Environment.NewLine,
                        config.Diagnostics.Select(diagnostic => diagnostic.Message));
            }

            OnPropertyChanged(nameof(HasValidationNotes));
            OnPropertyChanged(nameof(HasValidationErrors));
        }
        finally
        {
            _validating = false;
        }
    }

    /// <summary>
    /// A callsign a station can actually use: letters and digits, and an SSID
    /// from 0 to 15 after a dash. Empty answers empty, because a node with no
    /// callsign is a first run rather than a malformed one.
    /// </summary>
    internal static string CallProblem(string call)
    {
        string text = call.Trim().ToUpperInvariant();
        if (text.Length == 0) return "";

        string[] parts = text.Split('-');

        if (parts.Length > 2) return "use one callsign with an optional SSID, such as W1ABC-7.";
        if (parts[0].Length is < 3 or > 9) return "a callsign has 3 to 9 letters and digits.";

        if (!parts[0].All(char.IsAsciiLetterOrDigit)) return "a callsign uses letters and digits only.";
        if (!parts[0].Any(char.IsAsciiLetter) || !parts[0].Any(char.IsAsciiDigit))
            return "a callsign needs at least one letter and one digit.";

        if (parts.Length == 2 &&
            (!int.TryParse(parts[1], out int ssid) || ssid is < 0 or > 15))
            return "the SSID after the dash must be 0 to 15.";

        return "";
    }

    /// <summary>AA00, AA00aa or AA00aa00: four, six or eight characters, in that order.</summary>
    internal static string LocatorProblem(string locator)
    {
        string text = locator.Trim().ToUpperInvariant();
        if (text.Length == 0) return "";

        if (text.Length is not (4 or 6 or 8))
            return "a locator is 4, 6 or 8 characters, such as FN20 or FN20ab.";

        if (!char.IsAsciiLetter(text[0]) || !char.IsAsciiLetter(text[1]))
            return "a locator starts with two letters, such as JN58.";

        if (!char.IsAsciiDigit(text[2]) || !char.IsAsciiDigit(text[3]))
            return "the third and fourth characters are digits, such as JN58.";

        if (text.Length >= 6 && (!char.IsAsciiLetter(text[4]) || !char.IsAsciiLetter(text[5])))
            return "the fifth and sixth characters are letters.";

        if (text.Length == 8 && (!char.IsAsciiDigit(text[6]) || !char.IsAsciiDigit(text[7])))
            return "the last two characters are digits.";

        return "";
    }

    /// <summary>
    /// Two listeners on one TCP port, or two UDP sockets on one number. A TCP
    /// port and a UDP port may share a number, because they are different
    /// sockets; the node only fails when the same one is asked for twice.
    /// </summary>
    private static IEnumerable<SetupNote> ListenerCollisions(QspacketConfig config)
    {
        var tcp = new List<(int Port, string Owner)>();
        var udp = new List<(int Port, string Owner)>();

        if (config.TelnetEnabled && config.TelnetPort > 0)
            tcp.Add((config.TelnetPort, "the telnet console"));

        if (config.RmsTelnetPort > 0)
            tcp.Add((config.RmsTelnetPort, "the Winlink telnet port"));

        if (config.ArdopEnabled)
        {
            tcp.Add((config.ArdopCommandPort, "the ARDOP command port"));
            tcp.Add((config.ArdopDataPort, "the ARDOP data port"));
        }

        if (config.SnmpEnabled && config.SnmpPort > 0)
            udp.Add((config.SnmpPort, "the SNMP agent"));

        foreach (var port in config.Ports)
        {
            string owner = port.Id.Length > 0
                ? $"port {port.PortNum} ({port.Id})"
                : $"port {port.PortNum}";

            if (port.TcpPort is int tcpPort && tcpPort is > 0 and <= 65535) tcp.Add((tcpPort, owner));
            if (port.UdpPort is int udpPort && udpPort is > 0 and <= 65535) udp.Add((udpPort, owner));
        }

        foreach (var group in tcp.GroupBy(entry => entry.Port))
        {
            if (group.Count() < 2) continue;

            string owners = string.Join(" and ", group.Select(entry => entry.Owner).Distinct());
            yield return new SetupNote($"TCP port {group.Key} is used by {owners}.", Error: true);
        }

        foreach (var group in udp.GroupBy(entry => entry.Port))
        {
            if (group.Count() < 2) continue;

            string owners = string.Join(" and ", group.Select(entry => entry.Owner).Distinct());
            yield return new SetupNote($"UDP port {group.Key} is used by {owners}.", Error: true);
        }
    }

    public string LlmStatus
    {
        get
        {
            if (!LlmEnabled)
                return "The assistant is disabled. Nothing is sent anywhere until you enable it.";

            string path = LlmModelPath.Trim();

            if (path.Length == 0)
            {
                var location = ModelResolver.Resolve(
                    path, AppContext.BaseDirectory, Path.GetDirectoryName(_main.ConfigPath) ?? ".");

                if (location.Source == ModelSource.PortableFile)
                    return $"{location.DisplayName} will run locally from the models folder. " +
                           "No data leaves the computer." + Caution(location.Path);

                return location.Ambiguous
                    ? "Several GGUF files are in the models folder, so none was chosen. " +
                      "Set the path to the one to use."
                    : "No model is installed, so the assistant will not start. The node works " +
                      "normally without it; put a GGUF in the models folder, or set the path to one.";
            }

            // A URL means a remote endpoint; a path means a local GGUF file.
            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                return "The assistant will send requests to a remote endpoint. " +
                       "This leaves your machine — only do this if you intend it.";
            }

            if (File.Exists(path))
                return $"The assistant will load {Path.GetFileName(path)} and run it on this machine. " +
                       "No data leaves the computer." + Caution(path);

            // A choice from the catalogue that has not been downloaded yet: the
            // file will appear as soon as Install finishes, so say that rather
            // than sending the sysop to check a path that is simply not there.
            if (ModelCatalog.ByFileName(Path.GetFileName(path)) is { } catalogued &&
                string.Equals(
                    Path.GetDirectoryName(path),
                    Models.ModelsFolder,
                    StringComparison.OrdinalIgnoreCase))
            {
                return $"{catalogued.DisplayName} is not installed yet. Press Install beside it below, " +
                       "then Use this model; until then the assistant stays off.";
            }

            return $"No file exists at '{path}', so the assistant will not start. " +
                   "Check the path, or use a URL for a remote endpoint.";
        }
    }

    /// <summary>
    /// What a catalogued model will not do well, so the choice is informed
    /// before it is saved rather than discovered afterwards. Empty for a model
    /// the catalogue does not know.
    /// </summary>
    private static string Caution(string? path)
    {
        if (path is null) return "";
        string? caution = ModelCatalog.CautionForFileName(Path.GetFileName(path));
        return caution is { Length: > 0 } ? " " + caution : "";
    }

    partial void OnLlmEnabledChanged(bool value) => OnPropertyChanged(nameof(LlmStatus));

    partial void OnLlmModelPathChanged(string value)
    {
        OnPropertyChanged(nameof(LlmStatus));

        // Keeps the "In use" badge on the model cards honest when the path is
        // changed from the dropdown or the text box.
        Models?.SetSelected(value);
    }

    // ------------------------------------------------------- web status page

    /// <summary>
    /// The page's address from the boxes as they stand, or an empty string when
    /// no port is set. It is what the Open button uses, so a page set here can be
    /// read before the settings are saved.
    /// </summary>
    public string WebPageUrl =>
        int.TryParse(WebPort.Trim(), out int port)
            ? QSPacket.Core.Internet.WebStatusServer.Url(WebBind, port)
            : "";

    /// <summary>False while the page is off, so the button cannot open nothing.</summary>
    public bool CanOpenWebPage => WebPageUrl.Length > 0;

    /// <summary>Set by the window: open a page in the sysop's own browser.</summary>
    public Action<string>? OpenUrl { get; set; }

    [RelayCommand]
    private void OpenWebPage()
    {
        if (WebPageUrl.Length > 0) OpenUrl?.Invoke(WebPageUrl);
    }

    // ------------------------------------------------------------- actions

    /// <summary>
    /// The serialised settings as they were when the window opened or last
    /// saved. Comparing text, rather than a list of fields, means a setting
    /// added later is covered without a second list to keep in step.
    /// </summary>
    private string _cleanText = "";

    /// <summary>True when what is on screen differs from the last saved settings.</summary>
    [ObservableProperty] private bool _isDirty;

    /// <summary>A quiet line in the footer while edits are waiting to be saved.</summary>
    public string DirtyText => IsDirty ? "Unsaved changes" : "";

    partial void OnIsDirtyChanged(bool value) => OnPropertyChanged(nameof(DirtyText));

    /// <summary>
    /// Compares what the fields would write with the last saved text. The
    /// licence settings are applied on their own, because the normal apply also
    /// refreshes the preview text, which would call back into this check.
    /// </summary>
    private string CurrentText()
    {
        var parser = new ConfigParser();
        var current = CopyOf(_main.Config);
        ApplyToConfig(current, includeLicenses: false);
        Licenses.ApplyToConfig(current);
        return parser.Serialize(current);
    }

    private void RefreshDirty() => IsDirty = CurrentText() != _cleanText;

    /// <summary>Raised when the window should close; true when it saved.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>Asked before a save, so the diff and the restarts are seen first.</summary>
    public Func<ConfirmRequest, Task<bool>>? ConfirmAsync { get; set; }

    [RelayCommand]
    private async Task ApplyAsync() => await ApplyCoreAsync();

    /// <summary>
    /// The one save path, and the one place that says whether it happened.
    /// False means nothing was written: a validation error, a cancelled
    /// confirmation, or a file that could not be written.
    /// </summary>
    private async Task<bool> ApplyCoreAsync()
    {
        RefreshValidation();

        int problems = ValidationNotes.Count(note => note.Error);

        if (problems > 0)
        {
            SaveMessage = $"Nothing was saved: {problems} problem(s) listed at the top.";
            return false;
        }

        // The summary is built from a copy, so cancelling here leaves the
        // running node exactly as it was.
        string summary = DescribePendingChanges();

        if (summary.Length > 0 && ConfirmAsync is not null)
        {
            bool save = await ConfirmAsync(new ConfirmRequest
            {
                Title = "Save these changes?",
                Message = summary + "\n\n" + RestartSentence,
                ConfirmLabel = "Save and restart",
            });

            if (!save)
            {
                SaveMessage = "Save cancelled. The node was not changed.";
                return false;
            }
        }

        // The copy takes the fields, then the copy goes to the file. The live
        // config is only replaced by the reload below, so a failed write leaves
        // the running node exactly as it was.
        ApplyToConfig(_working);
        _pendingApplications = null;
        Theme.Save();

        try
        {
            await _main.SaveConfigAsync(_working);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveMessage = $"Nothing was saved: the file could not be written ({ex.Message})";
            return false;
        }

        await _main.ReloadConfigAsync();
        Licenses.RefreshStatus();
        SaveMessage = "";
        _cleanText = CurrentText();
        IsDirty = false;
        return true;
    }

    /// <summary>
    /// A deep copy of a configuration, made through the parser's own text - the
    /// same way the preview and the diff make one. A shallow copy would share
    /// the port and application lists, and an edit would reach the live config
    /// through them.
    /// </summary>
    private static QspacketConfig CopyOf(QspacketConfig config)
    {
        var parser = new ConfigParser();
        return parser.Parse(parser.Serialize(config));
    }

    /// <summary>
    /// Save, then close only if the save happened. A refused validation, a
    /// cancelled confirmation or a failed write leaves the window open with the
    /// sysop's edits, instead of closing as though the file had been written.
    /// </summary>
    [RelayCommand]
    private async Task OkAsync()
    {
        // Nothing typed means nothing to save: close without rewriting the
        // file and restarting the node.
        if (!IsDirty)
        {
            CloseRequested?.Invoke(this, true);
            return;
        }

        if (await ApplyCoreAsync()) CloseRequested?.Invoke(this, true);
    }

    /// <summary>
    /// Asks before unsaved edits are lost. Null refuses, so a window with no
    /// confirm seam keeps the edits rather than dropping them silently.
    /// </summary>
    public async Task<bool> ConfirmDiscardAsync()
    {
        if (!IsDirty) return true;

        if (ConfirmAsync is null) return false;

        return await ConfirmAsync(new ConfirmRequest
        {
            Title = "Discard changes?",
            Message = "This window has changes that are not saved. Close it and lose them?",
            ConfirmLabel = "Discard",
        });
    }

    [RelayCommand]
    private void Cancel()
    {
        // A preview that was not applied is put back, so cancelling really does
        // change nothing on screen.
        Theme.Revert();

        CloseRequested?.Invoke(this, false);
    }

    private void ApplyToConfig(QspacketConfig target, bool includeLicenses = true)
    {
        target.NodeCall = NodeCall.Trim().ToUpperInvariant();
        target.NodeAlias = NodeAlias.Trim().ToUpperInvariant();
        target.Locator = Locator.Trim().ToUpperInvariant();
        target.MapComment = MapComment.Trim();

        target.IdleTimeoutMinutes = IdleTimeoutMinutes;
        target.SysopPassword = SysopPassword;
        target.ConnectText = ConnectText;

        target.AprsIsGateEnabled = AprsIsGate;
        target.WinlinkRmsEnabled = WinlinkRms;
        target.RmsAccessKey = RmsAccessKey.Trim();
        target.CmsPassword = CmsPassword;
        target.CmsHost = CmsHost.Trim().Length > 0 ? CmsHost.Trim() : "cms.winlink.org";
        target.CmsPort =
            int.TryParse(CmsPort.Trim(), out int cmsPort) && cmsPort is > 0 and <= 65535
                ? cmsPort
                : 8772;
        target.CmsPollMinutes =
            int.TryParse(CmsPollMinutes.Trim(), out int cmsPoll) && cmsPoll is >= 0 and <= 1440
                ? cmsPoll
                : 0;

        target.RmsTelnetPort =
            int.TryParse(RmsTelnetPort.Trim(), out int rmsPort) && rmsPort is >= 0 and <= 65535
                ? rmsPort
                : 0;
        target.RmsTelnetBind = RmsTelnetBind.Trim().Length > 0 ? RmsTelnetBind.Trim() : "127.0.0.1";
        target.RmsTelnetPassword = RmsTelnetPassword.Trim();

        target.ArdopEnabled = Ardop;
        target.ArdopCallsign = ArdopCallsign.Trim().ToUpperInvariant();

        string modem = ArdopModem.Trim().ToUpperInvariant();
        target.ArdopModem = modem is "EXTERNAL" or "INTERNAL" ? modem : "EXTERNAL";
        target.ArdopCapture = ArdopCapture.Trim().Length > 0 ? ArdopCapture.Trim() : "0";
        target.ArdopPlayback = ArdopPlayback.Trim().Length > 0 ? ArdopPlayback.Trim() : "0";

        string ptt = ArdopPtt.Trim().ToUpperInvariant();
        target.ArdopPtt = ptt is "VOX" or "RTS" or "DTR" ? ptt : "VOX";
        target.ArdopPttPort = ArdopPttPort.Trim();
        target.ArdopGrid = ArdopGrid.Trim().ToUpperInvariant();

        target.ArdopHost = ArdopHost.Trim().Length > 0 ? ArdopHost.Trim() : "127.0.0.1";
        target.ArdopCommandPort =
            int.TryParse(ArdopCommandPort.Trim(), out int ardopCmd) && ardopCmd is > 0 and <= 65535
                ? ardopCmd
                : 8515;
        target.ArdopDataPort =
            int.TryParse(ArdopDataPort.Trim(), out int ardopData) && ardopData is > 0 and <= 65535
                ? ardopData
                : 8516;
        target.ArdopBandwidth =
            int.TryParse(ArdopBandwidth.Trim(), out int ardopBw) && ardopBw is 200 or 500 or 1000 or 2000
                ? ardopBw
                : 2000;
        target.ArdopBusyBlock = ArdopBusyBlock;
        target.DxClusterEnabled = DxCluster;
        target.DxClusterHost = DxClusterHost.Trim();

        if (int.TryParse(DxClusterPort, out int dxPort) && dxPort is > 0 and <= 65535)
            target.DxClusterPort = dxPort;
        target.NodeMapEnabled = NodeMap;
        target.SnmpEnabled = Snmp;
        target.AxipUdpEnabled = AxipUdp;
        target.TelnetEnabled = Telnet;
        target.TelnetPort =
            int.TryParse(TelnetPort.Trim(), out int telnetPort) && telnetPort is >= 0 and <= 65535
                ? telnetPort
                : 0;
        target.TelnetBind =
            TelnetBind.Trim().Length > 0 ? TelnetBind.Trim() : "127.0.0.1";
        target.WebStatusPort =
            int.TryParse(WebPort.Trim(), out int webPort) && webPort is >= 0 and <= 65535
                ? webPort
                : 0;
        target.WebStatusBind = WebBind.Trim().Length > 0 ? WebBind.Trim() : "127.0.0.1";
        target.WebStatusToken = WebToken.Trim();
        target.AprsIsHost =
            AprsIsHost.Trim().Length > 0 ? AprsIsHost.Trim() : "rotate.aprs2.net";
        target.AprsIsPort =
            int.TryParse(AprsIsPort.Trim(), out int aprsPort) && aprsPort is > 0 and <= 65535
                ? aprsPort
                : 14580;
        target.AprsIsFilter = AprsIsFilter.Trim();
        target.AprsRfPort =
            int.TryParse(AprsRfPort.Trim(), out int aprsRf) && aprsRf is >= 0 and <= 64
                ? aprsRf
                : 0;
        target.NodeMapServer =
            NodeMapServer.Trim().Length > 0 ? NodeMapServer.Trim() : "update.g8bpq.net";
        target.NodeMapPort =
            int.TryParse(NodeMapPort.Trim(), out int mapPort) && mapPort is > 0 and <= 65535
                ? mapPort
                : 81;
        target.NodeMapIntervalMinutes =
            int.TryParse(NodeMapInterval.Trim(), out int mapMinutes) && mapMinutes is >= 1 and <= 1440
                ? mapMinutes
                : 15;
        target.SnmpPort =
            int.TryParse(SnmpPort.Trim(), out int snmpPort) && snmpPort is > 0 and <= 65535
                ? snmpPort
                : 161;
        target.SnmpBind = SnmpBind.Trim().Length > 0 ? SnmpBind.Trim() : "127.0.0.1";
        target.SnmpCommunity = SnmpCommunity.Trim();
        target.NetRomOnHfEnabled = NetRomOnHf;
        target.Inp3Enabled = Inp3;

        // Clamped to the ranges the parser accepts, so a value typed past a
        // limit cannot make the file a warning the node then ignores.
        target.NodesIntervalMinutes = Math.Clamp(NodesIntervalMinutes, 1, 1440);
        target.NetRomObsInit = Math.Clamp(NetRomObsInit, 0, 255);
        target.NetRomObsMin = Math.Clamp(NetRomObsMin, 0, 255);
        target.NetRomMinQuality = Math.Clamp(NetRomMinQuality, 0, 255);
        target.NetRomMaxNodes = NetRomMaxNodes > 0 ? NetRomMaxNodes : 1024;
        target.NetRomNodesPacLen = NetRomNodesPacLen > 0 ? NetRomNodesPacLen : null;
        target.StatisticsRetentionDays =
            Math.Clamp(StatsRetentionDays, 0, QSPacket.Core.Node.StatisticsLimits.MaxRetentionDays);

        if (includeLicenses) Licenses.ApplyToConfig(target);

        target.LlmEnabled = LlmEnabled;
        target.LlmModelPath = LlmModelPath.Trim();
        // A blank box means the default name, which is what a soundcard port
        // needs to find Dire Wolf on PATH.
        target.DireWolfPath = DireWolfPath.Trim().Length > 0 ? DireWolfPath.Trim() : "direwolf";

        target.Ports.Clear();
        foreach (var row in Ports.OrderBy(p => p.PortNum))
            target.Ports.Add(row.ToConfig());

        // A starting point or an import may name applications; an ordinary edit
        // leaves the saved list alone, which is what null means here.
        if (_pendingApplications is not null)
        {
            target.Applications.Clear();

            foreach (var app in _pendingApplications)
            {
                target.Applications.Add(new ApplicationConfig
                {
                    ApplNum = app.ApplNum,
                    Callsign = app.Callsign,
                    Alias = app.Alias,
                    Quality = app.Quality,
                    AnswersOnSsid = app.AnswersOnSsid,
                    ShowsOnMainScreen = app.ShowsOnMainScreen,
                    UsesBpqForm = app.UsesBpqForm,
                    Expansion = app.Expansion,
                    AdvertisedAlias = app.AdvertisedAlias,
                    Extra = app.Extra,
                    Comment = app.Comment,
                });
            }
        }

        // A preview is checked before it is applied, so the panel is left alone.
        if (!includeLicenses) return;

        // What was just applied is what the panel should say the node will use.
        RefreshEffectiveValues();
    }
}

/// <summary>One setting found by the search: what it is called, its directive, and its tab.</summary>
public sealed record SettingHit(string Label, string Directive, string Tab)
{
    /// <summary>
    /// The name of the control the window gives this setting, derived from the
    /// directive so the search entry and the control cannot drift apart. Empty
    /// for the Start section's actions, which are buttons rather than settings.
    /// </summary>
    public string Control => Directive is "action" ? "" : $"Set_{Directive}";
}

/// <summary>
/// One problem with the settings on screen. <see cref="Severity"/> is the word
/// the colour converter knows, so an error and a warning are told apart without
/// a second list.
/// </summary>
public sealed record SetupNote(string Text, bool Error)
{
    public string Severity => Error ? "Error" : "Warning";
}

/// <summary>One entry in the assistant's model list.</summary>
public sealed class ModelChoice
{
    public required ModelChoiceKind Kind { get; init; }

    /// <summary>What the combo shows. ToString is what Avalonia renders.</summary>
    public required string Label { get; init; }

    /// <summary>File name inside the models folder, for catalogue and folder entries.</summary>
    public string FileName { get; init; } = "";

    public override string ToString() => Label;
}

/// <summary>Where a model choice gets its file, or that it needs typing in.</summary>
public enum ModelChoiceKind
{
    /// <summary>No override: whichever model the resolver finds in the folder.</summary>
    Automatic,

    /// <summary>A model the catalogue describes, installed or not.</summary>
    Catalogued,

    /// <summary>A GGUF in the models folder the catalogue does not know.</summary>
    InFolder,

    /// <summary>A file anywhere on disk, chosen with the picker.</summary>
    Custom,

    /// <summary>An OpenAI-compatible endpoint, given as a URL.</summary>
    Remote,
}

