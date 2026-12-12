using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.App.Audio;
using QSPacket.App.Services;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.ConsoleTools;
using QSPacket.Core.Internet;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Notice;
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

    /// <summary>
    /// The link layer: ports, NET/ROM routing and beacons. Null before the node
    /// starts and again after it stops.
    /// </summary>
    private NodeHost? _host;

    /// <summary>The open ports, or null when the node is not running.</summary>
    private PortManager? Ports => _host?.Ports;

    /// <summary>
    /// The live ports for a window that must report their state, such as the
    /// setup window's VARA rows. Null before the node starts.
    /// </summary>
    public PortManager? LivePorts => _host?.Ports;
    private LicenseDatabase? _licenses;

    /// <summary>The AX.25 session layer, owned by the node host.</summary>
    private SessionManager? Sessions => _host?.Sessions;

    /// <summary>The command server that answers stations, owned by the node host.</summary>
    private NodeCommandServer? RfCommands => _host?.Commands;

    /// <summary>The mailbox and Winlink gateway, owned by the node host.</summary>
    private MailboxHost? Mailbox => _host?.Mailbox;


    public MainWindowViewModel()
    {
        StatusBar = new StatusBarViewModel();
        State = new NodeStateViewModel(_runtime, statusBar: StatusBar);
        Notices = new NoticesViewModel(() => _shell.Notices, SaveShell, () => ShowMailbox());

        // A suggestion's one button opens the port it names, opens the log, or
        // puts a single change in the confirmation bar. A change still waits
        // for Enter: the rule proposes, the sysop confirms.
        Notices.RunSuggestion = suggestion =>
        {
            switch (suggestion.Action)
            {
                case AssistantAction.ShowPort:
                    State.ShowTable(7);
                    State.ShowPortDetails(suggestion.PortNum);
                    break;

                case AssistantAction.ProposeChange:
                    ProposeAssistantChange(suggestion);
                    break;

                default:
                    WindowRequested?.Invoke(this, "log");
                    break;
            }
        };
        State.AppStatusProvider = ApplicationStatus;
        Monitor = new TrafficMonitorViewModel(PortIdFor);

        // "Show warnings" on the Dashboard opens the Warnings table, which is
        // where the detail behind a fault is written down.
        Dashboard = new DashboardViewModel(
            () =>
            {
                SelectedWorkspace = NetworkWorkspace;
                State.ShowTable(5);
            },
            () => OpenLogCommand.Execute(null));

        // The port rows can act on a port. The window supplies the confirm
        // dialog and the restart itself, so this class never reaches for one.
        State.RestartPortAsync = RestartPortAsync;
        State.ShowTrafficForPort = ShowTrafficForPort;
        State.DiagnosticsProvider = PortDiagnosticsFor;
        State.SparklineProvider = portNum => Feed.SparkFor(portNum)?.Render() ?? "";

        // Slot 1 is the console and is never dropped, so the tab strip always
        // holds a live connection to the node itself.
        Console.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ConsoleViewModel.HasNewLines))
                OnPropertyChanged(nameof(ShowsNewLines));
        };

        var consoleTab = new TerminalTabViewModel(1, "Console", isConsole: true) { IsConnected = true };
        Terminals.Add(consoleTab);
        TrackUnread(consoleTab);
        SelectedTerminal = consoleTab;
        UpdateWatched();
        Config = new QspacketConfig();
        _commands = new CommandProcessor(_runtime, Config, null, PortNumber => Ports?.IsPortRunning(PortNumber) ?? false);

        ConfigPath = ResolveConfigPath();

        Yapp = new YappTransferViewModel(
            (portNum, remote, frame) => Sessions?.SendBytes(portNum, remote, frame) ?? false,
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

    /// <summary>The status bar's own subject: chips and the one-line summary.</summary>
    public StatusBarViewModel StatusBar { get; }

    /// <summary>
    /// The all-ports frame trace shown in place of a table when its bar is open.
    /// </summary>
    public TrafficMonitorViewModel Monitor { get; }

    /// <summary>One page that answers "is the node all right?" without reading four tables.</summary>
    public DashboardViewModel Dashboard { get; }

    /// <summary>The dashboard's sampler and snapshot builder. Filled once a second.</summary>
    public DashboardFeed Feed { get; } = new();

    /// <summary>
    /// Set by the window: asks the sysop before a port drops its link. Null in a
    /// test, which then restarts without asking, as the question is the window's.
    /// </summary>
    public Func<string, string, Task<bool>>? ConfirmRestartAsync { get; set; }

    /// <summary>
    /// Asks the sysop before a live session is closed from its tab. Set by the
    /// window; left null, closing does nothing, because ending a link without
    /// asking is worse than making the sysop click twice.
    /// </summary>
    public Func<string, string, Task<bool>>? ConfirmCloseAsync { get; set; }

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

    // ------------------------------------------------------------ unread lines

    /// <summary>The console's own tab, always the first one.</summary>
    public TerminalTabViewModel? ConsoleTab => Terminals.FirstOrDefault(tab => tab.IsConsole);

    /// <summary>Lines in every conversation that the sysop has not looked at.</summary>
    public int UnreadTotal => Terminals.Sum(tab => tab.UnreadCount);

    public bool HasUnread => UnreadTotal > 0;

    /// <summary>The badge on the Console item. Two digits is all it shows.</summary>
    public string UnreadBadgeText => UnreadTotal > 99
        ? "99+"
        : UnreadTotal.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The Console item's accessible name. The count is spoken, so the badge is
    /// not the only place it exists.
    /// </summary>
    public string ConsoleNavName => HasUnread
        ? $"Console, {UnreadTotal} new line{(UnreadTotal == 1 ? "" : "s")}"
        : "Console";

    /// <summary>True once the window is on screen. Lines before that are not news.</summary>
    [ObservableProperty] private bool _isWindowShown;

    /// <summary>Called by the window when it opens.</summary>
    public void NoteWindowShown() => IsWindowShown = true;

    /// <summary>Marks a tab's unread count as changed for the badges.</summary>
    private void NotifyUnread()
    {
        OnPropertyChanged(nameof(UnreadTotal));
        OnPropertyChanged(nameof(HasUnread));
        OnPropertyChanged(nameof(UnreadBadgeText));
        OnPropertyChanged(nameof(ConsoleNavName));
    }

    /// <summary>Keeps one tab's count reaching the badge.</summary>
    private void TrackUnread(TerminalTabViewModel tab) =>
        tab.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(TerminalTabViewModel.UnreadCount)) NotifyUnread();
        };

    /// <summary>
    /// One tab is watched: the selected one, while the Console workspace is on
    /// screen. Every other tab counts what it receives.
    /// </summary>
    private void UpdateWatched()
    {
        foreach (var tab in Terminals)
            tab.IsWatched = ReferenceEquals(tab, SelectedTerminal) && IsConsoleWorkspace;
    }

    /// <summary>A line on the console is unread when the console is not watched.</summary>
    private void MarkConsoleUnread()
    {
        if (ConsoleTab is { IsWatched: false } tab) tab.MarkUnread(1);
    }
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

        UpdateWatched();
        if (value?.IsWatched == true) value.ClearUnread();
        NotifyUnread();

        OnPropertyChanged(nameof(EntryHint));

        // The tab is what decides the sentence, so it is worked out here and
        // handed to the console that shows it.
        UpdateTypingTarget();
        OnPropertyChanged(nameof(TypingTarget));
    }

    // ---------------------------------------------------------------------- yapp

    /// <summary>The YAPP transfer running on the open session, if there is one.</summary>
    public YappTransferViewModel Yapp { get; }

    [ObservableProperty] private bool _isYappBarOpen;

    [RelayCommand]
    private void ToggleYapp()
    {
        // The transfer bar sits in the Console workspace, so open it there.
        SelectedWorkspace = ConsoleWorkspace;
        IsYappBarOpen = !IsYappBarOpen;
    }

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

    /// <summary>
    /// The console subject: its lines, its command box, its pause and find tools
    /// and its typed history. Kept here as a pass-through because a dozen tests
    /// and the command path read it through the window, and the gain from
    /// repathing all of them is small.
    /// </summary>
    public string CommandInput
    {
        get => Console.CommandInput;
        set => Console.CommandInput = value;
    }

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
        : _pendingChange is null
            ? $"The assistant wants to run: {PendingAction}"
            : $"The assistant suggests: {PendingAction}";

    /// <summary>
    /// A change a rule proposed and the bar is waiting on. Null when the bar is
    /// showing a command, so Enter still runs a command the old way.
    /// </summary>
    private AssistantSuggestion? _pendingChange;

    /// <summary>
    /// Puts one proposed change in the bar, naming the directive and the old and
    /// new value. Nothing is written here: Enter in the bar applies it.
    /// </summary>
    internal void ProposeAssistantChange(AssistantSuggestion suggestion)
    {
        _pendingChange = suggestion;
        PendingAction = $"{suggestion.Directive}={suggestion.NewValue} " +
                        $"(port {suggestion.PortNum}, was {suggestion.OldValue})";
        OnPropertyChanged(nameof(AssistantBarText));
    }

    partial void OnIsAssistantBusyChanged(bool value) => SendCommandCommand.NotifyCanExecuteChanged();

    /// <summary>The whole console as text, for copying to a file.</summary>
    public string OutputText => Console.OutputText;
    [ObservableProperty] private string _statusMessage = "Ready";

    /// <summary>True once the config has been read and ports have been started.</summary>
    [ObservableProperty] private bool _isRunning;

    /// <summary>
    /// The node lamp. A node that has not started is off, not broken: a fresh
    /// install has nothing to run yet, and red is kept for a real failure.
    /// </summary>
    public LampState NodeLamp => IsRunning ? LampState.Up : LampState.Off;

    partial void OnIsRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(NodeLamp));
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(ConnectReason));
    }

    [ObservableProperty] private bool _isFirstRun;

    /// <summary>
    /// The two things a node needs before it can go on the air, in the words
    /// of the notes that already say so.
    /// </summary>
    [ObservableProperty] private IReadOnlyList<ReadinessRow> _readiness = [];

    /// <summary>
    /// True when this run started with every network service off, because the
    /// last run did not stop cleanly. The qualifier says so wherever the node
    /// says what it is doing, and Attention keeps a row until the run ends.
    /// </summary>
    [ObservableProperty] private bool _isSafeMode;

    partial void OnIsSafeModeChanged(bool value) => OnPropertyChanged(nameof(NodeStatusWord));

    /// <summary>The node's state in the badge: "Running · Safe mode" when it is.</summary>
    public string NodeStatusWord => IsSafeMode ? $"{StatusMessage} · Safe mode" : StatusMessage;

    partial void OnStatusMessageChanged(string value) => OnPropertyChanged(nameof(NodeStatusWord));

    /// <summary>Connecting needs a running node.</summary>
    public bool CanConnect => IsRunning;

    /// <summary>Why Connect is off, or what it does when it is on.</summary>
    public string ConnectReason =>
        IsFirstRun ? "Set a call sign in Setup before connecting to a station."
        : IsRunning ? "Open the connect bar in the Console"
        : "The node is not running yet.";

    partial void OnIsFirstRunChanged(bool value)
    {
        OnPropertyChanged(nameof(CanConnect));
        OnPropertyChanged(nameof(ConnectReason));
    }

    /// <summary>The console subject, and a pass-through for its lines.</summary>
    public ConsoleViewModel Console { get; } = new();

    /// <summary>
    /// The tail control above the command line. It belongs to the window, not
    /// the console page, because a sysop who scrolled up has scrolled the page
    /// and a control inside it would be above the fold.
    /// </summary>
    public bool ShowsNewLines => IsConsoleWorkspace && Console.HasNewLines;

    public ObservableCollection<ConsoleLine> Lines => Console.Lines;

    /// <summary>The sentence above the command box, owned by the console.</summary>
    public string TypingTarget => Console.TypingTarget;

    /// <summary>
    /// Works out where typing goes from the open tab and tells the console. The
    /// tab is the window's business, so the sentence is computed here and shown
    /// there.
    /// </summary>
    private void UpdateTypingTarget() =>
        Console.TypingTarget = ConsoleTargets.Describe(
            SelectedTerminal is null or { IsConsole: true },
            SelectedTerminal?.RemoteCall ?? "",
            SelectedTerminal?.Title ?? "",
            SelectedTerminal?.PortNum ?? 0);

    /// <summary>Raised when a modal window should be shown.</summary>
    public event EventHandler<string>? WindowRequested;

    // -------------------------------------------------------------------- startup

    /// <summary>
    /// A configuration file named on the command line, with <c>--config</c>.
    /// Null means the one in the user's data folder. It exists so a second node
    /// can run beside the first on one computer, each with its own folder.
    /// </summary>
    public static string? ConfigPathOverride { get; set; }

    /// <summary>Where this run reads its configuration: the path given, or the default.</summary>
    /// <summary>
    /// Carries out a model choice left by the installer. The note is one line in
    /// the settings folder; it is cleared once the model is in place, or when the
    /// choice cannot be honoured, so the program never asks twice.
    /// </summary>
    private async Task RunInstallerModelChoiceAsync()
    {
        string settingsDir = Path.GetDirectoryName(ConfigPath) ?? DataDirectory;
        if (PendingModelInstall.Read(settingsDir) is null) return;

        string modelsDir = Path.Combine(settingsDir, ModelCatalog.FolderName);
        AppendLine(ConsoleLineKind.Info, "The installer asked for an assistant model; fetching it now.");

        var progress = new Progress<ModelDownloadProgress>(p =>
        {
            StatusMessage = p.TotalBytes > 0
                ? $"{p.Message} {p.BytesReceived * 100 / p.TotalBytes}%"
                : p.Message;
        });

        PendingModelInstall.Result result = await PendingModelInstall
            .RunAsync(settingsDir, modelsDir, new ModelDownloader(), progress)
            .ConfigureAwait(true);

        AppendLine(
            result.Outcome == PendingModelInstall.Outcome.Failed
                ? ConsoleLineKind.Warning
                : ConsoleLineKind.Info,
            result.Message ?? "");

        // The installer's choice is the sysop's choice, so the model is named in
        // the configuration. Without that, a folder holding the bundled model
        // and a second one would be reported as ambiguous, and the one the
        // sysop asked for would not be the one used.
        if (result.Path is { Length: > 0 } modelPath)
        {
            Config.LlmModelPath = modelPath;
            await SaveConfigAsync();
        }

        StatusMessage = result.Outcome == PendingModelInstall.Outcome.Failed
            ? "Model not installed"
            : "";
    }

    public static string ResolveConfigPath() =>
        string.IsNullOrWhiteSpace(ConfigPathOverride)
            ? DefaultConfigPath()
            : Path.GetFullPath(ConfigPathOverride);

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
        _configTextAsLoaded = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "";

        if (NormaliseApplications()) await SaveConfigAsync();

        _commands.UpdateConfig(Config);
        State.ApplyConfig(Config);
        _runtime.ApplyConfig(Config);

        IsFirstRun = Config.NodeCall.Length == 0;
        Readiness = NodeReadiness.Build(Config);

        AppendLine(ConsoleLineKind.Info, $"Configuration: {ConfigPath}");

        // The Windows installer cannot fetch a gigabyte through its own script,
        // so a model chosen there is fetched here, by the downloader that checks
        // the pinned hash. Nothing happens unless the installer asked.
        await RunInstallerModelChoiceAsync();

        foreach (var diagnostic in Config.Diagnostics)
            AppendLine(SeverityToKind(diagnostic.Severity), diagnostic.ToString());

        if (IsFirstRun)
        {
            AppendLine(ConsoleLineKind.Info, "");
            AppendLine(ConsoleLineKind.Info, "This looks like a first run: no NODECALL is set.");
            AppendLine(ConsoleLineKind.Info, "Open Setup → Setup Wizard to configure the node.");
            StatusMessage = "First run — setup required";
            return;
        }

        await LoadLicenseDatabaseAsync();

        // A marker left on disk means the last run did not reach a clean stop.
        // This run starts with every network service off and says so, so a
        // fault that took the last run down is not repeated before it is seen.
        _safeMode = SafeModeMarker.IsSet(DataDirectory);
        SafeModeMarker.Set(DataDirectory);

        IsSafeMode = _safeMode;

        if (_safeMode)
        {
            AppendLine(ConsoleLineKind.Warning,
                "The last run did not stop cleanly, so this run started in safe mode: the telnet " +
                "console, SNMP agent, APRS-IS gateway, node map, CMS relay and Winlink telnet port " +
                "are off. Reload the configuration to start them again.");
        }

        await StartPortsAsync();

        // Traffic counters are bumped without a state change, so the TX and RX
        // lamps need their own tick to go out again.
        State.StartActivityTimer();

        IsRunning = true;
        StatusMessage = "Running";
        AppendLine(ConsoleLineKind.Info, "Type HELP for the command list.");
        RefreshNotes();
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

    /// <summary>
    /// Starts the link layer and then the session layer on top of it. The
    /// ports, NET/ROM and beacons are run by <see cref="NodeHost"/>, so the
    /// same node can run without a window.
    /// </summary>
    /// <summary>
    /// Waits for a task on a pool thread. The command server and the assistant
    /// ask for their answers synchronously, and a caller that waited on the UI
    /// thread would stall it for the length of a lookup.
    /// </summary>
    private static T Blocking<T>(Func<Task<T>> work) => Task.Run(work).GetAwaiter().GetResult();

    /// <summary>Waits for a task that has no result on a pool thread.</summary>
    private static void Blocking(Func<Task> work) => Task.Run(work).GetAwaiter().GetResult();

    private async Task StartPortsAsync()
    {
        _host = new NodeHost(_runtime, () => Config, new NodeHostOptions
        {
            // Licence checking is the application's decision: a node with no
            // database admits everyone, and says so.
            Policy = () => _licenses is null ? null : new AccessPolicy(_licenses),

            // A peer added at the node prompt is written to the config, the
            // same way the Applications window writes it, so it survives a
            // reload instead of vanishing at the next restart.
            SaveConfig = SaveConfigAsync,
            InfoText = ReadInfoPage,
            // The command server's handlers are synchronous, so these calls
            // have to block. They run on the pool, away from the UI thread, so
            // a slow database or network lookup cannot freeze the window and
            // there is no context for a deadlock to form on.
            LicenseLookup = call =>
                _licenses is null ? null : Blocking(() => _licenses.LookupAsync(call)),
            AccessCheck = (call, port) =>
                _licenses is null
                    ? AccessDecision.Allow("No licence database is loaded.")
                    : Blocking(() => new AccessPolicy(_licenses).CheckAsync(call, port)),
            // The assistant is built by the host. It runs commands through
            // this processor, and tells this window when it starts or stops
            // so the console has the same service the RF prompt has.
            AssistantExecute = cmd => Blocking(() => _commands.ExecuteAsync(cmd)),
            AssistantChanged = service => _commands.Llm = service,
            AssistantDataDirectory = Path.GetDirectoryName(ConfigPath) ?? ".",

            // The mailbox and Winlink gateway start with the node, before any
            // port is attached. The HF side needs the soundcard, which belongs
            // to this application, so the soundcard is handed to the host here
            // and the host starts and stops the gateway itself.
            Mailbox = new MailboxHostOptions
            {
                DataDirectory = Path.GetDirectoryName(ConfigPath) ?? ".",
            },

            // The soundcard is this application's hardware. The host only
            // needs the loopback ports the internal modem listens on, so it
            // asks for a station and disposes of it with the gateway.
            HfGateway = new HfGatewayOptions { StartSoundcard = StartSoundcard },

            // The forwarding timer is the node's, but the interval is a
            // setting the sysop changes in Setup, so it is asked for afresh
            // each time the host starts the timer.
            ForwardInterval = () => Config.ForwardIntervalMinutes > 0
                ? TimeSpan.FromMinutes(Config.ForwardIntervalMinutes)
                : null,

            // The failures behind the backoff, the sysop's hold and a message's
            // priority live beside the config, so a restart does not forget a
            // peer that has been off all night and retry it every cycle.
            ForwardStatePath = Path.Combine(
                Path.GetDirectoryName(ConfigPath) ?? DataDirectory, "forward-state.json"),

            // The daily statistics: the host counts the sessions at its gate,
            // the window adds the frame and station samples, and both use this
            // one store so there is one file and one writer.
            StatisticsPath = StatisticsStore.PathFor(ConfigPath),
            StatisticsRetention = () => Config.StatisticsRetentionDays,

            // Chat, weather, propagation and the DX feed live in the host,
            // and so do the network services (telnet console, APRS-IS
            // gateway, node map and SNMP), which answer on their own
            // sockets rather than on the node prompt.
        });
        _host.Logged += (_, e) => AppendLine(SeverityToKind(e.Severity), e.Message);

        // The same words, kept with a time and a severity, so a fault is still
        // there after the console has scrolled past it.
        _host.Events.Added += (_, entry) => State.AddRuntimeEvent(entry);
        _host.MailboxChanged += (_, _) => OnMailboxChanged();
        _host.AppsChanged += (_, _) => OnAppsChanged();

        // The host greets an inbound NET/ROM circuit with the node prompt.
        // The window only says, on screen, that a circuit opened.
        _host.CircuitOpened += (_, e) =>
        {
            AppendLine(ConsoleLineKind.Info,
                $"NET/ROM circuit {(e.IsInbound ? "from" : "to")} {e.OriginatingUser} on {e.PortId}");
        };

        _host.SafeMode = _safeMode;
        await _host.StartAsync();

        Monitor.Attach(_host.Ports!);

        // Let the console report and probe routing state. The RF command server
        // takes its own copy when it is created.
        _commands.NetRom = _host.NetRom;

        // Text on a terminal's own session goes to that tab and nowhere else.
        // The session layer reports its own log lines through the host.
        if (Sessions is not null)
        {
            Sessions.InputReceived += OnTerminalInput;
            Sessions.SessionClosed += OnTerminalClosed;
            Sessions.Layer3DataReceived += OnSessionBytes;
        }
    }

    /// <summary>
    /// Takes the chat room's state to the screen, and puts the console in the
    /// room so the sysop sees what the stations see while it is open there.
    /// The host starts the room during its own start, so the window reads the
    /// result here rather than after the fact.
    /// </summary>
    private void OnAppsChanged()
    {
        ChatState = _host?.ChatState ?? "No chat room is configured.";
        ChatStatus = _host?.ChatStatus ?? "not configured";

        if (_host?.Chat is { } chat)
        {
            chat.LineAdded += (_, line) =>
            {
                if (_consoleChat) AppendLine(ConsoleLineKind.Output, line.Format());
            };
        }

        State.Refresh();
    }

    /// <summary>
    /// Starts this computer's internal ARDOP modem on its soundcard, for the
    /// host's HF gateway. Returns null, after saying why, when this computer
    /// has no Windows soundcard access.
    /// </summary>
    private ISoundcardModem? StartSoundcard(QspacketConfig config)
    {
        if (!ArdopAudio.Supported)
        {
            AppendLine(ConsoleLineKind.Error,
                "The internal ARDOP modem needs Windows soundcard access; " +
                "use ARDOPMODEM=EXTERNAL on this computer.");
            return null;
        }

        return ArdopSoundcardStation.Start(
            $"{config.ArdopCallsign.Trim().ToUpperInvariant()} internal modem",
            config.ArdopGrid,
            config.ArdopCapture,
            config.ArdopPlayback,
            config.ArdopPtt,
            config.ArdopPttPort);
    }

    /// <summary>
    /// Takes the mailbox's state to the screen. The host starts the mailbox
    /// during its own start, so the window reads the result here rather than
    /// after the fact.
    /// </summary>
    private void OnMailboxChanged()
    {
        BbsState = Mailbox?.State ?? "No BBS is configured.";
        BbsStatus = Mailbox?.Status ?? "not configured";

        // The host starts the HF gateway with the mailbox, so its state is
        // ready by the time this runs.
        RefreshHfState();

        State.Refresh();
    }

    /// <summary>
    /// Takes the HF gateway's state to the screen. The panel shows it all the
    /// time, so a node with ARDOP off reads "Off" rather than looking like a
    /// fault or an empty box. A failed start keeps its reason until the next
    /// reload.
    /// </summary>
    private void RefreshHfState()
    {
        var gateway = _host?.HfGateway;

        HfIsLive = gateway?.IsRunning == true;
        HfState = gateway?.State ?? "Off";

        // The RMS box follows the gateway, not the alias. An alias that answers
        // while the gateway is switched off is a promise the node cannot keep.
        // "offline" is its own word: the gateway was asked for and is not on
        // the air, so the node must not look as if HF were simply switched off.
        RmsStatus = gateway is null
            ? "not running"
            : gateway.HasGivenUp ? "offline"
            : gateway.IsRunning ? "running" : "stopped";

        RefreshServices();
    }

    /// <summary>The live chat room, owned by the node host.</summary>
    public ChatService? Chat => _host?.Chat;

    /// <summary>A one-line chat status for the UI.</summary>
    [ObservableProperty] private string _chatState = "No chat room is configured.";

    /// <summary>Short state word for the CHAT application box.</summary>
    [ObservableProperty] private string _chatStatus = "not configured";

    /// <summary>
    /// The running mailbox's store, or null when no BBS is running. The mailbox
    /// window edits this one, so its view and the BBS command never disagree.
    /// </summary>
    public BbsStore? BbsStore => _host?.Mailbox?.Store;

    /// <summary>
    /// The running mailbox's user list, or null when no BBS is running. The
    /// directory edits this one, because the BBS reads it on the next login:
    /// a block saved here is a block at the door.
    /// </summary>
    public BbsUserStore? BbsUsers => _host?.Mailbox?.Users;

    /// <summary>A one-line BBS status for the UI.</summary>
    [ObservableProperty] private string _bbsState = "No BBS is configured.";

    /// <summary>Short state word for the BBS application box.</summary>
    [ObservableProperty] private string _bbsStatus = "not configured";

    /// <summary>One line saying what the HF gateway is doing, for the node panel.</summary>
    [ObservableProperty] private string _hfState = "Off";

    /// <summary>True when the HF gateway is answering, for the panel lamp.</summary>
    [ObservableProperty] private bool _hfIsLive;

    /// <summary>
    /// The HF bearer lamp. "Off" is a choice and stays grey; a gateway that
    /// failed or was given up on is a fault and goes red.
    /// </summary>
    public LampState HfLamp =>
        HfIsLive ? LampState.Up
        : HfState.StartsWith("failed", StringComparison.OrdinalIgnoreCase)
          || HfState.StartsWith("offline", StringComparison.OrdinalIgnoreCase)
            ? LampState.Fault
        : LampState.Off;

    partial void OnHfIsLiveChanged(bool value) => OnPropertyChanged(nameof(HfLamp));

    partial void OnHfStateChanged(string value) => OnPropertyChanged(nameof(HfLamp));

    /// <summary>What the Winlink gateway is doing, for the RMS application lamp.</summary>
    [ObservableProperty] private string _rmsStatus = "not running";

    // ------------------------------------------------------------- services

    /// <summary>
    /// The gateway services in the configuration, with the state each already
    /// reports. The Dashboard draws one line from this; nothing here asks a
    /// service anything it does not say by itself.
    /// </summary>
    public ObservableCollection<ServiceLine> GatewayServices { get; } = [];

    [ObservableProperty] private bool _hasServices;

    private DateTimeOffset _servicesAt = DateTimeOffset.MinValue;

    /// <summary>
    /// Rebuilds the Services line, at most once a second.
    /// <para>
    /// The Dashboard tick runs every second, so a state change lands within a
    /// second and the row never redraws more often than a sysop can read it.
    /// </para>
    /// </summary>
    public void RefreshServices(bool force = false)
    {
        DateTimeOffset now = DateTimeOffset.Now;
        if (!force && now - _servicesAt < TimeSpan.FromSeconds(1)) return;

        _servicesAt = now;

        // Present in the configuration: the RMS alias exists or the gateway is
        // switched on; ARDOP has a callsign or its switch is on. A node with
        // neither has no HF services to report.
        bool rms = Config.WinlinkRmsEnabled || Config.Applications.Any(a =>
            a.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase));

        bool hf = Config.ArdopEnabled || Config.ArdopCallsign.Trim().Length > 0;

        IReadOnlyList<ServiceLine> lines = ServiceLines.Build(
            new ServiceReadings(rms, RmsStatus, hf, HfState));

        // Replace in place, so the ItemsControl keeps its scroll and the row
        // does not flicker on every tick.
        for (int i = 0; i < lines.Count; i++)
        {
            if (i < GatewayServices.Count) GatewayServices[i] = lines[i];
            else GatewayServices.Add(lines[i]);
        }

        while (GatewayServices.Count > lines.Count) GatewayServices.RemoveAt(GatewayServices.Count - 1);

        HasServices = GatewayServices.Count > 0;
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
        if (string.Equals(alias, "RMS", StringComparison.OrdinalIgnoreCase)) return RmsStatus;

        var application = Config.Applications.FirstOrDefault(a =>
            a.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase));

        if (application is null) return "alias only";

        return application.AnswersOnSsid && application.Callsign.Length > 0
            ? $"answers {application.Callsign}"
            : "node command";
    }

    /// <summary>How many messages the BBS holds, for the console.</summary>
    public int BbsMessageCount => Mailbox?.MessageCount ?? 0;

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

        string input = Console.CommandInput.Trim();
        if (input.Length == 0 || IsAssistantBusy) return;

        Console.CommandInput = "";
        Console.PushHistory(input);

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

        // A rule's proposed change runs through the same bar and the same
        // Enter, but writes one value into the configuration instead of
        // handing a command to the processor.
        if (_pendingChange is { } change)
        {
            await ApplyAssistantChangeAsync(change);
            return;
        }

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
        _pendingChange = null;
        if (PendingAction.Length > 0) PendingAction = "";
        _commands.DiscardPendingCommand();
    }

    /// <summary>
    /// Applies one confirmed change: the directive names the field, and the new
    /// value is checked here rather than trusted. The file is saved at once; a
    /// running port picks the value up when it next opens.
    /// </summary>
    private async Task ApplyAssistantChangeAsync(AssistantSuggestion change)
    {
        var port = Config.Ports.FirstOrDefault(p => p.PortNum == change.PortNum);

        if (port is null
            || !change.Directive.Equals("TXDELAY", StringComparison.OrdinalIgnoreCase)
            || !int.TryParse(change.NewValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out int txDelay)
            || txDelay < 0 || txDelay > 6000)
        {
            ClearPendingAction();
            AppendLine(ConsoleLineKind.Error,
                $"The suggested change ({change.Directive} on port {change.PortNum}) cannot be applied.");
            return;
        }

        ClearPendingAction();

        string oldValue = port.TxDelay?.ToString(CultureInfo.InvariantCulture) ?? "not set";
        port.TxDelay = txDelay;

        await SaveConfigAsync();

        AppendLine(ConsoleLineKind.Info,
            $"Port {change.PortNum} TXDELAY set to {txDelay} (was {oldValue}). " +
            "A running port sends it to the modem when the port next opens; reload to do that now.");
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
            if (Mailbox?.Bbs is null)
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
            if (Chat is null)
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
        if (Mailbox?.Bbs is not { } bbs) return;

        _consoleBbs = new ConsoleBbsSession(
            bbs,
            Config.NodeCall.Length > 0 ? Config.NodeCall : "SYSOP");

        foreach (var line in _consoleBbs.Enter())
            AppendLine(ConsoleLineKind.Output, line);
    }

    private void EnterConsoleChat()
    {
        if (Chat is null) return;

        var join = Chat.Join(ConsoleChatCall, -1, "console", isSysop: true);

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
        if (Chat is null)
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
                Chat.Leave(ConsoleChatCall);
                _consoleChat = false;
                AppendLine(ConsoleLineKind.Info, "Left the chat room.");
                return;
            }

            case "N" or "NAMES" or "USERS" or "WHO":
                foreach (var member in Chat.Members)
                    AppendLine(ConsoleLineKind.Output, $"  {member.Callsign,-12} {member.PortId}");
                return;

            case "L" or "LAST":
                foreach (var line in Chat.Recent(10))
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
                        Chat.Topic.Length > 0 ? $"Topic: {Chat.Topic}" : "No topic is set.");
                    return;
                }

                Chat.SetTopic(rest);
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
                var said = Chat.Private(ConsoleChatCall, parts[1].ToUpperInvariant(), body);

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
                var said = Chat.Say(ConsoleChatCall, trimmed);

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
            Sessions?.SendRaw(member.PortNum, member.Callsign, line.Format() + "\r");
        }
    }

    private void BroadcastChat(string text)
    {
        if (Chat is null) return;

        foreach (var member in Chat.Members)
        {
            if (member.PortNum < 0) continue;
            Sessions?.SendRaw(member.PortNum, member.Callsign, text + "\r");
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
        State.ShowTable(index);
        table = name;
        return true;
    }

    /// <summary>Recalls a previous command, for the up/down arrow keys.</summary>
    public void RecallHistory(int direction) => Console.RecallHistory(direction);

    /// <summary>Completes the current input against the command list.</summary>
    public void CompleteCommand() => Console.CompleteCommand();

    [RelayCommand]
    private void ClearConsole() => Console.ClearConsoleCommand.Execute(null);

    // ------------------------------------------------------------------- windows

    [RelayCommand]
    private void OpenSetupWizard() => WindowRequested?.Invoke(this, "wizard");

    [RelayCommand]
    private void OpenSetupMenu() => WindowRequested?.Invoke(this, "setup");

    /// <summary>
    /// Opens Setup on one of its sections. The menu bar names the setting a
    /// sysop is looking for, so nobody has to read a tab strip to find it.
    /// </summary>
    [RelayCommand]
    private void OpenSetupSection(string section) => WindowRequested?.Invoke(this, "setup:" + section);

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

    /// <summary>
    /// Opens the mailbox window, or says why it cannot open: a node with no BBS
    /// has nothing to show, and an empty window would look like empty mail.
    /// </summary>
    /// <summary>Where the node keeps its files: beside the configuration.</summary>
    public string DataDirectory => Path.GetDirectoryName(ConfigPath) ?? ".";

    /// <summary>
    /// Writes the configuration, the mailbox and the licence cache to one zip,
    /// so a broken node can be put back the way it was.
    /// </summary>
    /// <returns>The names of the files that went in, or null when it failed.</returns>
    public IReadOnlyList<string>? BackUpData(string destination)
    {
        try
        {
            var files = NodeBackup.Create(DataDirectory, destination);

            string text = files.Count == 0
                ? "Backup: there is nothing to save yet."
                : $"Backup written to {destination}";

            AppendLine(ConsoleLineKind.Info, files.Count == 0
                ? "Backup: there is nothing to save yet."
                : $"Backup: {files.Count} file(s) written to {destination}.");

            StatusBar.Say(text, DateTimeOffset.Now);
            return files;
        }
        catch (Exception ex)
        {
            string text = $"Could not write the backup: {ex.Message}";

            AppendLine(ConsoleLineKind.Error, text);
            StatusBar.SayFailure(text);
            return null;
        }
    }

    /// <summary>
    /// Puts the files in a backup back where they came from, then reads the
    /// configuration again so the ports and applications match the files.
    /// </summary>
    /// <returns>The names of the files that were put back, or null on failure.</returns>
    public async Task<IReadOnlyList<string>?> RestoreDataAsync(string source)
    {
        try
        {
            var files = NodeBackup.Restore(DataDirectory, source);

            if (files.Count == 0)
            {
                AppendLine(ConsoleLineKind.Warning,
                    "That file holds none of the node's own files, so nothing was restored.");
                return files;
            }

            AppendLine(ConsoleLineKind.Info,
                $"Restored {files.Count} file(s) from {source}: {string.Join(", ", files)}.");

            // The node now reads the restored files, so a port or an application
            // that the backup brought back starts without a second action.
            await ReloadConfigAsync();

            return files;
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Error, $"Could not restore the backup: {ex.Message}");
            return null;
        }
    }

    [RelayCommand]
    private void ShowMailbox()
    {
        if (_host?.Mailbox?.Store is null)
        {
            AppendLine(ConsoleLineKind.Warning,
                "The mailbox is not running, so there is no mail to show. " +
                "Add a BBS application, then reload the configuration.");
            return;
        }

        WindowRequested?.Invoke(this, "bbs");
    }

    [RelayCommand]
    private void ShowAbout() => WindowRequested?.Invoke(this, "about");

    [RelayCommand]
    private async Task SaveConfig()
    {
        try
        {
            await SaveConfigAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            string text = $"Could not save the configuration: {ex.Message}";

            AppendLine(ConsoleLineKind.Error, text);
            StatusBar.SayFailure(text);
        }
    }

    /// <summary>
    /// Writes a diagnostics file beside the configuration, for a support
    /// request: the build, the machine, the configuration with every secret
    /// removed, and the last console lines.
    /// <para>
    /// The Winlink password is never copied out. Sending a config to get help
    /// must not mean sending the account as well.
    /// </para>
    /// </summary>
    [RelayCommand]
    private async Task SaveDiagnostics()
    {
        try
        {
            string dir = Path.GetDirectoryName(ConfigPath) ?? ".";
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "diagnostics.txt");

            var sb = new StringBuilder();
            sb.AppendLine("QSPacket diagnostics");
            sb.AppendLine($"Written : {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
            sb.AppendLine($"Version : {typeof(MainWindowViewModel).Assembly.GetName().Version}");
            sb.AppendLine($"Runtime : {RuntimeInformation.FrameworkDescription}");
            sb.AppendLine($"OS      : {RuntimeInformation.OSDescription}");
            sb.AppendLine($"Config  : {ConfigPath}");
            sb.AppendLine();
            sb.AppendLine("---- Configuration, secrets hidden ----");
            sb.AppendLine(_parser.Serialize(Config));
            sb.AppendLine("---- Console, last 200 lines ----");

            foreach (var line in Lines.TakeLast(200))
            {
                sb.AppendLine(
                    $"{line.Timestamp:HH:mm:ss} {line.Kind.ToString().ToUpperInvariant(),-7} {line.Text}");
            }

            // What the ports are doing and the frames around the fault. Both are
            // sections a support request asks for first, and both are written
            // from the records the windows show, so they cannot disagree.
            sb.AppendLine(QSPacket.Core.Logs.SupportSections.Ports(
                _runtime.Ports.Select(port => PortDiagnosticsFor(port.PortNum)).OfType<QSPacket.Core.Node.PortDiagnostics>()));

            sb.AppendLine(QSPacket.Core.Logs.SupportSections.Trace(Monitor.AllFrames));

            // Redacted twice on purpose: once for the config, once for the
            // whole file, in case a console line repeated a secret.
            string text = SecretRedaction.Redact(SecretRedaction.Redact(sb.ToString()));

            await File.WriteAllTextAsync(path, text);

            AppendLine(ConsoleLineKind.Info,
                $"Diagnostics saved to {path}, with the Winlink password removed.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppendLine(ConsoleLineKind.Error, $"Diagnostics could not be saved: {ex.Message}");
        }
    }

    /// <summary>
    /// True when this run started with every network service off, because the
    /// last run did not stop cleanly. A reload clears it: the sysop has now
    /// seen the warning and asked for the services again.
    /// </summary>
    private bool _safeMode;

    /// <summary>What the configuration file said when the node last read it.</summary>
    private string _configTextAsLoaded = "";

    /// <summary>
    /// The lines that differ between the file on disk and what the node is
    /// running, or an empty string when they agree. The reload prompt shows
    /// this, so a reload is never blind.
    /// </summary>
    public string DescribePendingChanges()
    {
        try
        {
            string now = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "";
            return ConfigDiff.Describe(_configTextAsLoaded, now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return "";
        }
    }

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

        // A reload is the way out of safe mode: the operator has read the
        // warning, so the network services are allowed to start again.
        _safeMode = false;
        IsSafeMode = false;

        // Beacons and NET/ROM first: both send through the port manager, so
        // they must detach before the ports they depend on are torn down.
        if (_host is not null) await _host.StopRoutingAsync();

        _commands.NetRom = null;

        if (Sessions is not null)
        {
            Sessions.InputReceived -= OnTerminalInput;
            Sessions.SessionClosed -= OnTerminalClosed;
            Sessions.Layer3DataReceived -= OnSessionBytes;
        }

        // The host stops the HF gateway, the mailbox, the command server and
        // the session layer.
        if (_host is not null) await _host.StopSessionsAsync();

        // The monitor subscribes to the manager, so it must let go before the
        // manager is disposed and replaced.
        Monitor.Detach();

        if (_host is not null)
        {
            await _host.DisposeAsync();
            _host = null;
        }

        Config = _parser.ParseFile(ConfigPath);
        _configTextAsLoaded = File.Exists(ConfigPath) ? File.ReadAllText(ConfigPath) : "";

        if (NormaliseApplications()) await SaveConfigAsync();

        _commands.UpdateConfig(Config);
        State.ApplyConfig(Config);
        _runtime.ApplyConfig(Config);
        IsFirstRun = Config.NodeCall.Length == 0;
        Readiness = NodeReadiness.Build(Config);

        AppendLine(ConsoleLineKind.Info, "Configuration reloaded.");
        StatusBar.Say("Reloaded.", DateTimeOffset.Now);

        // The database mode may have changed, so rebuild it before ports start.
        await LoadLicenseDatabaseAsync();

        if (!IsFirstRun)
        {
            await StartPortsAsync();
            IsRunning = true;
        }
        else
        {
            IsRunning = false;
        }

        State.Refresh();
        StatusMessage = "Running";
        RefreshNotes();
    }

    // -------------------------------------------------------------- dashboard

    /// <summary>
    /// Warnings for the Attention list, from the same readiness checks the
    /// Dashboard shows.
    /// <para>
    /// A missing call sign is left out: that node has not started, and the
    /// Not-configured card already says it. A missing port is a warning on a
    /// node that is running, and it carries the one action that sets one up.
    /// </para>
    /// </summary>
    private IReadOnlyList<ActivityRow> AttentionWarnings()
    {
        var rows = new List<ActivityRow>();

        // Safe mode is a fact about this run, not a note that can be dismissed:
        // the row stays while the node runs in it. Its detail is the note's own
        // sentence, taken by id, so the two cannot drift.
        if (IsSafeMode)
        {
            string detail = ConfigNotes.Build(Config, safeMode: true, ModelFileMissing())
                .FirstOrDefault(note => note.Id == "safe-mode")?.Text ?? "";

            rows.Add(new ActivityRow(
                "", "warning", detail, ActivityEntry.Warning,
                "Show warnings", "table:5", "Safe mode is on"));
        }

        if (IsFirstRun) return rows;

        rows.AddRange(NodeReadiness.Build(Config)
            .Where(check => !check.IsMet && check.Key != "call")
            .Select(check => new ActivityRow(
                "", "warning", check.Sentence, ActivityEntry.Warning,
                check.FixLabel, check.FixKey)));

        return rows;
    }

    /// <summary>
    /// Takes one reading of the node for the Dashboard. The window calls this on
    /// a one second timer, so it copies counters and formats sentences only: it
    /// must not wait on a port, a station or the internet.
    /// </summary>
    public void RefreshDashboard()
    {
        // Per-port rates and the session durations ride on the same tick: both
        // are readings of now, and neither belongs on a faster timer.
        Feed.SampleRates(_runtime.Ports, State.TotalFramesRx, State.TotalFramesTx, DateTime.UtcNow);
        StatusBar.PendingMail = Mailbox?.Store?.PendingForward.Count ?? 0;
        State.TickSessions(DateTimeOffset.Now);
        SampleAssistant();

        RefreshServices();

        Feed.Refresh(Dashboard, State, new DashboardReadings(
            Sessions: Sessions?.ActiveSessionCount ?? 0,
            MailHeld: Mailbox?.MessageCount ?? 0,
            MailPending: Mailbox?.Store?.PendingForward.Count ?? 0,
            RmsState: RmsStatus,
            HfState: HfState,
            // The safe-mode note is carried by AttentionWarnings, with its own
            // title and action, so it is left out here rather than shown twice.
            FaultNotes: Notes
                .Where(n => n.Severity == NoteSeverity.Error && n.Id != "safe-mode")
                .Select(n => n.Text)
                .ToList(),
            Services: [.. GatewayServices],
            Warnings: AttentionWarnings()));

        // The notices read the same state one second later, so a port going down
        // or mail arriving is on screen before the sysop reads the console.
        SampleNotices();
    }

    /// <summary>
    /// Everything the details panel can say about one port, or null when the
    /// node does not know the port. Built in Core so the words are tested there.
    /// </summary>
    private PortDiagnostics? PortDiagnosticsFor(int portNum)
    {
        var status = _runtime.FindPort(portNum);
        if (status is null) return null;

        var config = Config.Ports.FirstOrDefault(p => p.PortNum == portNum);
        var rate = Feed.RateFor(portNum);

        return PortDiagnostics.Build(
            status,
            config,
            _host?.Events.Snapshot() ?? [],
            rate?.FramesOutPerMinute ?? 0,
            rate?.FramesInPerMinute ?? 0,
            Config.DireWolfPath,
            Ports?.AudioLevel(portNum));
    }

    /// <summary>
    /// Feeds the assistant's fixed rules the facts the node already has: a down
    /// port, a port that keeps going down, and how long since any port sent a
    /// frame. No model is called and nothing is changed here.
    /// </summary>
    private void SampleAssistant()
    {
        DateTimeOffset now = DateTimeOffset.Now;

        var ports = _runtime.Ports.Select(port =>
        {
            var config = Config.Ports.FirstOrDefault(c => c.PortNum == port.PortNum);

            string failed = port.IsActive
                ? ""
                : PortFaultChain.Build(port, config).FailedLink?.Name ?? "";

            return new AssistantPortFact(
                port.PortNum, port.Id, port.IsActive, port.StatusMessage ?? "", failed, config?.TxDelay);
        }).ToList();

        DateTimeOffset? newest = null;

        foreach (var port in _runtime.Ports)
        {
            foreach (var at in new[] { port.LastTx, port.LastRx })
            {
                if (at is { } moment && (newest is null || moment > newest)) newest = moment;
            }
        }

        TimeSpan silent = newest is { } last
            ? now - last
            : _runtime.Stats.Uptime;

        if (silent < TimeSpan.Zero) silent = TimeSpan.Zero;

        Notices.SampleAssistant(
            ports,
            new AssistantNodeFact(
                silent,
                ports.Count(port => port.IsUp),
                _runtime.RecentConnectFailures,
                _commands.LicenceChecksWithEmptyDatabase > 0),
            now);
    }

    /// <summary>
    /// Closes and reopens one port. The reopen is the same call the node makes
    /// when it starts, so a restarted port is not a second kind of port.
    /// <para>
    /// The port manager does the work: it holds the port lock and stops a
    /// restart that is already waiting, so this cannot race a fault restart.
    /// </para>
    /// </summary>
    private async Task RestartPortAsync(int portNum)
    {
        if (Ports is not { } ports) return;

        var config = Config.Ports.FirstOrDefault(p => p.PortNum == portNum);
        if (config is null) return;

        string id = config.Id.Length > 0 ? config.Id : $"port {portNum}";

        // A down port has no station to drop, so the sysop fixing a cable and
        // pressing Try again does not need a second question first. An open
        // port keeps the question: restarting it interrupts someone.
        bool isUp = _runtime.FindPort(portNum)?.IsActive == true;

        bool confirmed = !isUp || ConfirmRestartAsync is null
            || await ConfirmRestartAsync(
                id,
                $"{id} will close and reopen. A station using it is dropped for a moment; the other ports keep running.");

        if (!confirmed) return;

        try
        {
            AppendLine(ConsoleLineKind.Info, $"Restarting {id}: closing the link.");
            await ports.RestartPortAsync(portNum, "Restarted by operator");
            AppendLine(ConsoleLineKind.Info, $"{id} restarted.");
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Warning, $"{id} did not restart: {ex.Message}");
        }

        State.Refresh();
    }

    /// <summary>Opens the traffic monitor narrowed to one port, when a port row asks.</summary>
    private void ShowTrafficForPort(int portNum)
    {
        Monitor.PortFilter = portNum.ToString(CultureInfo.InvariantCulture);
        State.ShowTable(6);
    }


    /// <summary>
    /// The note the banner shows: the worst one that has not been dismissed.
    /// Null when there is nothing to say, which is most of the time.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNote))]
    [NotifyPropertyChangedFor(nameof(NoteText))]
    private ConfigNote? _currentNote;

    /// <summary>Every note still to be read, worst first. For a test or a count.</summary>
    public IReadOnlyList<ConfigNote> Notes { get; private set; } = [];

    public bool HasNote => CurrentNote is not null;

    public string NoteText => CurrentNote?.Text ?? "";

    /// <summary>
    /// Re-reads the notes for the configuration now running. Called at start,
    /// after a reload and after a dismissal; the notes are conditions, so they
    /// are worked out again rather than remembered.
    /// </summary>
    public void RefreshNotes()
    {
        var notes = ConfigNotes.Build(
            Config, _safeMode, ModelFileMissing(), Licenses?.DatabaseAsOf, DateTimeOffset.UtcNow);
        var dismissed = new ConfigNoteStore(DataDirectory).Dismissed();

        Notes = notes.Where(note => !dismissed.Contains(note.Id)).ToList();
        CurrentNote = Notes.FirstOrDefault();
    }

    /// <summary>
    /// Answers the one question a dashboard of counters cannot: is this node
    /// ready? It reads facts the node already has and prints one line for each,
    /// then one sentence. It opens no port, keys no radio and sends no frame.
    /// </summary>
    [RelayCommand]
    private void CheckNode()
    {
        var report = BuildCheckReport();

        AppendLine(ConsoleLineKind.Info, "Node check");

        foreach (var item in report.Items)
        {
            AppendLine(
                item.State == CheckState.Problem ? ConsoleLineKind.Error : ConsoleLineKind.Output,
                item.Line);
        }

        AppendLine(ConsoleLineKind.Info, report.Summary);
    }

    /// <summary>
    /// The same lines the console gets, as one block for the clipboard, so a
    /// sysop can paste the whole state when asking for help. One builder, so
    /// the copy and the console can never disagree.
    /// </summary>
    public string CheckReportText()
    {
        var report = BuildCheckReport();
        var lines = new List<string> { "Node check" };

        lines.AddRange(report.Items.Select(item => item.Line));
        lines.Add(report.Summary);

        return string.Join(Environment.NewLine, lines);
    }

    private CheckReport BuildCheckReport()
    {
        var ports = _runtime.Ports.Select(port =>
        {
            var config = Config.Ports.FirstOrDefault(c => c.PortNum == port.PortNum);
            var chain = PortFaultChain.Build(port, config, Config.DireWolfPath);

            return new CheckPort(
                port.PortNum,
                port.Id,
                port.IsActive,
                port.StatusMessage ?? "",
                chain.FailedAdvice,
                config?.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase) == true,
                config?.PttMethod ?? "",
                config?.AudioDevice ?? "");
        }).ToList();

        return CheckReport.Build(new CheckFacts(
            Config.NodeCall,
            ports,
            Licenses is not null,
            Licenses?.RecordCount ?? 0,
            Config.LlmEnabled,
            ModelFileMissing()));
    }

    /// <summary>True when the assistant is on but the model it names is not there.</summary>
    private bool ModelFileMissing()
    {
        string path = Config.LlmModelPath.Trim();
        return Config.LlmEnabled && path.Length > 0 && !File.Exists(path);
    }

    /// <summary>Hides the note on screen; the next start keeps it hidden.</summary>
    [RelayCommand]
    private void DismissNote()
    {
        if (CurrentNote is not { } note) return;

        new ConfigNoteStore(DataDirectory).Dismiss(note.Id);
        RefreshNotes();
    }

    /// <summary>
    /// Writes the configuration to disk, then reloads. Saving is atomic: the
    /// file is written to a temporary path and moved into place, so an
    /// interrupted save cannot leave a half-written config that would fail to
    /// parse on the next start.
    /// </summary>
    public async Task SaveConfigAsync() => await SaveConfigAsync(Config);

    /// <summary>
    /// Writes a configuration that is not the one the node is running. Setup
    /// saves its working copy this way: a failed write then leaves the running
    /// node and its own settings untouched, and the caller reloads to pick up
    /// what reached the file.
    /// </summary>
    public async Task SaveConfigAsync(QspacketConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        string? dir = Path.GetDirectoryName(ConfigPath);
        if (dir is not null) Directory.CreateDirectory(dir);

        string text = _parser.Serialize(config);
        string temp = ConfigPath + ".tmp";

        // The previous file is kept, named by the time. A save that loses a
        // setting is then a file to copy back, not an evening's work.
        string? copy = ConfigBackups.CopyBeforeSave(ConfigPath);

        await File.WriteAllTextAsync(temp, text);
        File.Move(temp, ConfigPath, overwrite: true);
        _configTextAsLoaded = text;

        AppendLine(ConsoleLineKind.Info,
            $"Configuration saved to {ConfigPath}" +
            (copy is null ? "" : $"; the previous file is kept as {Path.GetFileName(copy)}"));

        StatusBar.Say($"Saved to {ConfigPath}", DateTimeOffset.Now);
    }

    // ------------------------------------------------------- web status page

    /// <summary>Where the status page answers, or an empty string when it is off.</summary>
    public string WebStatusUrl =>
        QSPacket.Core.Internet.WebStatusServer.Url(Config.WebStatusBind, Config.WebStatusPort);

    /// <summary>
    /// Opens the read-only status page in the sysop's browser. Nothing is sent
    /// and nothing is changed; a node with the page off says so instead of
    /// opening an address that would refuse the connection.
    /// </summary>
    public void OpenWebPage(string? url = null)
    {
        string target = string.IsNullOrWhiteSpace(url) ? WebStatusUrl : url;

        if (target.Length == 0)
        {
            AppendLine(ConsoleLineKind.Info,
                "The status page is off. Set a port in Setup > Network to use it.");
            return;
        }

        WindowRequested?.Invoke(this, "url:" + target);
    }

    /// <summary>
    /// Opens the connect bar with a call already in it, from a table row. It
    /// does not dial: the same button that the sysop presses after typing the
    /// call still does that, so no frame leaves the machine by surprise.
    /// </summary>
    public void OpenConnectFor(string call)
    {
        OpenConnect();

        if (!IsConnectBarOpen) return;

        ConnectCall = call.Trim().ToUpperInvariant();
        AppendLine(ConsoleLineKind.Info,
            $"Connect bar opened for {ConnectCall}. Press Connect to dial.");
    }

    // ---------------------------------------------------------------- terminals

    /// <summary>Opens the connect bar, with the ports that are up offered first.</summary>
    [RelayCommand]
    private void OpenConnect()
    {
        // The connect bar is part of the Console workspace.
        SelectedWorkspace = ConsoleWorkspace;

        ConnectPorts.Clear();
        foreach (var port in Config.Ports.OrderBy(p => p.PortNum))
            ConnectPorts.Add(new PortOption(port.PortNum, port.Id));

        if (ConnectPorts.Count == 0)
        {
            AppendLine(ConsoleLineKind.Warning, "No ports are configured, so there is nothing to connect over.");
            return;
        }

        ConnectPort = ConnectPorts.FirstOrDefault(p => Ports?.IsPortRunning(p.PortNum) == true)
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
        if (Sessions is null)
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
            var session = await Sessions.ConnectAsync(ConnectPort.PortNum, call);
            string remote = session.Context.Remote.ToString();
            string portLabel = ConnectPort.ToString();

            var tab = new TerminalTabViewModel(slot, remote, isConsole: false)
            {
                PortNum = ConnectPort.PortNum,
                RemoteCall = remote,
                IsConnected = true,
                Status = $"connected on {portLabel}",
                State = TerminalState.Connected,
                Application = ApplicationFor(remote),
                PortLabel = $"{ConnectPort.PortNum} {ConnectPort.Id}",
            };

            tab.Append($"*** Connected to {remote} on {portLabel} ***\n");

            Terminals.Add(tab);
            TrackUnread(tab);
            SelectedTerminal = tab;
            IsConnectBarOpen = false;
            ConnectCall = "";

            string licence = CachedLicenceWord(remote);

            AppendLine(ConsoleLineKind.Info, licence.Length > 0
                ? $"Connected to {remote} ({licence}) on {portLabel} (tab {slot})."
                : $"Connected to {remote} on {portLabel} (tab {slot}).");
        }
        catch (Exception ex)
        {
            // The count is kept once, in SessionManager, so the desktop, the
            // console's C command and an RF caller all add to the same fact.
            AppendLine(ConsoleLineKind.Error, $"Could not connect to {call}: {ex.Message}");
        }
    }

    /// <summary>
    /// The licence class word for a call, from the cache and nothing else. A
    /// printed line must not start a network lookup. Empty when the cache holds
    /// no record, so the line simply leaves the class out.
    /// </summary>
    private string CachedLicenceWord(string call) =>
        Licenses is { } licences && licences.TryGetCached(call, out var record)
            ? QSPacket.Core.Tables.LicenseTooltip.Word(record)
            : "";

    /// <summary>
    /// Ends the selected session. Its tab stays so the transcript can still be
    /// read; the console tab is never disconnected.
    /// </summary>
    [RelayCommand]
    private void Disconnect()
    {
        if (SelectedTerminal is not { IsConsole: false } tab) return;

        if (tab.IsConnected && Sessions is not null)
            Sessions.Disconnect(tab.PortNum, tab.RemoteCall, "Disconnected from the terminal");

        CloseTab(tab, "disconnected");
    }

    /// <summary>
    /// Closes a tab from its own strip. A live session asks first: the other
    /// station is mid-exchange, and one stray click must not end it. Cancel
    /// sends nothing and ends nothing.
    /// </summary>
    [RelayCommand]
    private async Task CloseTabAsync(TerminalTabViewModel? tab)
    {
        if (tab is null || tab.IsConsole) return;

        if (tab.State == TerminalState.Connected)
        {
            if (ConfirmCloseAsync is null ||
                !await ConfirmCloseAsync(tab.RemoteCall,
                    $"End the session with {tab.RemoteCall}? " +
                    "The other station sees the link drop, and the transcript goes with it."))
                return;

            if (Sessions is not null)
                Sessions.Disconnect(tab.PortNum, tab.RemoteCall, "Closed from the tab strip");

            CloseTab(tab, "closed by the operator");
        }

        Terminals.Remove(tab);

        if (ReferenceEquals(SelectedTerminal, tab) || SelectedTerminal is null)
            SelectedTerminal = Terminals.FirstOrDefault();
    }

    /// <summary>
    /// Names the application a call sign answers, from the APPLICATION lines.
    /// A session carries no application name of its own, so it has to be looked
    /// up here; an unknown call is a plain station, not an error.
    /// </summary>
    private string ApplicationFor(string call)
    {
        string bare = LicenseDatabase.Bare(call);

        foreach (var application in Config.Applications)
        {
            if (!string.Equals(LicenseDatabase.Bare(application.Callsign), bare,
                    StringComparison.OrdinalIgnoreCase))
                continue;

            return application.Alias.Length > 0
                ? application.Alias
                : $"application {application.ApplNum}";
        }

        return "";
    }

    [RelayCommand]
    private void SelectTerminal(TerminalTabViewModel? tab)
    {
        if (tab is not null) SelectedTerminal = tab;
    }

    /// <summary>
    /// Opens the next tab, wrapping at the end. Ctrl+Tab, so a sysop with a
    /// session open can look at the console without reaching for the mouse.
    /// </summary>
    [RelayCommand]
    private void NextTab()
    {
        if (Terminals.Count == 0) return;

        int index = SelectedTerminal is null ? -1 : Terminals.IndexOf(SelectedTerminal);
        SelectedTerminal = Terminals[(index + 1) % Terminals.Count];
    }

    /// <summary>Opens the previous tab, wrapping at the start. Ctrl+Shift+Tab.</summary>
    [RelayCommand]
    private void PreviousTab()
    {
        if (Terminals.Count == 0) return;

        int index = SelectedTerminal is null ? 0 : Terminals.IndexOf(SelectedTerminal);
        SelectedTerminal = Terminals[(index - 1 + Terminals.Count) % Terminals.Count];
    }

    /// <summary>
    /// Opens the tab in a numbered slot, counting from 1: the console is 1 and
    /// the station tabs follow in the order they were opened. Alt+1 to Alt+9.
    /// A slot with no tab is ignored rather than opening something empty.
    /// </summary>
    [RelayCommand]
    private void SelectSlot(string? slot)
    {
        if (!int.TryParse(slot, out int number)) return;
        if (number < 1 || number > Terminals.Count) return;

        SelectedTerminal = Terminals[number - 1];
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
        tab.State = TerminalStateWords.ReadsAsFault(reason)
            ? TerminalState.Failed
            : TerminalState.Ended;
        tab.Append($"\n*** {reason} ***\n");
    }

    /// <summary>Sends the open session tab's message to its station.</summary>
    private void SendSessionLine(TerminalTabViewModel tab)
    {
        string text = tab.Input.Trim();
        if (text.Length == 0) return;

        tab.Input = "";
        tab.Append($"> {text}\n");

        if (!tab.IsConnected || Sessions is null)
        {
            tab.Append("*** not connected ***\n");
            return;
        }

        if (!Sessions.SendLine(tab.PortNum, tab.RemoteCall, text))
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
        // The node reports from its own threads — a telnet caller arriving, a
        // port faulting — and the console is bound to the window. Filling it
        // from another thread throws, and the throw lands in the node's session
        // code, which is how a telnet caller used to be dropped at the callsign
        // prompt with nothing on screen and nothing in the log.
        Services.UiDispatch.Run(() =>
        {
            Console.Append(kind, text);

            // A line that arrived before the window was on screen is not a
            // badge: the sysop was not looking away from anything.
            if (IsWindowShown) MarkConsoleUnread();
        });

        // The screen is not a record: it is capped and it dies with the window.
        // The same line goes to the log beside the configuration, so a sysop
        // can send the lines from before a fault. The log takes its own lock, so
        // it is written here rather than on the window's thread: a fault line
        // must not wait behind a busy screen.
        WriteToLog(kind, text);
    }

    private NodeLogFile? _logFile;
    private string? _logPath;

    /// <summary>
    /// Appends one console line to the log beside the configuration. The file is
    /// opened on the first line and follows the configuration path, so a test or
    /// a moved config writes its log in the right place. A log fault is never
    /// shown on screen: it would be one line per line, for ever.
    /// </summary>
    private void WriteToLog(ConsoleLineKind kind, string text)
    {
        try
        {
            string path = Path.Combine(Path.GetDirectoryName(ConfigPath) ?? ".", "qspacket.log");

            if (_logFile is null || !string.Equals(_logPath, path, StringComparison.OrdinalIgnoreCase))
            {
                _logFile?.Dispose();
                _logFile = new NodeLogFile(path);
                _logPath = path;
            }

            _logFile.Write($"{kind.ToString().ToUpperInvariant(),-7} {text}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                   or ArgumentException or NotSupportedException)
        {
            // A log that cannot be written must not stop the node.
        }
    }

    private static ConsoleLineKind SeverityToKind(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => ConsoleLineKind.Error,
        DiagnosticSeverity.Warning => ConsoleLineKind.Warning,
        _ => ConsoleLineKind.Info,
    };


    /// <summary>AX.25 sessions open right now, in either direction.</summary>
    public int ActiveSessionCount => Sessions?.ActiveSessionCount ?? 0;

    /// <summary>
    /// True when this port is open on the running node. The Setup window uses it
    /// so a test never disturbs a port that is already carrying traffic.
    /// </summary>
    public bool IsPortRunning(int portNum) =>
        _runtime.Ports.FirstOrDefault(port => port.PortNum == portNum)?.IsActive == true;

    /// <summary>
    /// What closing the window would interrupt, or null when nothing is live.
    /// </summary>
    public string? LiveWorkSummary() => DescribeLiveWork(ActiveSessionCount, _host?.IsForwarding == true);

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

        // The host stops the HF gateway, the assistant, the network services, the chat room
        // and the DX feed, then the mailbox, then the command server and the session
        // layer, then NET/ROM and the beacons, then the ports: each holds a
        // subscription to the one below and sends through it.
        if (_host is not null)
        {
            await _host.DisposeAsync();
            _host = null;
        }

        _commands.NetRom = null;

        _logFile?.Dispose();
        _logFile = null;

        // Reaching here is an orderly stop, so the next start must not think
        // the node crashed. A kill or a power cut never gets here, which is
        // exactly what the marker is for.
        SafeModeMarker.Clear(DataDirectory);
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
