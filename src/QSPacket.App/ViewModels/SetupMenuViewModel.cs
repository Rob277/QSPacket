using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;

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
    private readonly QspacketConfig _working;

    public SetupMenuViewModel(MainWindowViewModel main)
    {
        _main = main;
        _working = main.Config;

        NodeCall = _working.NodeCall;
        NodeAlias = _working.NodeAlias;
        Locator = _working.Locator;
        MapComment = _working.MapComment;

        AprsIsGate = _working.AprsIsGateEnabled;
        InternetGateway = _working.InternetGatewayEnabled;
        WinlinkRms = _working.WinlinkRmsEnabled;
        DxCluster = _working.DxClusterEnabled;
        NodeMap = _working.NodeMapEnabled;
        Snmp = _working.SnmpEnabled;
        AxipUdp = _working.AxipUdpEnabled;
        Telnet = _working.TelnetEnabled;
        NetRomOnHf = _working.NetRomOnHfEnabled;

        LlmEnabled = _working.LlmEnabled;
        LlmModelPath = _working.LlmModelPath;
        DireWolfPath = _working.DireWolfPath;

        Ports = new ObservableCollection<PortEditRow>(_working.Ports.Select(PortEditRow.From));
        Applications = new ObservableCollection<ApplicationEditRow>(
            _working.Applications.Select(ApplicationEditRow.From));

        Licenses = new LicenseSettingsViewModel(main);
        Models = new AssistantModelsViewModel(main.ConfigPath);

        SelectedPort = Ports.FirstOrDefault();
        SelectedApplication = Applications.FirstOrDefault();
    }

    public string ConfigPath => _main.ConfigPath;

    /// <summary>The Callsigns tab: database mode, import and download.</summary>
    public LicenseSettingsViewModel Licenses { get; }

    /// <summary>The Models tab: the catalogue, grouped by hardware tier.</summary>
    public AssistantModelsViewModel Models { get; }

    // ------------------------------------------------------------- station

    [ObservableProperty] private string _nodeCall = "";
    [ObservableProperty] private string _nodeAlias = "";
    [ObservableProperty] private string _locator = "";
    [ObservableProperty] private string _mapComment = "";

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

    [RelayCommand]
    private void RemovePort()
    {
        if (SelectedPort is null) return;
        int index = Ports.IndexOf(SelectedPort);
        Ports.Remove(SelectedPort);
        SelectedPort = Ports.Count > 0 ? Ports[Math.Min(index, Ports.Count - 1)] : null;
    }

    // ------------------------------------------------------- applications

    public ObservableCollection<ApplicationEditRow> Applications { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedApplication))]
    private ApplicationEditRow? _selectedApplication;

    public bool HasSelectedApplication => SelectedApplication is not null;

    [RelayCommand]
    private void AddApplication()
    {
        int next = Applications.Count == 0 ? 1 : Applications.Max(a => a.ApplNum) + 1;
        var row = ApplicationEditRow.New(next, NodeCall);
        Applications.Add(row);
        SelectedApplication = row;
    }

    [RelayCommand]
    private void RemoveApplication()
    {
        if (SelectedApplication is null) return;
        int index = Applications.IndexOf(SelectedApplication);
        Applications.Remove(SelectedApplication);
        SelectedApplication = Applications.Count > 0
            ? Applications[Math.Min(index, Applications.Count - 1)]
            : null;
    }

    // ------------------------------------------------------------ network

    [ObservableProperty] private bool _aprsIsGate;
    [ObservableProperty] private bool _internetGateway;
    [ObservableProperty] private bool _winlinkRms;
    [ObservableProperty] private bool _dxCluster;
    [ObservableProperty] private bool _nodeMap;
    [ObservableProperty] private bool _snmp;
    [ObservableProperty] private bool _axipUdp;
    [ObservableProperty] private bool _telnet;
    [ObservableProperty] private bool _netRomOnHf;

    public string NetRomOnHfWarning => NetRomOnHf
        ? "NET/ROM broadcasts NODES frequently, which is poorly suited to HF. " +
          "Consider leaving this off and running NET/ROM on VHF/UHF only."
        : "";

    partial void OnNetRomOnHfChanged(bool value) => OnPropertyChanged(nameof(NetRomOnHfWarning));

    // ---------------------------------------------------------- callsigns

    // The database settings live on LicenseSettingsViewModel, which owns the
    // import and download operations as well as the mode. It is applied from
    // ApplyToConfig below so there is one place that writes configuration.

    // ----------------------------------------------------------- assistant

    [ObservableProperty] private bool _llmEnabled;
    [ObservableProperty] private string _llmModelPath = "";

    [ObservableProperty] private string _direWolfPath = "";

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
    partial void OnLlmModelPathChanged(string value) => OnPropertyChanged(nameof(LlmStatus));

    // ------------------------------------------------------------- actions

    /// <summary>Raised when the window should close; true when it saved.</summary>
    public event EventHandler<bool>? CloseRequested;

    [RelayCommand]
    private async Task ApplyAsync()
    {
        ApplyToConfig();
        await _main.SaveConfigAsync();
        await _main.ReloadConfigAsync();
        Licenses.RefreshStatus();
    }

    [RelayCommand]
    private async Task OkAsync()
    {
        await ApplyAsync();
        CloseRequested?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);

    private void ApplyToConfig()
    {
        _working.NodeCall = NodeCall.Trim().ToUpperInvariant();
        _working.NodeAlias = NodeAlias.Trim().ToUpperInvariant();
        _working.Locator = Locator.Trim().ToUpperInvariant();
        _working.MapComment = MapComment.Trim();

        _working.AprsIsGateEnabled = AprsIsGate;
        _working.InternetGatewayEnabled = InternetGateway;
        _working.WinlinkRmsEnabled = WinlinkRms;
        _working.DxClusterEnabled = DxCluster;
        _working.NodeMapEnabled = NodeMap;
        _working.SnmpEnabled = Snmp;
        _working.AxipUdpEnabled = AxipUdp;
        _working.TelnetEnabled = Telnet;
        _working.NetRomOnHfEnabled = NetRomOnHf;

        Licenses.ApplyToConfig();

        _working.LlmEnabled = LlmEnabled;
        _working.LlmModelPath = LlmModelPath.Trim();
        _working.DireWolfPath = DireWolfPath.Trim();

        _working.Ports.Clear();
        foreach (var row in Ports.OrderBy(p => p.PortNum))
            _working.Ports.Add(row.ToConfig());

        _working.Applications.Clear();
        foreach (var row in Applications.OrderBy(a => a.ApplNum))
            _working.Applications.Add(row.ToConfig());
    }
}

/// <summary>One editable application row.</summary>
public sealed partial class ApplicationEditRow : ObservableObject
{
    [ObservableProperty] private int _applNum;
    [ObservableProperty] private string _callsign = "";
    [ObservableProperty] private string _alias = "";

    public static ApplicationEditRow New(int applNum, string nodeCall) => new()
    {
        ApplNum = applNum,
        Callsign = nodeCall.Length > 0 ? $"{nodeCall}-{applNum}" : "",
        Alias = applNum == 1 ? "BBS" : $"APP{applNum}",
    };

    public static ApplicationEditRow From(ApplicationConfig config) => new()
    {
        ApplNum = config.ApplNum,
        Callsign = config.Callsign,
        Alias = config.Alias,
    };

    public ApplicationConfig ToConfig() => new()
    {
        ApplNum = ApplNum,
        Callsign = Callsign.Trim().ToUpperInvariant(),
        Alias = Alias.Trim().ToUpperInvariant(),
    };
}
