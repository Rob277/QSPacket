using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace QSPacket.ViewModels;

public partial class MainWindowViewModel : ObservableObject
{
    [ObservableProperty]
    private string _statusText = "Ready";

    [ObservableProperty]
    private string _outputText = "Welcome to QSPacket!\nType a command or use the Setup menu.";

    [ObservableProperty]
    private string _commandInput = "";

    [ObservableProperty]
    private object _currentView = new Views.MainView();

    public IRelayCommand SendCommandCommand { get; }
    public IRelayCommand ShowSetupWizardCommand { get; }
    public IRelayCommand ShowSetupMenuCommand { get; }
    public IRelayCommand ExitCommand { get; }
    public IRelayCommand AboutCommand { get; }

    private readonly Services.QspacketConfigParser _parser;
    private readonly Models.QspacketConfig _config;
    private readonly Core.NodeRuntime _runtime;

    public MainWindowViewModel()
    {
        var parser = new Services.QspacketConfigParser();
        _config = parser.Parse("qspacket.cfg");
        _runtime = new Core.NodeRuntime();
        
        SendCommandCommand = new RelayCommand(SendCommand);
        ShowSetupWizardCommand = new RelayCommand(ShowSetupWizard);
        ShowSetupMenuCommand = new RelayCommand(ShowSetupMenu);
        ExitCommand = new RelayCommand(() => Environment.Exit(0));
        AboutCommand = new RelayCommand(() => OutputText += "QSPacket Node Console v1.0\n");
    }

    private void SendCommand()
    {
        if (string.IsNullOrWhiteSpace(CommandInput)) return;
        OutputText += $"> {CommandInput}\n";
        var parts = CommandInput.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length > 0)
        {
            switch (parts[0].ToUpper())
            {
                case "STATUS":
                    OutputText += $"Node: {_config.NodeCall} ({_config.NodeAlias})\nLocator: {_config.Locator}\nPorts: {_config.Ports.Count}\nApps: {_config.Applications.Count}\n";
                    break;
                case "PORTS":
                    foreach (var p in _config.Ports)
                        OutputText += $"Port {p.PortNum}: {p.Id} ({p.Type}/{p.Protocol})\n";
                    break;
                case "APPS":
                    foreach (var a in _config.Applications)
                        OutputText += $"App {a.ApplNum}: {a.Callsign} ({a.Alias})\n";
                    break;
                case "WARNINGS":
                    if (_config.Warnings.Count == 0) OutputText += "No warnings.\n";
                    else foreach (var w in _config.Warnings) OutputText += $"WARN: {w}\n";
                    break;
                case "UNMAPPED":
                    if (_config.UnmappedDirectives.Count == 0) OutputText += "No unmapped directives.\n";
                    else foreach (var u in _config.UnmappedDirectives) OutputText += $"UNMAPPED: {u}\n";
                    break;
                case "NODES":
                    OutputText += "NODES table is empty (routing not implemented)\n";
                    break;
                case "ROUTES":
                    OutputText += "ROUTES table is empty (routing not implemented)\n";
                    break;
                case "MHEARD":
                    OutputText += "MHEARD list is empty\n";
                    break;
                case "INFO":
                    OutputText += $"QSPacket Node: {_config.NodeCall} ({_config.NodeAlias})\nLocator: {_config.Locator}\n";
                    break;
                case "HELP":
                    OutputText += "Commands: STATUS, PORTS, APPS, NODES, ROUTES, MHEARD, INFO, WARNINGS, UNMAPPED, HELP, CONNECT, DISCONNECT\n";
                    break;
                case "CONNECT":
                    if (parts.Length > 1)
                        OutputText += $"Connecting to {parts[1]}...\n";
                    else
                        OutputText += "Usage: CONNECT <callsign> [port]\n";
                    break;
                case "DISCONNECT":
                    OutputText += "Disconnected\n";
                    break;
                default:
                    OutputText += $"Unknown command: {parts[0]}. Type HELP for commands.\n";
                    break;
            }
        }
        CommandInput = "";
    }

    private void ShowSetupWizard()
    {
        var window = new Views.SetupWizardWindow();
        var vm = new ViewModels.SetupWizardViewModel();
        window.DataContext = vm;
        window.Show();
    }

    private void ShowSetupMenu()
    {
        var window = new Views.SetupMenuWindow();
        var vm = new ViewModels.SetupMenuViewModel();
        window.DataContext = vm;
        window.Show();
    }
}
