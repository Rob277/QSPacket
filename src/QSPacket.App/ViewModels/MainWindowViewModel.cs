using System.Collections.ObjectModel;
using System.Text;
using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.App.Services;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;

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
    private LicenseDatabase? _licenses;
    private SessionManager? _sessions;
    private NodeCommandServer? _commandServer;

    /// <summary>Shared HTTP client for the LLM assistant.</summary>
    private readonly HttpClient _llmHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    private LlmCommandService? _llmService;
    private ILlmProvider? _llmProvider;
    private string? _activeLlmModel;

    public MainWindowViewModel()
    {
        State = new NodeStateViewModel(_runtime);
        Config = new QspacketConfig();
        _commands = new CommandProcessor(_runtime, Config, null, PortNumber => _portManager?.IsPortRunning(PortNumber) ?? false);

        ConfigPath = DefaultConfigPath();

        AppendBanner();
    }

    // ------------------------------------------------------------------ bindings

    public NodeStateViewModel State { get; }

    public QspacketConfig Config { get; private set; }

    /// <summary>
    /// The licence database, once loaded. Exposed so the setup screen can
    /// import into it and report its size.
    /// </summary>
    public LicenseDatabase? Licenses => _licenses;

    [ObservableProperty] private string _configPath = "";
    [ObservableProperty] private string _commandInput = "";
    [ObservableProperty] private string _outputText = "";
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
    /// Loads configuration and starts the node. A missing config is a first
    /// run, not an error: the wizard is offered instead.
    /// </summary>
    public async Task StartAsync()
    {
        StatusMessage = "Loading configuration…";

        Config = _parser.ParseFile(ConfigPath);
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
        _portManager.PortStateChanged += (_, e) =>
            AppendLine(e.IsActive ? ConsoleLineKind.Info : ConsoleLineKind.Warning,
                $"Port {e.PortNum}: {(e.IsActive ? "up" : $"down — {e.Message}")}");

        await _portManager.OpenAllAsync(Config.Ports);

        foreach (var port in _runtime.Ports.Where(p => !p.IsActive))
            AppendLine(ConsoleLineKind.Warning, $"Port {port.PortNum} ({port.Id}): {port.StatusMessage}");

        StartNetRom();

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
    private void StartNetRom()
    {
        if (_portManager is null) return;

        _netRom = new NetRomService(_runtime, _portManager, () => Config);

        _netRom.Logged += (_, e) => AppendLine(ConsoleLineKind.Warning, $"[NET/ROM] {e.Message}");

        _netRom.CircuitOpened += (_, e) =>
            AppendLine(ConsoleLineKind.Info,
                $"NET/ROM circuit {(e.IsInbound ? "from" : "to")} {e.OriginatingUser} on {e.PortId}");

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
    /// Starts the BBS if the config declares one.
    /// <para>
    /// A BBS is an <c>APPLICATION</c> whose alias is BBS. Without one the node
    /// has no mailbox, and <c>B</c> says so rather than offering an empty one.
    /// </para>
    /// </summary>
    private async Task StartBbsAsync()
    {
        var application = Config.Applications.FirstOrDefault(a =>
            a.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase));

        if (application is null)
        {
            BbsState = "No BBS is configured.";
            if (_commandServer is not null) _commandServer.Bbs = null;
            return;
        }

        string dataDir = Path.GetDirectoryName(ConfigPath) ?? ".";
        string storePath = Path.Combine(dataDir, "bbs-messages.json");

        try
        {
            _bbsStore = new BbsStore(storePath, application.Callsign);
            await _bbsStore.LoadAsync();

            _bbs = new BbsService(_bbsStore, application.Callsign, application.Alias);
            if (_commandServer is not null) _commandServer.Bbs = _bbs;

            // Wire BBS forwarding: the command server's FWD command uses this.
            // Use per-peer route policy from the config.
            var forwarding = new BbsForwardingService(
                _bbsStore,
                application.Callsign,
                (message, peer) =>
                {
                    var entry = Config.ForwardPeers.FirstOrDefault(p =>
                        string.Equals(p.Callsign, peer, StringComparison.OrdinalIgnoreCase));
                    if (entry is null) return message.Type == Packet.Fbb.B2MessageType.Bulletin;
                    if (entry.ForwardPersonalMail) return true;
                    return message.Type == Packet.Fbb.B2MessageType.Bulletin;
                });
            if (_commandServer is not null) _commandServer.BbsForwarding = forwarding;

            BbsState = $"{application.Callsign} ({application.Alias}), {_bbsStore.Count} message(s)";
            AppendLine(ConsoleLineKind.Info,
                $"BBS started: {application.Callsign} ({application.Alias}), " +
                $"{_bbsStore.Count} message(s) held");

            // Start the scheduled forwarding loop if an interval is configured.
            if (Config.ForwardIntervalMinutes > 0)
            {
                _ = ScheduleForwardAsync();
                AppendLine(ConsoleLineKind.Info,
                    $"BBS forwarding scheduled every {Config.ForwardIntervalMinutes} minute(s)");
            }
        }
        catch (Exception ex)
        {
            // A corrupt message store must not stop the node: the radio part
            // still works, and the sysop needs to be told what is wrong.
            BbsState = "BBS failed to start.";
            AppendLine(ConsoleLineKind.Error, $"The BBS could not start: {ex.Message}");
            if (_commandServer is not null) _commandServer.Bbs = null;
        }
    }

    /// <summary>A one-line BBS status for the UI.</summary>
    [ObservableProperty] private string _bbsState = "No BBS is configured.";

    private BbsStore? _bbsStore;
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
            Llm = _llmService,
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

        _sessions.SendFailed += (_, e) =>
            AppendLine(ConsoleLineKind.Warning, $"Could not send to {e.Callsign}: {e.Reason}");

        _sessions.ConnectionDecided += (_, e) =>
        {
            if (e.IsAllowed) _commandServer.GreetStation(e.PortNum, e.Callsign);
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

    [RelayCommand]
    private async Task SendCommandAsync()
    {
        await SendCommandCoreAsync();
    }

    /// <summary>
    /// Runs the current command input. Public so the view's key handler can
    /// invoke it on Enter; the relay command covers the Send button.
    /// </summary>
    public async Task SendCommandCoreAsync()
    {
        string input = CommandInput.Trim();
        if (input.Length == 0) return;

        CommandInput = "";
        _history.Add(input);
        _historyIndex = _history.Count;

        AppendLine(ConsoleLineKind.Command, $"> {input}");

        string? output;
        try
        {
            output = await _commands.ExecuteAsync(input);
        }
        catch (Exception ex)
        {
            AppendLine(ConsoleLineKind.Error, $"Command failed: {ex.Message}");
            return;
        }

        // Navigation is desktop-only and deliberately accepts only complete,
        // allowlisted phrases. The normal command processor always goes first.
        if (output is null && TryNavigateTable(input, out string table))
            output = $"Opened the {table} tab.";

        if (output is null && _commands.Llm is { IsAvailable: true })
        {
            // Treat unrecognised console text as an explicit assistant request.
            // Known commands still take precedence, and assistant actions remain gated.
            output = await _commands.ExecuteAsync("ASK " + input);
        }

        if (output is null)
        {
            AppendLine(ConsoleLineKind.Error,
                $"Unknown command: {input.Split(' ')[0]}. Type HELP for the list.");
            return;
        }

        foreach (var line in output.TrimEnd().Split('\n'))
            AppendLine(ConsoleLineKind.Output, line.TrimEnd('\r'));

        // A command may have changed node state — NODESTEST learns a route,
        // NETROM reports counters that move — so the tables are refreshed here
        // rather than leaving the displays showing what was true before.
        State.Refresh();
    }

    private bool TryNavigateTable(string input, out string table)
    {
        table = "";
        var match = Regex.Match(input,
            @"^(?:please\s+)?(?:open|show|view|switch\s+to|go\s+to)(?:\s+me)?\s+(?:the\s+)?(?<table>nodes|routes|heard|mheard|links|warnings|unmapped|ports)(?:\s+(?:tab|table))?(?:\s+please)?[.!?]?$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        if (!match.Success) return false;

        // Keep these indices in the same order as the TabItems in MainWindow.
        (int index, string name) = match.Groups["table"].Value.ToLowerInvariant() switch
        {
            "nodes" => (0, "Nodes"),
            "routes" => (1, "Routes"),
            "heard" or "mheard" => (2, "Heard"),
            "links" => (3, "Links"),
            "warnings" => (4, "Warnings"),
            "unmapped" => (5, "Unmapped"),
            "ports" => (6, "Ports"),
            _ => (-1, ""),
        };
        if (index < 0) return false;
        SelectedTableIndex = index;
        table = name;
        return true;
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

        // NET/ROM first: it subscribes to the port manager's frame stream, so
        // it must detach before that manager is disposed and replaced.
        if (_netRom is not null)
        {
            await _netRom.DisposeAsync();
            _netRom = null;
        }

        _commands.NetRom = null;

        if (_sessions is not null)
        {
            if (_commandServer is not null)
            {
                await _commandServer.DisposeAsync();
                _commandServer = null;
            }

            await _sessions.DisposeAsync();
            _sessions = null;
        }

        if (_portManager is not null)
        {
            await _portManager.DisposeAsync();
            _portManager = null;
        }

        Config = _parser.ParseFile(ConfigPath);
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
        while (Lines.Count > 5_000) Lines.RemoveAt(0);

        var sb = new StringBuilder();
        foreach (var line in Lines) sb.Append('[').Append(line.Time).Append("] ").AppendLine(line.Text);
        OutputText = sb.ToString();
    }

    private static ConsoleLineKind SeverityToKind(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => ConsoleLineKind.Error,
        DiagnosticSeverity.Warning => ConsoleLineKind.Warning,
        _ => ConsoleLineKind.Info,
    };

    public async ValueTask DisposeAsync()
    {
        StopLlm();

        // NET/ROM stops first: it holds a subscription to the port manager's
        // frame stream and sends through it, so it must be detached before the
        // ports it depends on are torn down.
        if (_netRom is not null) await _netRom.DisposeAsync();
        _commands.NetRom = null;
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
}
