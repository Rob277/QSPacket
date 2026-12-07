using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using System.Collections.ObjectModel;

namespace QSPacket.ViewModels;

public partial class SetupMenuViewModel : ObservableObject
{
    [ObservableProperty] private string _nodeCall = "";
    [ObservableProperty] private string _nodeAlias = "";
    [ObservableProperty] private string _locator = "";
    [ObservableProperty] private string _mapComment = "";
    
    [ObservableProperty] private ObservableCollection<Models.PortViewModel> _ports = new();
    [ObservableProperty] private ObservableCollection<Models.ApplicationViewModel> _applications = new();
    
    [ObservableProperty] private bool _aprsIsGateEnabled = false;
    [ObservableProperty] private bool _internetGatewayEnabled = false;
    [ObservableProperty] private bool _winlinkRmsEnabled = false;
    [ObservableProperty] private bool _dxClusterEnabled = false;
    [ObservableProperty] private bool _nodeMapEnabled = false;
    [ObservableProperty] private bool _snmpEnabled = false;
    [ObservableProperty] private bool _axipUdpEnabled = false;
    
    [ObservableProperty] private bool _llmEnabled = false;
    [ObservableProperty] private string _llmEndpoint = "http://localhost:11434/v1/chat/completions";
    [ObservableProperty] private string _llmModel = "qwen2-0.5b";
    [ObservableProperty] private string _llmApiKey = "";

    public IRelayCommand CancelCommand { get; }
    public IRelayCommand ApplyCommand { get; }
    public IRelayCommand OkCommand { get; }
    public IRelayCommand AddPortCommand { get; }
    public IRelayCommand AddApplicationCommand { get; }

    public Views.SetupMenuWindow? Window { get; set; }

    public SetupMenuViewModel()
    {
        CancelCommand = new RelayCommand(() => Window?.Close());
        ApplyCommand = new RelayCommand(Apply);
        OkCommand = new RelayCommand(Ok);
        AddPortCommand = new RelayCommand(AddPort);
        AddApplicationCommand = new RelayCommand(AddApplication);
        
        // Initialize with one port
        Ports.Add(new Models.PortViewModel { PortNum = 1, Id = "VHF Port", ProtocolIndex = 0, ComPort = "COM1", BaudRate = "9600" });
        Applications.Add(new Models.ApplicationViewModel { ApplNum = 1, Callsign = "W4RSW-1", Alias = "BBS" });
    }

    private void Apply()
    {
        // TODO: Save config
    }

    private void Ok()
    {
        Apply();
        Window?.Close();
    }

    private void AddPort()
    {
        Ports.Add(new Models.PortViewModel { PortNum = Ports.Count + 1, Id = $"Port {Ports.Count + 1}", ProtocolIndex = 0, ComPort = $"COM{Ports.Count + 1}", BaudRate = "9600" });
    }

    private void AddApplication()
    {
        Applications.Add(new Models.ApplicationViewModel { ApplNum = Applications.Count + 1, Callsign = $"W4RSW-{Applications.Count + 1}", Alias = $"APP{Applications.Count + 1}" });
    }
}
