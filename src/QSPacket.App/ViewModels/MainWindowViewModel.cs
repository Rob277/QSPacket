using System.Collections.ObjectModel;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.App.Audio;
using QSPacket.App.Services;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using QSPacket.Core.Yapp;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The main window: a console, live tables, and the node's lifecycle.
/// </summary>
public sealed partial class MainWindowViewModel : ObservableObject, IAsyncDisposable
{
    private readonly NodeRuntime _runtime = new();
    private readonly ConfigParser _parser = new();
    private readonly CommandProcessor _commands;
    private readonly List<string> _history = [];
    private int _historyIndex;

    private PortManager? _portManager;

    /// <summary>
    /// NET/ROM level-3 routing. Owns the learned routing table and the
    /// periodic NODES broadcast.
    /// </summary>
    private NetRomService? _netRom;
    private BeaconService? _beacon;
    private LicenseDatabase? _licenses;
    private SessionManager? _sessions;
    private NodeCommandServer? _commandServer;

    /// <summary>Shared HTTP client for the LLM assistant.</summary>
    private readonly HttpClient _llmHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    /// <summary>Shared client for the internet-backed applications (WX, PROP).</summary>
    private HttpClient? _internetHttp;
    private WeatherService? _weather;
    private PropagationService? _propagation;
    private DxClusterService? _dx;
    private RmsTelnetListener? _rmsTelnet;

    // Optional network services. Each is null unless its switch is on.
    private QSPacket.Core.Internet.TelnetServer? _telnetConsole;
    private QSPacket.Core.Aprs.AprsIsClient? _aprsIs;
    private QSPacket.Core.Aprs.AprsBridge? _aprsBridge;
    private QSPacket.Core.Internet.NodeMapReporter? _nodeMap;
    private QSPacket.Core.Internet.SnmpAgent? _snmp;
    private CmsRelay? _cmsRelay;
    private ArdopGateway? _ardop;
    private ArdopSoundcardStation? _ardopStation;
    private LlmCommandService? _llmService;
    private ILlmProvider? _llmProvider;
    private string? _activeLlmModel;

    public MainWindowViewModel()
    {
        State = new NodeStateViewModel(_runtime);
        State.AppStatusProvider = ApplicationStatus;
        Monitor = new TrafficMonitorViewModel(PortIdFor);

        // Slot 1 is the console and is never dropped, so the tab strip always
        // holds a live connection to the node itself.
        var consoleTab = new TerminalTabViewModel(1, "Console", isConsole: true) { IsConnected = true };
        Terminals.Add(consoleTab);
        SelectedTerminal = consoleTab;
        Config = new QspacketConfig();
        _commands = new CommandProcessor(_runtime, Config, null, PortNumber => _portManager?.IsPortRunning(PortNumber) ?? false);

        ConfigPath = DefaultConfigPath();

        Yapp = new YappTransferViewModel(
            (portNum, remote, frame) => _sessions?.SendBytes(portNum, remote, frame) ?? false,
            new YappOptions
            {
                // Beside the configuration, so received files land somewhere a
                // sysop can find them instead of the working directory.
                ReceiveDirectory = Path.Combine(Path.GetDirectoryName(ConfigPath) ?? ".", "downloads"),
            });

        Yapp.Finished += (_, message) => AppendLine(ConsoleLineKind.Info, message);
        Yapp.Line += (_, text) => AppendLine(ConsoleLineKind.Info, $"YAPP: {text}");

        AppendBanner();
    }

    // ------------------------------------------------------------------ bindings

    public NodeStateViewModel State { get; }

    /// <summary>
    /// The all-ports frame trace shown in place of a table when its bar is open.
    /// </summary>
    public TrafficMonitorViewModel Monitor { get; }

    /// <summary>Port id for the monitor; the number stands in when unconfigured.</summary>
    private string PortIdFor(int portNum) =>
        Config.Ports.FirstOrDefault(p => p.PortNum == portNum)?.Id ?? $"port {portNum}";

    /// <summary>
    /// Conversation tabs. The first is the local console; the rest are AX.25
    /// sessions the operator opened from here.
    /// </summary>
    public ObservableCollection<TerminalTabViewModel> Terminals { get; } = [];

    /// <summary>Ports offered in the connect bar.</summary>
    public ObservableCollection<PortOption> ConnectPorts { get; } = [];

    [ObservableProperty] private TerminalTabViewModel? _selectedTerminal;
    [ObservableProperty] private bool _isConnectBarOpen;
    [ObservableProperty] private string _connectCall = "";
    [ObservableProperty] private PortOption? _connectPort;

    /// <summary>
    /// Hint for the entry box. The same box sends a node command in the console
    /// tab and a message in a session tab, so it should say which it is.
    /// </summary>
    public string EntryHint => SelectedTerminal is { IsConsole: false } tab
        ? $"Type a message to {tab.RemoteCall} — Enter sends it"
        : "Type a command — HELP lists them, ↑ recalls history";

    partial void OnSelectedTerminalChanged(TerminalTabViewModel? value)
    {
        foreach (var tab in Terminals)
            tab.IsSelected = ReferenceEquals(tab, value);

        OnPropertyChanged(nameof(EntryHint));
    }

    // ---------------------------------------------------------------------- yapp

    /// <summary>The YAPP transfer running on the open session, if there is one.</summary>
    public YappTransferViewModel Yapp { get; }

    [ObservableProperty] private bool _isYappBarOpen;

    [RelayCommand]
    private void ToggleYapp() => IsYappBarOpen = !IsYappBarOpen;

    /// <summary>Arms the open session for a file the far end will send.</summary>
    [RelayCommand]
    private void StartYappReceive()
    {
        if (YappTab() is not { } tab)
        {
            AppendLine(ConsoleLineKind.Warning, "Connect to a station first: YAPP runs over a session.");
            return;
        }

        if (Yapp.IsActive)
        {
            AppendLine(ConsoleLineKind.Warning, "A YAPP transfer is already running on this session.");
            return;
        }

        Yapp.ArmReceive(tab.PortNum, tab.RemoteCall);
        AppendLine(ConsoleLineKind.Info,
            $"YAPP: waiting for {tab.RemoteCall} to send a file. Files arrive in {Yapp.ReceiveDirectory}.");
    }

    [RelayCommand]
    private void CancelYapp() => Yapp.Cancel();

    /// <summary>Sends a file the operator has picked over the open session.</summary>
    public void SendYappFile(string path)
    {
        if (YappTab() is not { } tab)
        {
            AppendLine(ConsoleLineKind.Warning, "Connect to a station first: YAPP runs over a session.");
            return;
        }

        if (Yapp.IsActive)
        {
            AppendLine(ConsoleLineKind.Warning, "A YAPP transfer is already running on this session.");
            return;
        }

        try
        {
            Yapp.SendFile(path, tab.PortNum, tab.RemoteCall);
            AppendLine(ConsoleLineKind.Info, $"YAPP: sending {Path.GetFileName(path)} to {tab.RemoteCall}.");
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Error, $"YAPP could not send {Path.GetFileName(path)}: {ex.Message}");
        }
    }

    /// <summary>Advances the transfer's inactivity timer; the window drives this.</summary>
    public void TickYapp(TimeSpan elapsed) => Yapp.Tick(elapsed);

    private TerminalTabViewModel? YappTab() =>
        SelectedTerminal is { IsConsole: false, IsConnected: true } tab ? tab : null;

    public QspacketConfig Config { get; private set; }

    /// <summary>
    /// The licence database, once loaded. Exposed so the setup screen can
    /// import into it and report its size.
    /// </summary>
    public LicenseDatabase? Licenses => _licenses;

    [ObservableProperty] private string _configPath = "";
    [ObservableProperty] private string _commandInput = "";

    /// <summary>
    /// True while the assistant is working on a line. Send is disabled for the
    /// wait, so the same question cannot be asked twice by a second Enter.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsAssistantBar))]
    [NotifyPropertyChangedFor(nameof(AssistantBarText))]
    private bool _isAssistantBusy;

    /// <summary>
    /// The action the assistant wants to run, waiting for a yes or a no in the
    /// bar above the command box. Empty when nothing is waiting.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingAction))]
    [NotifyPropertyChangedFor(nameof(ShowsAssistantBar))]
    [NotifyPropertyChangedFor(nameof(AssistantBarText))]
    private string _pendingAction = "";

    public bool HasPendingAction => PendingAction.Length > 0;

    public bool ShowsAssistantBar => IsAssistantBusy || HasPendingAction;

    public string AssistantBarText => IsAssistantBusy
        ? "The assistant is working on this line..."
        : $"The assistant wants to run: {PendingAction}";

    partial void OnIsAssistantBusyChanged(bool value) => SendCommandCommand.NotifyCanExecuteChanged();

    /// <summary>
    /// The whole console as text, for copying to a file. Built on demand: the
    /// view draws <see cref="Lines"/> directly, so appending a line no longer
    /// rebuilds a 5,000-line string.
    /// </summary>
    public string OutputText =>
        string.Join(Environment.NewLine, Lines.Select(line => $"[{line.Timestamp}] {line.Text}"));
    [ObservableProperty] private string _statusMessage = "Ready";

    /// <summary>Selected real node-table tab, shared with the desktop view.</summary>
    [ObservableProperty] private int _selectedTableIndex;

    /// <summary>True once the config has been read and ports have been started.</summary>
    [ObservableProperty] private bool _isRunning;

    [ObservableProperty] private bool _isFirstRun;

    /// <summary>
    /// Console lines, kept separately so the view can colour them by kind.
    /// </summary>
    public ObservableCollection<ConsoleLine> Lines { get; } = [];

    /// <summary>Raised when a modal window should be shown.</summary>
    public event EventHandler<string>? WindowRequested;

    // -------------------------------------------------------------------- startup

    public static string DefaultConfigPath()
    {
        // Cross-platform: never a hardcoded drive letter.
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "QSPacket");
        return Path.Combine(dir, "qspacket.cfg");
    }

    /// <summary>
    /// Brings the APPLICATION callsigns back under the node's own base call.
    /// <para>
    /// An application is answered on the node's callsigns, so GB7TST-1 on a node
    /// called W4RSW-7 is an address the node does not hold. The base may be left
    /// over from a configuration written before the node call was set, or from a
    /// node call changed in Setup, and nothing would ever answer it. The SSID is
    /// what the sysop actually chose, so it is kept. A command-only slot is never
    /// dialled and gets no callsign at all.
    /// </para>
    /// </summary>
    /// <returns>True when a callsign changed, so the file can be rewritten.</returns>
    private bool NormaliseApplications()
    {
        bool changed = false;

        foreach (var application in Config.Applications)
        {
            string before = application.Callsign;

            application.Callsign = application.AnswersOnSsid
                ? ApplicationEditRow.AlignToNodeBase(
                    ApplicationEditRow.CorrectedCallsign(before, Config.NodeCall),
                    Config.NodeCall)
                : "";

            if (!string.Equals(before, application.Callsign, StringComparison.OrdinalIgnoreCase))
            {
                string now = application.Callsign.Length == 0 ? "none" : application.Callsign;
                string was = before.Length == 0 ? "none" : before;
                AppendLine(ConsoleLineKind.Info,
                    $"Application {application.Alias}: callsign {was} -> {now}.");
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Loads configuration and starts the node. A missing config is a first
    /// run, not an error: the wizard is offered instead.
    /// </summary>
    public async Task StartAsync()
    {
        StatusMessage = "Loading configuration…";

        Config = _parser.ParseFile(ConfigPath);

        if (NormaliseApplications()) await SaveConfigAsync();

        _commands.UpdateConfig(Config);
        State.ApplyConfig(Config);
        _runtime.ApplyConfig(Config);

        IsFirstRun = Config.NodeCall.Length == 0;

        AppendLine(ConsoleLineKind.Info, $"Configuration: {ConfigPath}");

        foreach (var diagnostic in Config.Diagnostics)
            AppendLine(SeverityToKind(diagnostic.Severity), diagnostic.ToString());

        if (IsFirstRun)
        {
            AppendLine(ConsoleLineKind.Info, "");
            AppendLine(ConsoleLineKind.Info, "This looks like a first run: no NODECALL is set.");
            AppendLine(ConsoleLineKind.Info, "Open File → Setup Wizard to configure the node.");
            StatusMessage = "First run — setup required";
            return;
        }

        await LoadLicenseDatabaseAsync();
        StartLlm();
        await StartPortsAsync();

        // Traffic counters are bumped without a state change, so the TX and RX
        // lamps need their own tick to go out again.
        State.StartActivityTimer();

        IsRunning = true;
        StatusMessage = "Running";
        AppendLine(ConsoleLineKind.Info, "Type HELP for the command list.");
    }

    // --------------------------------------------------------------- LLM

    /// <summary>
    /// Starts the LLM assistant if configured and enabled.
    /// </summary>
    private void StartLlm()
    {
        if (!Config.LlmEnabled)
        {
            StopLlm();
            return;
        }

        // A configured path wins; otherwise a GGUF dropped in a models
        // folder is used, beside the executable first and beside the
        // configuration second. Nothing here touches the network.
        var location = ModelResolver.Resolve(
            Config, AppContext.BaseDirectory, Path.GetDirectoryName(ConfigPath) ?? ".");

        if (!location.IsAvailable)
        {
            StopLlm();
            AppendLine(ConsoleLineKind.Info, location.Ambiguous
                ? "Several GGUF files are in the models folder, so none was chosen. " +
                  "Set LLMMODEL to the one to use."
                : "No assistant model is installed, so the assistant is off. The node and " +
                  "its commands are unaffected. Put a GGUF in the models folder, or set " +
                  "LLMMODEL to a model file or a remote endpoint.");
            return;
        }

        string path = location.Path!;
        // Keep the existing weights resident when unrelated settings change.
        if (_llmProvider is { IsAvailable: true } &&
            string.Equals(_activeLlmModel, path, StringComparison.Ordinal))
            return;

        StopLlm();
        try
        {
            ILlmProvider provider;
            string displayModel;

            if (path.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                // HTTP endpoint: OpenAI-compatible API.
                var parts = path.Split('|');
                string endpoint = parts[0];
                string model = parts.Length > 1 ? parts[1] : "default";
                string? apiKey = parts.Length > 2 ? parts[2] : null;
                provider = new OpenAiLlmProvider(_llmHttp, endpoint, model, apiKey);
                displayModel = model;
            }
            else if (File.Exists(path))
            {
                // Local GGUF file.
                var local = new LocalLlmProvider(path);
                provider = local;
                displayModel = Path.GetFileName(path);
            }
            else
            {
                AppendLine(ConsoleLineKind.Warning,
                    $"LLM model path '{path}' is not a URL and no file was found there. " +
                    "The assistant will not start.");
                _commands.Llm = null;
                return;
            }

            _llmProvider = provider;
            _activeLlmModel = path;
            _llmService = new LlmCommandService(
                provider,
                () => Config,
                _runtime,
                cmd => _commands.ExecuteAsync(cmd).GetAwaiter().GetResult());
            _llmService.UseConcisePrompt = !path.StartsWith("http");
            _commands.Llm = _llmService;

            if (_commandServer is not null) _commandServer.Llm = _llmService;

            // Say once, where the assistant announces itself, what a floor-tier
            // model will not do well. A caveat repeated on every request would
            // be noise; said once at startup it sets the expectation.
            string caution = location.Source == ModelSource.Remote
                ? ""
                : ModelCatalog.CautionForFileName(Path.GetFileName(path)) is { Length: > 0 } limited
                    ? " " + limited
                    : "";

            AppendLine(ConsoleLineKind.Info, $"LLM assistant ready ({(File.Exists(path) ? "local, model loaded" : "remote")}: {displayModel}).{caution}");
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Warning, $"Could not start LLM assistant: {ex.Message}");
            StopLlm();
        }
    }

    /// <summary>
    /// Stops the LLM assistant on shutdown.
    /// </summary>
    private void StopLlm()
    {
        _commands.Llm = null;
        if (_commandServer is not null) _commandServer.Llm = null;
        _llmService = null;
        _llmProvider?.Dispose();
        _llmProvider = null;
        _activeLlmModel = null;
    }

    private async Task LoadLicenseDatabaseAsync()
    {
        string dataDir = Path.GetDirectoryName(ConfigPath) ?? ".";
        _licenses = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = Config.CallsignDbMode,
            OnDemandLookupEnabled = Config.CallsignDbOnDemandLookupEnabled,
            DatabasePath = Path.Combine(dataDir, "licenses.json"),
            CachePath = Path.Combine(dataDir, "license-cache.json"),
        });

        // Hand the database to the command processor, or LOOKUP would report
        // that no database is loaded even though one is sitting in memory.
        _commands.UpdateLicenses(_licenses);

        if (Config.CallsignDbMode == CallsignDbMode.FullLocalDatabase)
        {
            bool loaded = await _licenses.LoadAsync(_licenses.Options.DatabasePath);
            AppendLine(loaded ? ConsoleLineKind.Info : ConsoleLineKind.Warning,
                loaded
                    ? $"Licence database: {_licenses.RecordCount:N0} records"
                    : "Licence database is in full-local mode but no database file was found. " +
                      "Import one from Setup → Callsigns, or the node cannot verify callsigns.");
        }
        else
        {
            await _licenses.LoadCacheAsync(_licenses.Options.CachePath);
            AppendLine(ConsoleLineKind.Info,
                $"Licence database: {DescribeMode(Config.CallsignDbMode)} " +
                $"({_licenses.CacheCount:N0} cached)");
        }
    }

    private static string DescribeMode(CallsignDbMode mode) => mode switch
    {
        CallsignDbMode.FullLocalDatabase => "full local database",
        CallsignDbMode.CacheWithLookup => "cache with lookup",
        _ => "cache only",
    };

    /// <summary>
    /// Rebuilds the licence database after the sysop changes its settings.
    /// Called when the setup screen saves, so a mode change takes effect
    /// without a restart.
    /// </summary>
    public async Task ReloadLicenseDatabaseAsync()
    {
        await LoadLicenseDatabaseAsync();
    }

    private async Task StartPortsAsync()
    {
        _portManager = new PortManager(_runtime, Config.DireWolfPath);
        Monitor.Attach(_portManager);
        _portManager.PortStateChanged += (_, e) =>
            AppendLine(e.IsActive ? ConsoleLineKind.Info : ConsoleLineKind.Warning,
                $"Port {e.PortNum}: {(e.IsActive ? "up" : $"down — {e.Message}")}");

        // AXIPUDP is the master switch for internet linking. A link the sysop
        // has switched off is reported as held back rather than opened behind
        // their back, and it says so instead of looking like broken hardware.
        var portsToOpen = Config.Ports
            .Where(p => Config.AxipUdpEnabled || !PortTypes.IsUdpLink(p.Type))
            .ToList();

        if (!Config.AxipUdpEnabled)
        {
            foreach (var port in Config.Ports.Where(p => PortTypes.IsUdpLink(p.Type)))
            {
                _runtime.SetPortState(port.PortNum, active: false,
                    reason: "AXIPUDP is off in Setup, so this AXUDP link was not opened.");
            }
        }

        await _portManager.OpenAllAsync(portsToOpen);

        foreach (var port in _runtime.Ports.Where(p => !p.IsActive))
            AppendLine(ConsoleLineKind.Warning, $"Port {port.PortNum} ({port.Id}): {port.StatusMessage}");

        StartNetRom();

        StartBeacons();

        await StartSessionsAsync();
    }

    /// <summary>
    /// Starts NET/ROM routing: hearing neighbours' NODES broadcasts, and
    /// originating our own on the configured interval.
    /// <para>
    /// Started after the ports are open, because it listens on the port layer's
    /// frame stream and broadcasts through it. Started even when no licence
    /// database is loaded: routing is a layer-3 concern and has nothing to do
    /// with who is allowed to connect.
    /// </para>
    /// </summary>
    private void StartBeacons()
    {
        if (_portManager is null) return;

        _beacon = new BeaconService(_runtime, _portManager, () => Config);
        _beacon.Logged += (_, e) => AppendLine(ConsoleLineKind.Info, $"[BEACON] {e.Message}");
        _beacon.Start();
    }

    private void StartNetRom()
    {
        if (_portManager is null) return;

        _netRom = new NetRomService(_runtime, _portManager, () => Config);

        _netRom.Logged += (_, e) => AppendLine(ConsoleLineKind.Warning, $"[NET/ROM] {e.Message}");

        _netRom.CircuitOpened += (_, e) =>
        {
            AppendLine(ConsoleLineKind.Info,
                $"NET/ROM circuit {(e.IsInbound ? "from" : "to")} {e.OriginatingUser} on {e.PortId}");

            // A station that routed here over NET/ROM is a station at the node,
            // so it gets the node prompt. Without this it is connected to a node
            // that never speaks to it.
            if (!e.IsInbound || _commandServer is null) return;

            try
            {
                _commandServer.AttachCircuit(e.Circuit, e.PortNum, e.PortId, e.OriginatingUser);
            }
            catch (Exception ex)
            {
                // A circuit that cannot be greeted must not take the node down.
                AppendLine(ConsoleLineKind.Warning,
                    $"Could not greet {e.OriginatingUser} over NET/ROM: {ex.Message}");
            }
        };

        // Let the console report and probe routing state.
        _commands.NetRom = _netRom;

        // Let the RF command server connect onward via NET/ROM.
        if (_commandServer is not null) _commandServer.NetRom = _netRom;

        _netRom.Start();

        var interval = Config.NodesIntervalMinutes;
        AppendLine(ConsoleLineKind.Info,
            $"NET/ROM routing started: NODES broadcasts every {interval} minute(s)" +
            (Config.NetRomOnHfEnabled ? ", including HF ports." : ", VHF/UHF ports only."));
    }

    /// <summary>
    /// Starts the mailbox and whatever is configured to use it.
    /// <para>
    /// A BBS is an <c>APPLICATION</c> whose alias is BBS; without one the node
    /// has no <c>B</c> command. The Winlink gateway is a separate slot that
    /// shares the same message store, so an RMS-only node gets a store and a
    /// gateway without a BBS, and a BBS-only node gets no gateway. Neither
    /// needs a Winlink access key: that is only for the CMS link.
    /// </para>
    /// </summary>
    private async Task StartBbsAsync()
    {
        // A reload rebuilds this service; the old socket must be closed first,
        // or the second bind fails with a port already in use, and the modem
        // link must be released before a new one is asked for.
        await StopRmsTelnetAsync();
        await StopCmsRelayAsync();
        await StopArdopAsync();

        var bbsApplication = Config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase));

        var rmsApplication = Config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase));

        if (bbsApplication is null && rmsApplication is null)
        {
            BbsState = "No BBS is configured.";
            BbsStatus = "not configured";
            _bbs = null;
            if (_commandServer is not null)
            {
                _commandServer.Bbs = null;
                _commandServer.BbsForwarding = null;
                _commandServer.Rms = null;
            }
            State.Refresh();
            return;
        }

        string dataDir = Path.GetDirectoryName(ConfigPath) ?? ".";
        string storePath = Path.Combine(dataDir, "bbs-messages.json");

        // The store belongs to the mailbox, not to the BBS command: a node that
        // runs only the gateway still needs somewhere to hold what it accepts.
        string storeCall = (bbsApplication ?? rmsApplication)!.Callsign.Trim().ToUpperInvariant();

        try
        {
            _bbsStore = new BbsStore(storePath, storeCall);
            await _bbsStore.LoadAsync();

            // The user list sits beside the messages: name, QTH, ZIP and the
            // home BBS a caller's mail is routed through.
            _bbsUsers = new BbsUserStore(Path.Combine(dataDir, "bbs-users.json"));
            await _bbsUsers.LoadAsync();

            // The configured partners, read afresh: a peer added while the node
            // runs must be seen by routing and by the listings alike.
            Func<IReadOnlyList<string>> neighbours =
                () => [.. Config.ForwardPeers.Select(peer => peer.Callsign)];

            if (bbsApplication is not null)
            {
                _bbs = new BbsService(
                    _bbsStore, bbsApplication.Callsign, bbsApplication.Alias,
                    users: _bbsUsers, neighbours: neighbours);
                if (_commandServer is not null) _commandServer.Bbs = _bbs;

                // Wire BBS forwarding: the command server's FWD command uses
                // this. Per-peer route policy comes from the config.
                var forwarding = new BbsForwardingService(
                    _bbsStore,
                    bbsApplication.Callsign,
                    (message, peer) =>
                    {
                        var entry = Config.ForwardPeers.FirstOrDefault(p =>
                            string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase));
                        if (entry is null) return message.Type == Packet.Fbb.B2MessageType.Bulletin;
                        if (entry.ForwardPersonalMail) return true;
                        return message.Type == Packet.Fbb.B2MessageType.Bulletin;
                    },
                    _bbsUsers,
                    neighbours);
                if (_commandServer is not null) _commandServer.BbsForwarding = forwarding;

                BbsStatus = "running";
                BbsState = $"{bbsApplication.Callsign} ({bbsApplication.Alias}), {_bbsStore.Count} message(s)";
                AppendLine(ConsoleLineKind.Info,
                    $"BBS started: {bbsApplication.Callsign} ({bbsApplication.Alias}), " +
                    $"{_bbsStore.Count} message(s) held");

                // Start the scheduled forwarding loop if an interval is configured.
                if (Config.ForwardIntervalMinutes > 0)
                {
                    _ = ScheduleForwardAsync();
                    AppendLine(ConsoleLineKind.Info,
                        $"BBS forwarding scheduled every {Config.ForwardIntervalMinutes} minute(s)");
                }
            }
            else
            {
                _bbs = null;
                if (_commandServer is not null)
                {
                    _commandServer.Bbs = null;
                    _commandServer.BbsForwarding = null;
                }
                BbsStatus = "not configured";
                BbsState = "No BBS is configured; the mailbox is held for the RMS gateway.";
            }

            StartRmsGateway(rmsApplication);
        }
        catch (Exception ex)
        {
            // A corrupt message store must not stop the node: the radio part
            // still works, and the sysop needs to be told what is wrong.
            BbsStatus = "failed";
            BbsState = "The mailbox failed to start.";
            AppendLine(ConsoleLineKind.Error, $"The message store could not start: {ex.Message}");
            _bbs = null;
            if (_commandServer is not null)
            {
                _commandServer.Bbs = null;
                _commandServer.BbsForwarding = null;
                _commandServer.Rms = null;
            }
        }

        // The dashboard's application box shows this, so it has to reflect the
        // outcome either way.
        State.Refresh();
    }

    /// <summary>
    /// Starts the Winlink gateway when the RMS slot exists and the switch is on.
    /// No key is consulted: packet peer-to-peer needs none, and the access key
    /// only ever belongs to the CMS link.
    /// </summary>
    private void StartRmsGateway(ApplicationConfig? rmsApplication)
    {
        if (_commandServer is null) return;

        if (rmsApplication is null)
        {
            _commandServer.Rms = null;
            return;
        }

        if (!Config.WinlinkRmsEnabled)
        {
            // The switch is the gateway's on/off, for both the radio and the
            // telnet port. With it off, dialling the callsign gets the page
            // that says exactly that.
            _commandServer.Rms = null;
            AppendLine(ConsoleLineKind.Info, "RMS gateway is switched off in Setup > Network.");
            return;
        }

        if (_bbsStore is null)
        {
            _commandServer.Rms = null;
            return;
        }

        string rmsCall = rmsApplication.Callsign.Trim().ToUpperInvariant();

        _commandServer.Rms = new RmsService(
            _bbsStore,
            rmsCall,
            () => RmsSetup.Status(
                rmsCall, enabled: true,
                Config.CmsPassword.Length > 0, p2pReady: true,
                cmsReady: Config.CmsPollMinutes > 0 && Config.CmsPassword.Length > 0),
            message => AppendLine(ConsoleLineKind.Info, message));

        string cmsState = Config.CmsPollMinutes <= 0
            ? "CMS relay off (CMSPOLL=0)"
            : Config.CmsPassword.Length > 0
                ? $"CMS relay on, every {Config.CmsPollMinutes} minute(s)"
                : "CMS relay configured, but CMSPASSWORD is empty";

        AppendLine(ConsoleLineKind.Info,
            $"RMS gateway: packet B2F on {rmsCall} (no key needed), attachments allowed; {cmsState}");

        if (Config.RmsTelnetPort > 0)
            StartRmsTelnet(_commandServer.Rms, rmsCall);

        StartCmsRelay(rmsCall);

        if (Config.ArdopEnabled)
            _ = StartArdopAsync(_commandServer.Rms);
    }

    /// <summary>
    /// Starts the CMS mail exchange when the sysop configured one.
    /// <para>
    /// This is the only part of the gateway that reaches the internet, so it is
    /// off unless CMSPOLL names an interval and the Winlink credential is
    /// present. A missing credential is reported, not guessed at: the CMS
    /// itself decides whether the account is authorised.
    /// </para>
    /// </summary>
    private void StartCmsRelay(string callsign)
    {
        if (Config.CmsPollMinutes <= 0 || _bbsStore is null) return;

        string password = Config.CmsPassword.Trim();

        if (password.Length == 0)
        {
            AppendLine(ConsoleLineKind.Info,
                "CMS relay is configured but not started: no Winlink password is set for " +
                "the gateway account.");
            return;
        }

        try
        {
            var options = new CmsOptions(
                callsign, password, Config.CmsHost.Trim(), Config.CmsPort);

            _cmsRelay = new CmsRelay(
                options, _bbsStore, TimeSpan.FromMinutes(Config.CmsPollMinutes),
                message => AppendLine(ConsoleLineKind.Info, message));

            _cmsRelay.Start();

            AppendLine(ConsoleLineKind.Info,
                $"CMS relay: exchanging with {Config.CmsHost}:{Config.CmsPort} every " +
                $"{Config.CmsPollMinutes} minute(s).");
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            _cmsRelay = null;
            AppendLine(ConsoleLineKind.Error, $"CMS relay could not start: {ex.Message}");
        }
    }

    private async Task StopCmsRelayAsync()
    {
        if (_cmsRelay is null) return;

        CmsRelay relay = _cmsRelay;
        _cmsRelay = null;

        await relay.DisposeAsync();
    }

    /// <summary>
    /// Opens the Winlink telnet P2P port, when the sysop asked for one. The
    /// listener is the same gateway the radio reaches, so mail is not duplicated
    /// and a session over TCP behaves exactly like one over AX.25.
    /// </summary>
    private void StartRmsTelnet(RmsService gateway, string callsign)
    {
        IPAddress bind = Config.RmsTelnetBind.Trim().ToLowerInvariant() switch
        {
            "" or "loopback" or "localhost" => IPAddress.Loopback,
            "any" or "0.0.0.0" or "*" => IPAddress.Any,
            _ => IPAddress.TryParse(Config.RmsTelnetBind.Trim(), out var address)
                ? address
                : IPAddress.Loopback,
        };

        try
        {
            _rmsTelnet = new RmsTelnetListener(
                gateway, bind, Config.RmsTelnetPort, Config.RmsTelnetPassword,
                message => AppendLine(ConsoleLineKind.Info, message));

            _rmsTelnet.Start();

            AppendLine(ConsoleLineKind.Info,
                $"RMS telnet P2P: {callsign} on {bind}:{_rmsTelnet.Port}" +
                (Config.RmsTelnetPassword.Length > 0 ? " (password required)" : ""));
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            // A busy port is a configuration fault, not a reason to lose the
            // radio gateway that is already running.
            _rmsTelnet = null;
            AppendLine(ConsoleLineKind.Error,
                $"RMS telnet listener could not start on {Config.RmsTelnetBind}:" +
                $"{Config.RmsTelnetPort}: {ex.Message}");
        }
    }

    /// <summary>
    /// Starts the HF side of the gateway: ARDOP, the same mailbox and B2F
    /// exchange the VHF packet port serves.
    /// <para>
    /// The modem is either a separate program (ardopcf) or, with
    /// ARDOPMODEM=INTERNAL, this program's own modem on the PC's soundcard. In
    /// both cases the gateway talks to a loopback host interface. Failing to
    /// start it is a configuration or cabling fault, not a reason to stop the
    /// packet gateway: it is logged and the node carries on.
    /// </para>
    /// </summary>
    private async Task StartArdopAsync(RmsService gateway)
    {
        string callsign = Config.ArdopCallsign.Trim().ToUpperInvariant();

        if (callsign.Length == 0)
        {
            AppendLine(ConsoleLineKind.Error,
                "ARDOP is enabled but ARDOPCALL is empty, so the HF gateway will not start.");
            return;
        }

        ArdopSoundcardStation? station = null;

        try
        {
            string host = Config.ArdopHost;
            int commandPort = Config.ArdopCommandPort;
            int dataPort = Config.ArdopDataPort;

            if (Config.ArdopModem == "INTERNAL")
            {
                if (!ArdopAudio.Supported)
                {
                    AppendLine(ConsoleLineKind.Error,
                        "The internal ARDOP modem needs Windows soundcard access; " +
                        "use ARDOPMODEM=EXTERNAL on this computer.");
                    return;
                }

                station = ArdopSoundcardStation.Start(
                    $"{callsign} internal modem",
                    Config.ArdopGrid,
                    Config.ArdopCapture,
                    Config.ArdopPlayback,
                    Config.ArdopPtt,
                    Config.ArdopPttPort);

                host = "127.0.0.1";
                commandPort = station.CommandPort;
                dataPort = station.DataPort;

                AppendLine(ConsoleLineKind.Info,
                    $"ARDOP internal modem listening on soundcard devices " +
                    $"{Config.ArdopCapture}/{Config.ArdopPlayback}, PTT {Config.ArdopPtt}.");
            }

            var ardop = new ArdopGateway(
                gateway, callsign, host, commandPort, dataPort,
                Config.ArdopBandwidth, Config.ArdopBusyBlock,
                message => AppendLine(ConsoleLineKind.Info, message));

            await ardop.StartAsync();
            _ardop = ardop;
            _ardopStation = station;

            // HFCALL needs a mailbox to exchange: the forwarding service is
            // that mailbox, so a node without a BBS has nothing to call with.
            if (_commandServer?.BbsForwarding is { } forwarding)
            {
                _commandServer.Ardop = new ArdopClient(
                    ardop, forwarding, message => AppendLine(ConsoleLineKind.Info, message));
            }
            else
            {
                // Inbound Winlink works without a mailbox; calling out needs
                // one to exchange, so say which half is running.
                AppendLine(ConsoleLineKind.Info,
                    "ARDOP is answering inbound stations; HFCALL needs a BBS mailbox.");
            }
        }
        catch (Exception ex) when (ex is IOException or SocketException or
                                   ArgumentException or InvalidOperationException or
                                   UnauthorizedAccessException or TimeoutException)
        {
            if (station is not null) await station.DisposeAsync().ConfigureAwait(false);

            AppendLine(ConsoleLineKind.Error,
                $"ARDOP HF gateway could not start: {ex.Message}");
        }
    }

    private async Task StopArdopAsync()
    {
        if (_ardop is null) return;

        ArdopGateway gateway = _ardop;
        _ardop = null;

        if (_commandServer is not null) _commandServer.Ardop = null;

        await gateway.DisposeAsync();

        if (_ardopStation is { } station)
        {
            _ardopStation = null;
            await station.DisposeAsync();
        }
    }

    // ---------------------------------------------- telnet, APRS, map and SNMP

    /// <summary>
    /// Starts the four optional network services. Each is off unless its switch
    /// is on, and each failure is logged and survived: a busy SNMP port must not
    /// take the node off the air.
    /// </summary>
    private async Task StartNetServicesAsync()
    {
        await StopNetServicesAsync();

        StartTelnetConsole();
        StartAprsGateway();
        StartNodeMap();
        StartSnmp();
    }

    /// <summary>Turns a configured bind address into the one the listeners use.</summary>
    private static IPAddress NetBind(string text) => text.Trim().ToLowerInvariant() switch
    {
        "" or "loopback" or "localhost" => IPAddress.Loopback,
        "any" or "0.0.0.0" or "*" => IPAddress.Any,
        _ => IPAddress.TryParse(text.Trim(), out var address) ? address : IPAddress.Loopback,
    };

    private void StartTelnetConsole()
    {
        if (!Config.TelnetEnabled || _commandServer is null) return;

        if (Config.TelnetPort <= 0)
        {
            AppendLine(ConsoleLineKind.Warning,
                "Telnet console is switched on but TELNETPORT is 0, so no listener was opened.");
            return;
        }

        IPAddress bind = NetBind(Config.TelnetBind);

        try
        {
            _telnetConsole = new QSPacket.Core.Internet.TelnetServer(
                new NodeTelnetConsole(_commandServer), bind, Config.TelnetPort,
                log: message => AppendLine(ConsoleLineKind.Info, message));

            _telnetConsole.Start();

            AppendLine(ConsoleLineKind.Info,
                $"Telnet console open on {bind}:{_telnetConsole.Port}; callers log in with a callsign, " +
                "and sysop commands still need PASSWORD.");

            // A console caller is not licence-checked: there is no AX.25 port to
            // check against. On loopback that is the sysop's own machine; on any
            // other address it is an open door, and the log has to say so.
            if (!bind.Equals(IPAddress.Loopback) && !bind.Equals(IPAddress.IPv6Loopback))
            {
                AppendLine(ConsoleLineKind.Warning,
                    $"Telnet console is reachable from the network on {bind}: callers are not " +
                    "licence-checked and can read the node's tables. Only sysop commands need PASSWORD.");
            }
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            _telnetConsole = null;
            AppendLine(ConsoleLineKind.Error,
                $"Telnet console could not start on {Config.TelnetBind}:{Config.TelnetPort}: {ex.Message}");
        }
    }

    private void StartAprsGateway()
    {
        if (!Config.AprsIsGateEnabled) return;

        string call = Config.NodeCall.Trim().ToUpperInvariant();

        if (call.Length == 0)
        {
            AppendLine(ConsoleLineKind.Warning,
                "APRS-IS is switched on but this node has no callsign, so the gateway did not start.");
            return;
        }

        _aprsIs = new QSPacket.Core.Aprs.AprsIsClient(
            Config.AprsIsHost, Config.AprsIsPort, call,
            QSPacket.Core.Aprs.AprsPasscode.Of(call), Config.AprsIsFilter,
            log: message => AppendLine(ConsoleLineKind.Info, $"APRS-IS: {message}"));

        _aprsBridge = new QSPacket.Core.Aprs.AprsBridge(
            () => Config.AprsRfPort,
            port => _portManager!.IsPortRunning(port),
            (port, bytes, token) => _portManager!.SendAsync(port, bytes, token),
            (line, token) => _aprsIs!.SendAsync(line, token),
            call,
            message => AppendLine(ConsoleLineKind.Info, message));

        _aprsIs.PacketReceived += line => _ = _aprsBridge!.OnInternetLineAsync(line);
        _portManager!.FrameReceived += OnAprsFrame;

        _aprsIs.Start();

        AppendLine(ConsoleLineKind.Info, Config.AprsRfPort > 0
            ? $"APRS-IS gateway: {call} gating port {Config.AprsRfPort} to " +
              $"{Config.AprsIsHost}:{Config.AprsIsPort}"
            : $"APRS-IS gateway: {call} connecting to {Config.AprsIsHost}:{Config.AprsIsPort}, " +
              "but no APRSISRFPORT is set, so nothing will be transmitted.");
    }

    private void OnAprsFrame(object? sender, PortFrameEventArgs e)
    {
        if (_aprsBridge is null) return;

        if (!Packet.Ax25.Ax25Frame.TryParse(
                e.Frame, Packet.Core.Ax25ParseOptions.Lenient, out var frame))
            return;

        _ = _aprsBridge.OnRadioFrameAsync(e.PortNum, frame);
    }

    private void StartNodeMap()
    {
        if (!Config.NodeMapEnabled) return;

        string call = Config.NodeCall.Trim().ToUpperInvariant();
        string locator = Config.Locator.Trim().ToUpperInvariant();

        if (call.Length == 0 || locator.Length == 0)
        {
            AppendLine(ConsoleLineKind.Warning,
                "Node map registration is on but needs NODECALL and LOCATOR; it was not started.");
            return;
        }

        _nodeMap = new QSPacket.Core.Internet.NodeMapReporter(
            new QSPacket.Core.Internet.UdpNodeMapTransport(Config.NodeMapServer, Config.NodeMapPort),
            () => new QSPacket.Core.Internet.NodeMapReport
            {
                NodeCall = call,
                Locator = locator,
                Comment = Config.MapComment.Trim(),
            },
            TimeSpan.FromMinutes(Config.NodeMapIntervalMinutes),
            log: message => AppendLine(ConsoleLineKind.Info, $"Node map: {message}"));

        try
        {
            _nodeMap.Start();

            AppendLine(ConsoleLineKind.Info,
                $"Node map: reporting {call} at {locator} to " +
                $"{Config.NodeMapServer}:{Config.NodeMapPort} every " +
                $"{Config.NodeMapIntervalMinutes} minute(s).");
        }
        catch (InvalidOperationException ex)
        {
            _nodeMap = null;
            AppendLine(ConsoleLineKind.Error, $"Node map registration could not start: {ex.Message}");
        }
    }

    private void StartSnmp()
    {
        if (!Config.SnmpEnabled) return;

        IPAddress bind = NetBind(Config.SnmpBind);

        try
        {
            _snmp = new QSPacket.Core.Internet.SnmpAgent(
                () => new QSPacket.Core.Internet.SnmpSnapshot(
                    Config.NodeCall.Trim().ToUpperInvariant(),
                    Config.NodeAlias.Trim().ToUpperInvariant(),
                    $"QSPacket node {Config.NodeCall.Trim().ToUpperInvariant()}",
                    "",
                    Config.Locator.Trim().ToUpperInvariant(),
                    // sysUpTime is time since the agent's host was initialised;
                    // the machine's tick count is the honest available value.
                    TimeSpan.FromMilliseconds(Environment.TickCount64),
                    _runtime.Ports.Select(port => new QSPacket.Core.Internet.SnmpPort(
                        port.PortNum, port.Id, port.IsActive,
                        (ulong)Math.Max(0, port.BytesRx), (ulong)Math.Max(0, port.BytesTx),
                        (ulong)Math.Max(0, port.FramesRx), (ulong)Math.Max(0, port.FramesTx))).ToList()),
                bind, Config.SnmpPort, Config.SnmpCommunity,
                message => AppendLine(ConsoleLineKind.Info, $"SNMP: {message}"));

            _snmp.Start();

            AppendLine(ConsoleLineKind.Info,
                $"SNMP agent on {bind}:{_snmp.Port}, read-only, community protected.");
        }
        catch (Exception ex) when (ex is SocketException or ArgumentException)
        {
            _snmp = null;
            AppendLine(ConsoleLineKind.Error,
                $"SNMP agent could not start on {Config.SnmpBind}:{Config.SnmpPort}: {ex.Message}");
        }
    }

    private async Task StopNetServicesAsync()
    {
        if (_aprsBridge is not null)
        {
            _portManager!.FrameReceived -= OnAprsFrame;
            _aprsBridge = null;
        }

        if (_aprsIs is not null)
        {
            var client = _aprsIs;
            _aprsIs = null;
            try { await client.DisposeAsync().ConfigureAwait(false); } catch { /* logged by the client */ }
        }

        if (_telnetConsole is not null)
        {
            var console = _telnetConsole;
            _telnetConsole = null;
            try { await console.DisposeAsync().ConfigureAwait(false); } catch { /* sessions log their own ending */ }
        }

        if (_nodeMap is not null)
        {
            var map = _nodeMap;
            _nodeMap = null;
            try { await map.DisposeAsync().ConfigureAwait(false); } catch { /* stopped already */ }
        }

        if (_snmp is not null)
        {
            var agent = _snmp;
            _snmp = null;
            try { await agent.DisposeAsync().ConfigureAwait(false); } catch { /* stopped already */ }
        }
    }

    private async Task StopRmsTelnetAsync()
    {
        if (_rmsTelnet is null) return;

        RmsTelnetListener listener = _rmsTelnet;
        _rmsTelnet = null;
        await listener.DisposeAsync();
    }

    /// <summary>
    /// Starts the chat room if the config declares a CHAT application.
    /// <para>
    /// Nothing is stored on disk: a chat room is a conversation, not a mailbox,
    /// and it starts empty every time the node starts. It is created before the
    /// ports open so the first station to arrive finds a room rather than a
    /// closed door.
    /// </para>
    /// </summary>
    private void StartChat()
    {
        var application = Config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("CHAT", StringComparison.OrdinalIgnoreCase));

        if (application is null)
        {
            _chat = null;
            ChatStatus = "not configured";
            ChatState = "No chat room is configured.";
            if (_commandServer is not null) _commandServer.Chat = null;
            State.Refresh();
            return;
        }

        _chat = new ChatService(application.Callsign, application.Alias);
        if (_commandServer is not null) _commandServer.Chat = _chat;

        // The console sits in the room as the node's own call while it is open
        // there, so the sysop sees what the stations see.
        _chat.LineAdded += (_, line) =>
        {
            if (_consoleChat) AppendLine(ConsoleLineKind.Output, line.Format());
        };

        ChatStatus = "running";
        ChatState = $"{application.Callsign} ({application.Alias}), one room on every port";
        AppendLine(ConsoleLineKind.Info,
            $"Chat room started: {application.Callsign} ({application.Alias})");

        State.Refresh();
    }

    /// <summary>
    /// Starts the internet-backed applications. Weather and space weather are
    /// always made available to the command server: a station may reach WX or
    /// PROP long after the node started, and neither costs anything until it is
    /// asked. The DX feed is started only when its slot, its switch and a host
    /// are all present, because it holds a connection open.
    /// </summary>
    private async Task StartInternetAppsAsync()
    {
        _internetHttp ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15) };

        _weather = new WeatherService(_internetHttp);
        _propagation = new PropagationService(_internetHttp);

        if (_commandServer is not null)
        {
            _commandServer.Weather = _weather;
            _commandServer.Propagation = _propagation;
        }

        if (_dx is not null)
        {
            await _dx.DisposeAsync();
            _dx = null;
        }

        bool hasSlot = Config.Applications.Any(a =>
            a.Alias.Equals("DX", StringComparison.OrdinalIgnoreCase));

        if (!hasSlot || !Config.DxClusterEnabled || Config.DxClusterHost.Trim().Length == 0)
        {
            if (_commandServer is not null) _commandServer.Dx = null;
            return;
        }

        _dx = new DxClusterService(Config.DxClusterHost.Trim(), Config.DxClusterPort, Config.NodeCall);
        _dx.Start();

        if (_commandServer is not null) _commandServer.Dx = _dx;

        AppendLine(ConsoleLineKind.Info,
            $"DX cluster: connecting to {_dx.Host}:{_dx.Port} as {Config.NodeCall}.");
    }

    private ChatService? _chat;

    /// <summary>The live chat room, for the applications window.</summary>
    public ChatService? Chat => _chat;

    /// <summary>A one-line chat status for the UI.</summary>
    [ObservableProperty] private string _chatState = "No chat room is configured.";

    /// <summary>Short state word for the CHAT application box.</summary>
    [ObservableProperty] private string _chatStatus = "not configured";

    /// <summary>A one-line BBS status for the UI.</summary>
    [ObservableProperty] private string _bbsState = "No BBS is configured.";

    /// <summary>Short state word for the BBS application box.</summary>
    [ObservableProperty] private string _bbsStatus = "not configured";

    /// <summary>
    /// Registers each application's callsign with the AX.25 listener, so a
    /// station dialling GB7TST-1 is answered by the BBS instead of silence.
    /// <para>
    /// Only applications set to answer on their own callsign are registered;
    /// the rest stay reachable by typing their alias at the node prompt, and
    /// the node's own call is never added twice.
    /// </para>
    /// </summary>
    private void RegisterApplicationCalls(int portNum)
    {
        if (_sessions is null) return;

        foreach (var application in Config.Applications)
        {
            if (!application.AnswersOnSsid) continue;
            if (application.Callsign.Length == 0) continue;
            if (application.Callsign.Equals(Config.NodeCall, StringComparison.OrdinalIgnoreCase)) continue;

            if (!_sessions.AddLocalAlias(portNum, application.Callsign))
            {
                AppendLine(ConsoleLineKind.Warning,
                    $"Could not answer {application.Callsign} ({application.Alias}) on port {portNum}: " +
                    "the callsign is not usable or the port is not attached.");
            }
        }
    }

    /// <summary>
    /// One status word for an application alias. Something behind the alias
    /// (the BBS) reports its own state; everything else says how stations reach
    /// it. A box never claims a service that does not exist.
    /// </summary>
    private string ApplicationStatus(string alias)
    {
        if (string.Equals(alias, "BBS", StringComparison.OrdinalIgnoreCase)) return BbsStatus;
        if (string.Equals(alias, "CHAT", StringComparison.OrdinalIgnoreCase)) return ChatStatus;

        var application = Config.Applications.FirstOrDefault(a =>
            a.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));

        if (application is null) return "alias only";

        return application.AnswersOnSsid && application.Callsign.Length > 0
            ? $"answers {application.Callsign}"
            : "node command";
    }

    private BbsStore? _bbsStore;
    private BbsUserStore? _bbsUsers;
    private BbsService? _bbs;

    /// <summary>How many messages the BBS holds, for the console.</summary>
    public int BbsMessageCount => _bbsStore?.Count ?? 0;

    /// <summary>
    /// Runs a periodic forwarding loop. Each cycle checks every configured peer
    /// and forwards pending messages. The interval is controlled by
    /// <see cref="QspacketConfig.ForwardIntervalMinutes"/>.
    /// </summary>
    private async Task ScheduleForwardAsync()
    {
        while (IsRunning && _commandServer?.BbsForwarding is not null && _sessions is not null)
        {
            var interval = Config.ForwardIntervalMinutes;
            if (interval <= 0) break;
            await Task.Delay(TimeSpan.FromMinutes(interval)).ConfigureAwait(false);
            if (!IsRunning) break;
            await ForwardAllConfiguredAsync().ConfigureAwait(false);
        }
    }

    /// <summary>Forward pending mail to every configured peer.</summary>
    private async Task ForwardAllConfiguredAsync()
    {
        if (_commandServer?.BbsForwarding is null || _sessions is null) return;

        // A run under way is one of the reasons not to close the window
        // without asking: a message can be half sent when the ports go down.
        _forwardingRuns++;

        try
        {
            var peers = Config.ForwardPeers.Where(p => !string.IsNullOrWhiteSpace(p.Callsign)).ToList();
            foreach (var peer in peers)
            {
                try
                {
                    int portNum = peer.PortNum > 0 ? peer.PortNum : _runtime.Ports
                        .Where(p => p.IsActive && p.Quality > 0).OrderBy(p => p.PortNum).FirstOrDefault()?.PortNum ?? 0;
                    if (portNum <= 0) continue;
                    var session = await _sessions.ConnectAsync(portNum, peer.Callsign).ConfigureAwait(false);
                    var exchange = new BbsForwardingExchange(
                        _commandServer.BbsForwarding, peer.Callsign, portNum, session, _sessions);
                    var result = await exchange.StartAsync().ConfigureAwait(false);
                    _sessions.Disconnect(portNum, peer.Callsign, "Scheduled forward");
                    AppendLine(ConsoleLineKind.Info, result.Failure is null
                        ? $"Forward to {peer.Callsign}: {result.Sent} sent, {result.Received} received"
                        : $"Forward to {peer.Callsign} failed: {result.Failure}");
                }
                catch (Exception ex)
                {
                    AppendLine(ConsoleLineKind.Warning, $"Scheduled forward to {peer.Callsign}: {ex.Message}");
                }
            }
        }
        finally
        {
            _forwardingRuns--;
        }
    }

    /// <summary>
    /// Starts the session layer, which is what actually checks a connecting
    /// station against the licence database.
    /// </summary>
    private async Task StartSessionsAsync()
    {
        if (_portManager is null) return;

        var policy = _licenses is null ? null : new AccessPolicy(_licenses);
        _sessions = new SessionManager(_runtime, policy, num => Config.FindPort(num));

        _sessions.ConnectionDecided += (_, e) =>
        {
            if (e.IsAllowed)
            {
                AppendLine(ConsoleLineKind.Info,
                    $"{e.Callsign} connected on port {e.PortNum} ({e.PortId}). {e.Reason}");
            }
            else
            {
                // A refusal is worth showing prominently: the sysop needs to
                // know someone tried and was turned away, and why.
                AppendLine(ConsoleLineKind.Warning,
                    $"{e.Callsign} refused on port {e.PortNum} ({e.PortId}): {e.Reason}");
            }
        };

        _sessions.SessionClosed += (_, e) =>
            AppendLine(ConsoleLineKind.Info, $"{e.Callsign} disconnected: {e.Reason}");

        // The command server answers the station once it is admitted. It is
        // created regardless of whether licence checking is on, so a node with
        // no database still serves its command surface.
        _commandServer = new NodeCommandServer(_runtime, _sessions, () => Config)
        {
            // A peer added at the node prompt is written to the config, the
            // same way the Applications window writes it, so it survives a
            // reload instead of vanishing at the next restart.
            SaveConfig = SaveConfigAsync,
            Llm = _llmService,
            InfoText = ReadInfoPage,
            LicenseLookup = call => _licenses?.LookupAsync(call).GetAwaiter().GetResult(),
            AccessCheck = (call, port) =>
                _licenses is null
                    ? AccessDecision.Allow("No licence database is loaded.")
                    : new AccessPolicy(_licenses).CheckAsync(call, port).GetAwaiter().GetResult(),
        };

        _commandServer.Logged += (_, e) =>
            AppendLine(ConsoleLineKind.Info, $"[RF] {e.Callsign} {e.Message}");

        // The BBS, if one is configured. Started before ports open so a station
        // connecting immediately finds a working mailbox rather than one that
        // is still coming up.
        await StartBbsAsync();
        StartChat();
        await StartInternetAppsAsync();
        await StartNetServicesAsync();

        _sessions.SendFailed += (_, e) =>
            AppendLine(ConsoleLineKind.Warning, $"Could not send to {e.Callsign}: {e.Reason}");

        // Text on a terminal's own session goes to that tab and nowhere else.
        _sessions.InputReceived += OnTerminalInput;
        _sessions.SessionClosed += OnTerminalClosed;
        _sessions.Layer3DataReceived += OnSessionBytes;

        _sessions.ConnectionDecided += (_, e) =>
        {
            // The call the station dialled decides what answers it: the node
            // prompt, or an application's own callsign such as the BBS.
            if (e.IsAllowed) _commandServer.GreetStation(e.PortNum, e.Callsign, e.Local);
        };

        if (!_sessions.IsEnforcing)
        {
            AppendLine(ConsoleLineKind.Warning,
                "No licence database is loaded, so connecting stations are not licence-checked. " +
                "Import one from Setup → Callsigns to enforce the HF restriction.");
            return;
        }

        foreach (var port in Config.Ports)
        {
            var transport = _portManager.GetTransport(port.PortNum);
            if (transport is null) continue;

            try
            {
                await _sessions.AttachAsync(port.PortNum, transport, Config.NodeCall);
                RegisterApplicationCalls(port.PortNum);
            }
            catch (Exception ex)
            {
                AppendLine(ConsoleLineKind.Error,
                    $"Could not start sessions on port {port.PortNum} ({port.Id}): {ex.Message}");
            }
        }

        AppendLine(ConsoleLineKind.Info,
            $"Licence checking is active on {_sessions.ActivePortCount} port(s).");

        // Attach NET/ROM routing to the session layer now that the session
        // manager is set up. This lets NET/ROM hear L3 datagrams from connected
        // neighbours and originate its own L4 circuits over AX.25 interlinks.
        _netRom?.AttachSessions(_sessions);
    }

    // -------------------------------------------------------------- command entry

    [RelayCommand(CanExecute = nameof(CanSendCommand))]
    private async Task SendCommandAsync()
    {
        await SendCommandCoreAsync();
    }

    /// <summary>Send waits for the assistant, so one line goes at a time.</summary>
    private bool CanSendCommand => !IsAssistantBusy;

    /// <summary>
    /// Runs the current command input. Public so the view's key handler can
    /// invoke it on Enter; the relay command covers the Send button.
    /// </summary>
    public async Task SendCommandCoreAsync()
    {
        // A session tab's entry box is a message to that station. The same Enter
        // key has to do the obvious thing in both places.
        if (SelectedTerminal is { IsConsole: false } sessionTab)
        {
            // Typing into a session mid-transfer would put text in the middle
            // of a binary stream and break both.
            if (Yapp.Handles(sessionTab.PortNum, sessionTab.RemoteCall))
            {
                AppendLine(ConsoleLineKind.Warning,
                    "A YAPP transfer is running on this session; wait for it to finish.");
                return;
            }

            SendSessionLine(sessionTab);
            return;
        }

        string input = CommandInput.Trim();
        if (input.Length == 0 || IsAssistantBusy) return;

        CommandInput = "";
        _history.Add(input);
        _historyIndex = _history.Count;

        AppendLine(ConsoleLineKind.Command, $"> {input}");

        // The chat room is a mode, not a command: once the console is in it,
        // every line is speech or a chat command until B.
        if (_consoleChat)
        {
            HandleConsoleChatLine(input);
            return;
        }

        // Nor is the mailbox: once the console is inside it, every line is a
        // BBS command, and a message being typed is body until a single dot.
        if (_consoleBbs is not null)
        {
            IReadOnlyList<string> mailbox;

            try
            {
                mailbox = await _consoleBbs.LineAsync(input);
            }
            catch (Exception ex)
            {
                AppendLine(ConsoleLineKind.Error, $"The BBS could not answer: {ex.Message}");
                return;
            }

            foreach (var line in mailbox) AppendLine(ConsoleLineKind.Output, line);

            if (!_consoleBbs.IsOpen) _consoleBbs = null;

            State.Refresh();
            return;
        }

        // An application the node offers is opened here rather than sent to the
        // assistant, whose job is not to guess at commands.
        if (TryOpenApplication(input)) return;

        // A new line supersedes an action the assistant was still waiting on.
        // CONFIRM is the exception: it is the typed form of the same yes.
        if (!input.Equals("CONFIRM", StringComparison.OrdinalIgnoreCase)) ClearPendingAction();

        string? output;
        bool asked = input.Split(' ', 2)[0].Equals("ASK", StringComparison.OrdinalIgnoreCase);

        if (asked) IsAssistantBusy = true;
        try
        {
            output = await _commands.ExecuteAsync(input);
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Error, $"Command failed: {ex.Message}");
            return;
        }
        finally
        {
            IsAssistantBusy = false;
        }

        // Navigation is desktop-only and deliberately accepts only complete,
        // allowlisted phrases. The normal command processor always goes first.
        if (output is null && TryNavigateTable(input, out string table))
            output = $"Opened the {table} tab.";

        if (output is null && _commands.Llm is { IsAvailable: true })
        {
            // Treat unrecognised console text as an explicit assistant request.
            // Known commands still take precedence, and assistant actions remain gated.
            IsAssistantBusy = true;
            try
            {
                output = await _commands.ExecuteAsync("ASK " + input);
            }
            finally
            {
                IsAssistantBusy = false;
            }
        }

        if (output is null)
        {
            AppendLine(ConsoleLineKind.Error,
                $"Unknown command: {input.Split(' ')[0]}. Type HELP for the list.");
            return;
        }

        foreach (var line in output.TrimEnd().Split('\n'))
            AppendLine(ConsoleLineKind.Output, line.TrimEnd('\r'));

        // A gated action is answered in the bar above the command box rather
        // than by typing CONFIRM: the command stays on screen while the sysop
        // decides.
        if (_commands.PendingCommand is { Length: > 0 } pending) PendingAction = pending;

        // A command may have changed node state — NODESTEST learns a route,
        // NETROM reports counters that move — so the tables are refreshed here
        // rather than leaving the displays showing what was true before.
        State.Refresh();
    }

    // ------------------------------------------------- assistant confirmation

    /// <summary>
    /// Runs the action the assistant was waiting on. Enter in the bar calls
    /// this; a typed CONFIRM still works the same way.
    /// </summary>
    [RelayCommand]
    private async Task ConfirmPendingActionAsync()
    {
        if (!HasPendingAction || IsAssistantBusy) return;

        string command = PendingAction;

        // Only the bar is cleared here. The processor keeps the action until
        // CONFIRM consumes it; dropping it first would leave CONFIRM with
        // nothing to run and say so.
        PendingAction = "";

        AppendLine(ConsoleLineKind.Command, $"> CONFIRM ({command})");

        string? output;
        try
        {
            output = await _commands.ExecuteAsync("CONFIRM");
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Error, $"Command failed: {ex.Message}");
            return;
        }

        if (output is not null)
        {
            foreach (var line in output.TrimEnd().Split('\n'))
                AppendLine(ConsoleLineKind.Output, line.TrimEnd('\r'));
        }

        State.Refresh();
    }

    /// <summary>Throws the waiting action away. Escape in the bar calls this.</summary>
    [RelayCommand]
    private void CancelPendingAction()
    {
        if (!HasPendingAction) return;

        ClearPendingAction();
        AppendLine(ConsoleLineKind.Info, "Assistant action cancelled. Nothing was run.");
    }

    private void ClearPendingAction()
    {
        if (PendingAction.Length > 0) PendingAction = "";
        _commands.DiscardPendingCommand();
    }

    /// <summary>
    /// The command processor behind the console. Not part of the window's
    /// surface: the tests use it to hand in a stub assistant.
    /// </summary>
    internal CommandProcessor Commands => _commands;

    // ------------------------------------------------------------- console chat

    /// <summary>True while the console is sitting in the chat room.</summary>
    private bool _consoleChat;

    /// <summary>The callsign the console joins as.</summary>
    private string ConsoleChatCall => Config.NodeCall.Length > 0 ? Config.NodeCall : "CONSOLE";

    /// <summary>
    /// Opens an application named at the console, however it is asked for:
    /// <c>chat</c>, <c>open chat</c>, <c>take me to chat</c>. Returns true when
    /// the line was an application, whether or not it could be opened.
    /// </summary>
    public bool TryOpenApplication(string input)
    {
        string phrase = NormaliseNavigation(input);
        if (phrase.Length == 0) return false;

        var application = Config.Applications.FirstOrDefault(a =>
            a.Alias.Length > 0 && a.Alias.Equals(phrase, StringComparison.OrdinalIgnoreCase));

        if (application is null)
        {
            // A name the node could offer but does not: say so here rather than
            // letting the assistant invent an answer about it.
            bool known = ApplicationEditRow.CommonApplications
                .Any(info => info.Alias.Equals(phrase, StringComparison.OrdinalIgnoreCase));

            if (!known) return false;

            AppendLine(ConsoleLineKind.Warning,
                $"This node does not offer {phrase.ToUpperInvariant()}. Switch it on in File > Applications.");

            return true;
        }

        if (application.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase))
        {
            if (_bbs is null)
            {
                AppendLine(ConsoleLineKind.Warning,
                    $"{application.Alias} ({application.Callsign}) is configured but is not running.");
                return true;
            }

            EnterConsoleBbs();
            return true;
        }

        if (application.Alias.Equals("CHAT", StringComparison.OrdinalIgnoreCase))
        {
            if (_chat is null)
            {
                AppendLine(ConsoleLineKind.Warning,
                    $"The chat room ({application.Callsign}) is configured but is not running.");
                return true;
            }

            EnterConsoleChat();
            return true;
        }

        // Everything else has no desktop face yet. Say where it is, rather than
        // leaving the sysop to wonder whether the command failed.
        string reach = application.AnswersOnSsid && application.Callsign.Length > 0
            ? $"connecting to {application.Callsign} from a terminal"
            : $"typing {application.Alias} at the node prompt";

        AppendLine(ConsoleLineKind.Info,
            $"{application.Alias} has no desktop screen yet. Stations reach it by {reach}.");

        return true;
    }

    /// <summary>Set while the console is inside the mailbox.</summary>
    private ConsoleBbsSession? _consoleBbs;

    private void EnterConsoleBbs()
    {
        if (_bbs is null) return;

        _consoleBbs = new ConsoleBbsSession(
            _bbs,
            Config.NodeCall.Length > 0 ? Config.NodeCall : "SYSOP");

        foreach (var line in _consoleBbs.Enter())
            AppendLine(ConsoleLineKind.Output, line);
    }

    private void EnterConsoleChat()
    {
        if (_chat is null) return;

        var join = _chat.Join(ConsoleChatCall, -1, "console", isSysop: true);

        if (!join.Entered)
        {
            AppendLine(ConsoleLineKind.Warning, join.Refusal);
            return;
        }

        _consoleChat = true;
        foreach (var line in join.Lines) AppendLine(ConsoleLineKind.Info, line);
    }

    private void HandleConsoleChatLine(string input)
    {
        if (_chat is null)
        {
            _consoleChat = false;
            return;
        }

        string trimmed = input.Trim();
        var parts = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;

        string command = parts[0].ToUpperInvariant();
        string rest = trimmed.Length > parts[0].Length ? trimmed[parts[0].Length..].Trim() : "";

        switch (command)
        {
            case "B" or "BYE" or "Q" or "QUIT" or "EXIT":
            {
                _chat.Leave(ConsoleChatCall);
                _consoleChat = false;
                AppendLine(ConsoleLineKind.Info, "Left the chat room.");
                return;
            }

            case "N" or "NAMES" or "USERS" or "WHO":
                foreach (var member in _chat.Members)
                    AppendLine(ConsoleLineKind.Output, $"  {member.Callsign,-12} {member.PortId}");
                return;

            case "L" or "LAST":
                foreach (var line in _chat.Recent(10))
                    AppendLine(ConsoleLineKind.Output, line.Format());
                return;

            case "H" or "?" or "HELP":
                AppendLine(ConsoleLineKind.Output,
                    "Chat: type to talk. N names, L last lines, T topic, M <call> private, B leave.");
                return;

            case "T" or "TOPIC":
                if (rest.Length == 0)
                {
                    AppendLine(ConsoleLineKind.Output,
                        _chat.Topic.Length > 0 ? $"Topic: {_chat.Topic}" : "No topic is set.");
                    return;
                }

                _chat.SetTopic(rest);
                BroadcastChat($"*** console set the topic: {rest}");
                return;

            case "M" or "MSG" or "PRIV":
            {
                if (parts.Length < 3)
                {
                    AppendLine(ConsoleLineKind.Warning, "Usage: M <callsign> <text>");
                    return;
                }

                string body = rest.Length > parts[1].Length ? rest[parts[1].Length..].Trim() : "";
                var said = _chat.Private(ConsoleChatCall, parts[1].ToUpperInvariant(), body);

                if (!said.Said)
                {
                    AppendLine(ConsoleLineKind.Warning, said.Refusal);
                    return;
                }

                DeliverChat(said.Line, said.Recipients);
                return;
            }

            default:
            {
                var said = _chat.Say(ConsoleChatCall, trimmed);

                if (!said.Said)
                {
                    if (said.Refusal.Length > 0) AppendLine(ConsoleLineKind.Warning, said.Refusal);
                    return;
                }

                DeliverChat(said.Line, said.Recipients);
                return;
            }
        }
    }

    /// <summary>
    /// Sends a chat line to the stations in the room. The console's own copy is
    /// shown by the room's line event, so it is not repeated here.
    /// </summary>
    private void DeliverChat(ChatService.ChatLine? line, IEnumerable<ChatService.Member> recipients)
    {
        if (line is null) return;

        foreach (var member in recipients)
        {
            if (member.PortNum < 0) continue;
            _sessions?.SendRaw(member.PortNum, member.Callsign, line.Format() + "\r");
        }
    }

    private void BroadcastChat(string text)
    {
        if (_chat is null) return;

        foreach (var member in _chat.Members)
        {
            if (member.PortNum < 0) continue;
            _sessions?.SendRaw(member.PortNum, member.Callsign, text + "\r");
        }
    }

    /// <summary>
    /// Strips the polite ways a sysop asks to be taken somewhere, so the same
    /// destination answers to "chat", "open chat" and "take me to the chat".
    /// </summary>
    public static string NormaliseNavigation(string input)
    {
        string text = input.Trim().ToLowerInvariant().TrimEnd('.', '!', '?', ',');

        text = Regex.Replace(text, @"^(please\s+)?(can|could|would|will)\s+you\s+", "");
        text = Regex.Replace(text,
            @"^(please\s+)?(take\s+me\s+to|open|show\s+me|join|go\s+to|enter|start|connect\s+to)\s+",
            "");
        text = Regex.Replace(text, @"^(the|a)\s+", "");
        text = Regex.Replace(text, @"\s+(room|screen|please)$", "");

        return text.Trim();
    }

    private bool TryNavigateTable(string input, out string table)
    {
        table = "";
        var match = Regex.Match(input,
            @"^(?:please\s+)?(?:open|show|view|switch\s+to|go\s+to)(?:\s+me)?\s+(?:the\s+)?(?<table>nodes|routes|heard|mheard|links|users|warnings)(?:\s+(?:tab|table))?(?:\s+please)?[.!?]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return false;

        // Keep these indices in the same order as the TabItems in MainWindow.
        (int index, string name) = match.Groups["table"].Value.ToLowerInvariant() switch
        {
            "nodes" => (0, "Nodes"),
            "routes" => (1, "Routes"),
            "links" => (2, "Links"),
            "heard" or "mheard" => (3, "Heard"),
            "users" => (4, "Users"),
            "warnings" => (5, "Warnings"),
            _ => (-1, ""),
        };
        if (index < 0) return false;
        SelectedTableIndex = index;
        table = name;
        return true;
    }

    /// <summary>
    /// Opens a table from its summary tile on the right. The parameter comes
    /// from XAML, so it is parsed rather than trusted.
    /// </summary>
    [RelayCommand]
    private void SelectTable(string? index)
    {
        if (int.TryParse(index, out int table) && table >= 0) SelectedTableIndex = table;
    }

    /// <summary>Recalls a previous command, for the up/down arrow keys.</summary>
    public void RecallHistory(int direction)
    {
        if (_history.Count == 0) return;

        _historyIndex = Math.Clamp(_historyIndex + direction, 0, _history.Count);
        CommandInput = _historyIndex < _history.Count ? _history[_historyIndex] : "";
    }

    /// <summary>Completes the current input against the command list.</summary>
    public void CompleteCommand()
    {
        string prefix = CommandInput.Trim().ToUpperInvariant();
        if (prefix.Length == 0) return;

        var matches = CommandProcessor.CommandNames
            .Where(c => c.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (matches.Count == 1)
            CommandInput = matches[0];
        else if (matches.Count > 1)
            AppendLine(ConsoleLineKind.Info, string.Join("  ", matches));
    }

    [RelayCommand]
    private void ClearConsole()
    {
        Lines.Clear();
        AppendLine(ConsoleLineKind.Info, "Console cleared.");
    }

    // ------------------------------------------------------------------- windows

    [RelayCommand]
    private void OpenSetupWizard() => WindowRequested?.Invoke(this, "wizard");

    [RelayCommand]
    private void OpenSetupMenu() => WindowRequested?.Invoke(this, "setup");

    [RelayCommand]
    private void OpenApplications() => WindowRequested?.Invoke(this, "applications");

    /// <summary>
    /// The sysop's INFO page, from <c>info.txt</c> beside the configuration.
    /// A page the sysop can edit in any text editor, with no parser to learn.
    /// </summary>
    private string? ReadInfoPage()
    {
        try
        {
            string path = Path.Combine(Path.GetDirectoryName(ConfigPath) ?? ".", "info.txt");
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    [RelayCommand]
    private void ShowAbout() => WindowRequested?.Invoke(this, "about");

    [RelayCommand]
    private async Task SaveConfig() => await SaveConfigAsync();

    [RelayCommand]
    private async Task ReloadConfig() => await ReloadConfigAsync();

    /// <summary>
    /// Reloads configuration and restarts ports. Called after the wizard or
    /// setup menu saves, so the running node reflects the new settings without
    /// needing a restart.
    /// </summary>
    public async Task ReloadConfigAsync()
    {
        StatusMessage = "Reloading…";

        // Beacons first: they send through the port manager, so detach before
        // the ports they depend on are torn down.
        if (_beacon is not null)
        {
            await _beacon.DisposeAsync();
            _beacon = null;
        }

        // NET/ROM first: it subscribes to the port manager's frame stream, so
        // it must detach before that manager is disposed and replaced.
        if (_netRom is not null)
        {
            await _netRom.DisposeAsync();
            _netRom = null;
        }

        _commands.NetRom = null;

        // The DX feed holds a TCP connection of its own; stop it before the node
        // is torn down so nothing reconnects into a node that is restarting.
        if (_dx is not null)
        {
            await _dx.DisposeAsync();
            _dx = null;
        }

        if (_sessions is not null)
        {
            if (_commandServer is not null)
            {
                await _commandServer.DisposeAsync();
                _commandServer = null;
            }

                        _sessions.InputReceived -= OnTerminalInput;
            _sessions.SessionClosed -= OnTerminalClosed;
            _sessions.Layer3DataReceived -= OnSessionBytes;

            await _sessions.DisposeAsync();
            _sessions = null;
        }

        // The monitor subscribes to the manager, so it must let go before the
        // manager is disposed and replaced.
        Monitor.Detach();

        if (_portManager is not null)
        {
            await _portManager.DisposeAsync();
            _portManager = null;
        }

        Config = _parser.ParseFile(ConfigPath);

        if (NormaliseApplications()) await SaveConfigAsync();

        _commands.UpdateConfig(Config);
        State.ApplyConfig(Config);
        _runtime.ApplyConfig(Config);
        IsFirstRun = Config.NodeCall.Length == 0;

        AppendLine(ConsoleLineKind.Info, "Configuration reloaded.");

        // The database mode may have changed, so rebuild it before ports start.
        await LoadLicenseDatabaseAsync();

        if (!IsFirstRun)
        {
            StartLlm();
            await StartPortsAsync();
            IsRunning = true;
        }
        else
        {
            StopLlm();
            IsRunning = false;
        }

        State.Refresh();
        StatusMessage = "Running";
    }

    /// <summary>
    /// Writes the configuration to disk, then reloads. Saving is atomic: the
    /// file is written to a temporary path and moved into place, so an
    /// interrupted save cannot leave a half-written config that would fail to
    /// parse on the next start.
    /// </summary>
    public async Task SaveConfigAsync()
    {
        string? dir = Path.GetDirectoryName(ConfigPath);
        if (dir is not null) Directory.CreateDirectory(dir);

        string text = _parser.Serialize(Config);
        string temp = ConfigPath + ".tmp";

        await File.WriteAllTextAsync(temp, text);
        File.Move(temp, ConfigPath, overwrite: true);

        AppendLine(ConsoleLineKind.Info, $"Configuration saved to {ConfigPath}");
    }

    // ---------------------------------------------------------------- terminals

    /// <summary>Opens the connect bar, with the ports that are up offered first.</summary>
    [RelayCommand]
    private void OpenConnect()
    {
        ConnectPorts.Clear();
        foreach (var port in Config.Ports.OrderBy(p => p.PortNum))
            ConnectPorts.Add(new PortOption(port.PortNum, port.Id));

        if (ConnectPorts.Count == 0)
        {
            AppendLine(ConsoleLineKind.Warning, "No ports are configured, so there is nothing to connect over.");
            return;
        }

        ConnectPort = ConnectPorts.FirstOrDefault(p => _portManager?.IsPortRunning(p.PortNum) == true)
                      ?? ConnectPorts[0];

        IsConnectBarOpen = true;
    }

    [RelayCommand]
    private void CancelConnect() => IsConnectBarOpen = false;

    /// <summary>
    /// Opens an outbound AX.25 session and gives it a tab: the desktop
    /// equivalent of EasyTerm's Connect. The tab is only created once the link
    /// is up, so a failed attempt leaves the strip as it was and reports why.
    /// </summary>
    [RelayCommand]
    private async Task ConnectAsync()
    {
        if (_sessions is null)
        {
            AppendLine(ConsoleLineKind.Error, "No ports are running, so there is nothing to connect over.");
            return;
        }

        string call = ConnectCall.Trim().ToUpperInvariant();

        if (call.Length == 0)
        {
            AppendLine(ConsoleLineKind.Error, "Enter the callsign to connect to.");
            return;
        }

        if (ConnectPort is null)
        {
            AppendLine(ConsoleLineKind.Error, "Choose a port to connect over.");
            return;
        }

        // Dialling a station that is already up on this port returns the same
        // session, so a second tab would be two views of one link — one of them
        // silently deaf. Show the tab that is already open instead.
        var already = Terminals.FirstOrDefault(t => !t.IsConsole && t.IsConnected
            && t.PortNum == ConnectPort.PortNum
            && string.Equals(LicenseDatabase.Bare(t.RemoteCall), LicenseDatabase.Bare(call),
                StringComparison.OrdinalIgnoreCase));

        if (already is not null)
        {
            SelectedTerminal = already;
            IsConnectBarOpen = false;
            AppendLine(ConsoleLineKind.Info,
                $"Already connected to {already.RemoteCall} on {ConnectPort} (tab {already.Slot}).");
            return;
        }

        int slot = NextFreeSlot();
        if (slot == 0)
        {
            AppendLine(ConsoleLineKind.Error, "All eight conversation tabs are in use. Disconnect one first.");
            return;
        }

        try
        {
            var session = await _sessions.ConnectAsync(ConnectPort.PortNum, call);
            string remote = session.Context.Remote.ToString();
            string portLabel = ConnectPort.ToString();

            var tab = new TerminalTabViewModel(slot, remote, isConsole: false)
            {
                PortNum = ConnectPort.PortNum,
                RemoteCall = remote,
                IsConnected = true,
                Status = $"connected on {portLabel}",
            };

            tab.Append($"*** Connected to {remote} on {portLabel} ***\n");

            Terminals.Add(tab);
            SelectedTerminal = tab;
            IsConnectBarOpen = false;
            ConnectCall = "";

            AppendLine(ConsoleLineKind.Info, $"Connected to {remote} on {portLabel} (tab {slot}).");
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Error, $"Could not connect to {call}: {ex.Message}");
        }
    }

    /// <summary>
    /// Ends the selected session. Its tab stays so the transcript can still be
    /// read; the console tab is never disconnected.
    /// </summary>
    [RelayCommand]
    private void Disconnect()
    {
        if (SelectedTerminal is not { IsConsole: false } tab) return;

        if (tab.IsConnected && _sessions is not null)
            _sessions.Disconnect(tab.PortNum, tab.RemoteCall, "Disconnected from the terminal");

        CloseTab(tab, "disconnected");
    }

    [RelayCommand]
    private void SelectTerminal(TerminalTabViewModel? tab)
    {
        if (tab is not null) SelectedTerminal = tab;
    }

    private int NextFreeSlot()
    {
        for (int slot = 2; slot <= 8; slot++)
            if (Terminals.All(t => t.Slot != slot)) return slot;

        return 0;
    }

    private void CloseTab(TerminalTabViewModel tab, string reason)
    {
        tab.IsConnected = false;
        tab.Status = reason;
        tab.Append($"\n*** {reason} ***\n");
    }

    /// <summary>Sends the open session tab's message to its station.</summary>
    private void SendSessionLine(TerminalTabViewModel tab)
    {
        string text = tab.Input.Trim();
        if (text.Length == 0) return;

        tab.Input = "";
        tab.Append($"> {text}\n");

        if (!tab.IsConnected || _sessions is null)
        {
            tab.Append("*** not connected ***\n");
            return;
        }

        if (!_sessions.SendLine(tab.PortNum, tab.RemoteCall, text))
            tab.Append("*** the link is gone ***\n");
    }

    private void OnTerminalInput(object? sender, SessionInputEventArgs e)
    {
        // While a transfer owns this session the bytes are binary and already
        // consumed by the engine; printing them would corrupt the console and
        // bury the progress.
        if (Yapp.Handles(e.PortNum, e.Remote)) return;

        var tab = TerminalFor(e.PortNum, e.Remote);
        if (tab is null) return;

        string text = e.Text;
        OnUiThread(() => tab.Append(text));
    }

    /// <summary>
    /// Raw bytes from a session. YAPP travels as binary under the no-layer-3
    /// PID, so it has to be picked off before anything reads the data as text.
    /// </summary>
    private void OnSessionBytes(object? sender, SessionLayer3DataEventArgs e)
    {
        if (e.Pid != YappSession.Pid) return;
        if (!Yapp.Handles(e.PortNum, e.Remote)) return;

        byte[] data = e.Info.ToArray();
        OnUiThread(() => Yapp.Feed(e.PortNum, e.Remote, data));
    }

    private void OnTerminalClosed(object? sender, SessionClosedEventArgs e)
    {
        var tab = TerminalFor(e.PortNum, e.Remote);
        if (tab is null) return;

        OnUiThread(() => CloseTab(tab, e.Reason));
    }

    /// <summary>
    /// The tab that owns a session, matched on the full callsign: two SSIDs of
    /// one station are two independent sessions, and one of them is not the
    /// other's conversation.
    /// </summary>
    private TerminalTabViewModel? TerminalFor(int portNum, string remote) =>
        Terminals.FirstOrDefault(t => !t.IsConsole && t.IsConnected
            && t.PortNum == portNum
            && string.Equals(t.RemoteCall, remote, StringComparison.OrdinalIgnoreCase));

    /// <summary>Runs on the UI thread, from whichever thread raised the event.</summary>
    private static void OnUiThread(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    // -------------------------------------------------------------------- output

    private void AppendBanner()
    {
        AppendLine(ConsoleLineKind.Info, "QSPacket — packet radio node");
        AppendLine(ConsoleLineKind.Info, "");
    }

    public void AppendLine(ConsoleLineKind kind, string text)
    {
        Lines.Add(new ConsoleLine(kind, text, DateTimeOffset.Now));

        // Cap the console so a long-running node does not grow without bound.
        // The view is a virtualised list, so adding a line costs one row.
        while (Lines.Count > 5_000) Lines.RemoveAt(0);
    }

    private static ConsoleLineKind SeverityToKind(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => ConsoleLineKind.Error,
        DiagnosticSeverity.Warning => ConsoleLineKind.Warning,
        _ => ConsoleLineKind.Info,
    };

    /// <summary>Forwarding runs under way right now.</summary>
    private int _forwardingRuns;

    /// <summary>AX.25 sessions open right now, in either direction.</summary>
    public int ActiveSessionCount => _sessions?.ActiveSessionCount ?? 0;

    /// <summary>
    /// True when this port is open on the running node. The Setup window uses it
    /// so a test never disturbs a port that is already carrying traffic.
    /// </summary>
    public bool IsPortRunning(int portNum) =>
        _runtime.Ports.FirstOrDefault(port => port.PortNum == portNum)?.IsActive == true;

    /// <summary>
    /// What closing the window would interrupt, or null when nothing is live.
    /// </summary>
    public string? LiveWorkSummary() => DescribeLiveWork(ActiveSessionCount, _forwardingRuns > 0);

    /// <summary>
    /// The sentence the exit prompt shows. Split out from the counters so the
    /// wording can be checked without a running node.
    /// </summary>
    public static string? DescribeLiveWork(int sessions, bool forwarding)
    {
        if (sessions <= 0 && !forwarding) return null;

        string what = sessions switch
        {
            <= 0 => "",
            1 => "1 session is still open",
            _ => $"{sessions} sessions are still open",
        };

        if (forwarding)
        {
            what = what.Length == 0
                ? "a forwarding run is in progress"
                : what + " and a forwarding run is in progress";
        }

        return char.ToUpperInvariant(what[0]) + what[1..] + ".";
    }

    public async ValueTask DisposeAsync()
    {
        State.StopActivityTimer();
        StopLlm();
        await StopRmsTelnetAsync();
        await StopCmsRelayAsync();
        await StopArdopAsync();
        await StopNetServicesAsync();

        if (_beacon is not null) await _beacon.DisposeAsync();
        _beacon = null;

        // NET/ROM stops first: it holds a subscription to the port manager's
        // frame stream and sends through it, so it must be detached before the
        // ports it depends on are torn down.
        if (_netRom is not null) await _netRom.DisposeAsync();
        _commands.NetRom = null;

        if (_dx is not null) await _dx.DisposeAsync();
        _dx = null;

        if (_commandServer is not null) await _commandServer.DisposeAsync();
        if (_sessions is not null) await _sessions.DisposeAsync();
        if (_portManager is not null) await _portManager.DisposeAsync();
    }
}

/// <summary>How a console line should be shown.</summary>
public enum ConsoleLineKind
{
    Info,
    Command,
    Output,
    Warning,
    Error,
}

public sealed record ConsoleLine(ConsoleLineKind Kind, string Text, DateTimeOffset Timestamp)
{
    public string Time => Timestamp.ToString("HH:mm:ss");

    // Bound straight to the style classes in the console's row template, so a
    // line's colour comes from its kind.
    public bool IsInfo => Kind == ConsoleLineKind.Info;
    public bool IsCommand => Kind == ConsoleLineKind.Command;
    public bool IsWarning => Kind == ConsoleLineKind.Warning;
    public bool IsError => Kind == ConsoleLineKind.Error;
}
