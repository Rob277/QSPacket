using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace QSPacket.ViewModels;

public partial class SetupWizardViewModel : ObservableObject
{
    [ObservableProperty] private string _nodeCall = "";
    [ObservableProperty] private string _nodeAlias = "";
    [ObservableProperty] private string _locator = "";
    [ObservableProperty] private int _port1Protocol = 0;
    [ObservableProperty] private string _port1ComPort = "COM1";
    [ObservableProperty] private string _port1Baud = "9600";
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
    [ObservableProperty] private bool _isLastStep = false;

    public IRelayCommand CancelCommand { get; }
    public IRelayCommand BackCommand { get; }
    public IRelayCommand NextCommand { get; }
    public IRelayCommand FinishCommand { get; }

    public Views.SetupWizardWindow? Window { get; set; }

    public SetupWizardViewModel()
    {
        CancelCommand = new RelayCommand(() => Window?.Close());
        BackCommand = new RelayCommand(() => { /* TODO */ });
        NextCommand = new RelayCommand(() => { /* TODO */ });
        FinishCommand = new RelayCommand(Finish);
    }

    private void Finish()
    {
        // TODO: Save config
        Window?.Close();
    }
}
