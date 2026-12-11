using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Ports;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The setup wizard: the first thing a new sysop sees, and re-runnable later.
/// <para>
/// It edits a copy of the configuration and only writes on Finish, so cancelling
/// leaves the node exactly as it was. Nothing here is a placeholder: every page
/// writes to a real setting that the node acts on.
/// </para>
/// </summary>
/// <summary>One word in the wizard's stepper.</summary>
public sealed record WizardStep(string Name, bool IsCurrent, bool IsDone)
{
    public string Brush => IsCurrent ? "AccentBrush" : IsDone ? "MutedBrush" : "GhostBrush";

    public FontWeight Weight => IsCurrent ? FontWeight.Bold : FontWeight.Normal;
}

/// <summary>
/// One answer on the Radio page: what it says, and the port values it sets.
/// </summary>
public sealed record WizardHardware(string Label, string Hint, string Line)
{
    /// <summary>Writes the values this answer means. Required, so an answer
    /// cannot be listed without doing something.</summary>
    public required Action<PortEditRow> Apply { get; init; }
}

public sealed partial class SetupWizardViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;
    private readonly QspacketConfig _working;

    public SetupWizardViewModel(MainWindowViewModel main)
    {
        _main = main;

        // Edit a copy, so Cancel is genuinely a no-op.
        _working = main.Config;

        NodeCall = _working.NodeCall;
        NodeAlias = _working.NodeAlias;
        Locator = _working.Locator;
        MapComment = _working.MapComment;

        IdleTimeoutMinutes = _working.IdleTimeoutMinutes;
        SysopPassword = _working.SysopPassword;
        ConnectText = _working.ConnectText;

        AprsIsGate = _working.AprsIsGateEnabled;
        WinlinkRms = _working.WinlinkRmsEnabled;
        DxCluster = _working.DxClusterEnabled;
        NodeMap = _working.NodeMapEnabled;
        Snmp = _working.SnmpEnabled;
        AxipUdp = _working.AxipUdpEnabled;
        Telnet = _working.TelnetEnabled;

        NetRomOnHf = _working.NetRomOnHfEnabled;

        DbMode = _working.CallsignDbMode;
        DbRefreshIntervalDays = _working.CallsignDbRefreshIntervalDays;
        DbOnDemandLookup = _working.CallsignDbOnDemandLookupEnabled;

        LlmEnabled = _working.LlmEnabled;
        LlmModelPath = _working.LlmModelPath;
        DireWolfPath = _working.DireWolfPath;

        Ports = new ObservableCollection<PortEditRow>(
            _working.Ports.Select(PortEditRow.From));

        SelectedPort = Ports.FirstOrDefault();
        CurrentPage = 0;

        BuildSteps();
    }

    // ------------------------------------------------------------------ pages

    public static IReadOnlyList<string> PageTitles { get; } =
    [
        "Station", "Radio", "Ports", "Network", "Callsigns", "Assistant", "Review",
    ];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStationPage))]
    [NotifyPropertyChangedFor(nameof(IsRadioPage))]
    [NotifyPropertyChangedFor(nameof(IsPortsPage))]
    [NotifyPropertyChangedFor(nameof(IsNetworkPage))]
    [NotifyPropertyChangedFor(nameof(IsCallsignsPage))]
    [NotifyPropertyChangedFor(nameof(IsAssistantPage))]
    [NotifyPropertyChangedFor(nameof(IsReviewPage))]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    [NotifyPropertyChangedFor(nameof(CanGoBack))]
    [NotifyPropertyChangedFor(nameof(IsLastPage))]
    [NotifyPropertyChangedFor(nameof(NextLabel))]
    private int _currentPage;

    public bool IsStationPage => CurrentPage == 0;
    public bool IsRadioPage => CurrentPage == 1;
    public bool IsPortsPage => CurrentPage == 2;
    public bool IsNetworkPage => CurrentPage == 3;
    public bool IsCallsignsPage => CurrentPage == 4;
    public bool IsAssistantPage => CurrentPage == 5;
    public bool IsReviewPage => CurrentPage == 6;

    public string PageTitle => $"Step {CurrentPage + 1} of {PageTitles.Count} — {PageTitles[CurrentPage]}";
    public bool CanGoBack => CurrentPage > 0;
    public bool IsLastPage => CurrentPage == PageTitles.Count - 1;
    public string NextLabel => IsLastPage ? "Finish" : "Next";

    /// <summary>The steps as words, with the current one marked. Built from the
    /// pages the wizard really has, so a label cannot name a page that is absent.</summary>
    public ObservableCollection<WizardStep> Steps { get; } = [];

    private void BuildSteps()
    {
        Steps.Clear();

        for (int i = 0; i < PageTitles.Count; i++)
            Steps.Add(new WizardStep(PageTitles[i], i == CurrentPage, i < CurrentPage));
    }

    partial void OnCurrentPageChanged(int value) => BuildSteps();

    /// <summary>Shows the optional settings on the station page.</summary>
    [ObservableProperty] private bool _showMore;

    // ------------------------------------------------------------- station page

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StationValidationMessage))]
    [NotifyPropertyChangedFor(nameof(NodeCallProblem))]
    [NotifyPropertyChangedFor(nameof(IsStationValid))]
    private string _nodeCall = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StationValidationMessage))]
    [NotifyPropertyChangedFor(nameof(NodeAliasProblem))]
    [NotifyPropertyChangedFor(nameof(IsStationValid))]
    private string _nodeAlias = "";

    [ObservableProperty] private string _locator = "";
    [ObservableProperty] private string _mapComment = "";

    [ObservableProperty] private int _idleTimeoutMinutes = 15;
    [ObservableProperty] private string _sysopPassword = "";

    /// <summary>Shows the sysop password on purpose, for reading it back aloud.</summary>
    [ObservableProperty] private bool _showSysopPassword;
    [ObservableProperty] private string _connectText = "";

    /// <summary>
    /// Validates the station page. A callsign must parse, and the alias must fit
    /// NET/ROM's six characters or neighbours cannot see it.
    /// </summary>
    public string StationValidationMessage =>
        NodeCallProblem.Length > 0 ? NodeCallProblem : NodeAliasProblem;

    /// <summary>The sentence under the callsign field, so the reason sits beside it.</summary>
    public string NodeCallProblem
    {
        get
        {
            string call = NodeCall.Trim();

            if (call.Length == 0)
                return "A node callsign is required. This is how the node identifies itself on air.";

            return Packet.Core.Callsign.TryParse(call, out _)
                ? ""
                : $"'{call}' is not a valid callsign. Use the form W1ABC or W1ABC-7.";
        }
    }

    /// <summary>The sentence under the alias field.</summary>
    public string NodeAliasProblem =>
        NodeAlias.Trim().Length > 6
            ? "The alias must be 6 characters or fewer, which is all NET/ROM allows."
            : "";

    public bool IsStationValid => StationValidationMessage.Length == 0;

    // --------------------------------------------------------------- port page

    public ObservableCollection<PortEditRow> Ports { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedPort))]
    private PortEditRow? _selectedPort;

    public bool HasSelectedPort => SelectedPort is not null;

    /// <summary>False on a fresh node, so the page can say there are no ports yet.</summary>
    public bool HasPorts => Ports.Count > 0;

    /// <summary>
    /// The kind of port the Add button makes. The HF packet preset sets the
    /// modem, the error correction and the band together, because a port that
    /// gets only some of those is a port that will not work.
    /// </summary>
    [ObservableProperty] private string _newPortPreset = PortEditRow.PresetOptions[0];

    /// <summary>
    /// A whole port list to start from: the VHF set, the HF set, both, or
    /// nothing. Choosing one replaces the list, because it is a starting point
    /// rather than one more row.
    /// </summary>
    public static IReadOnlyList<string> PortSetOptions { get; } =
    [
        "From scratch",
        "VHF set (2 ports)",
        "HF set (4 ports)",
        "Both sets (6 ports)",
    ];

    [ObservableProperty] private string _newPortSet = PortSetOptions[0];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPortSetMessage))]
    private string _portSetMessage = "";

    public bool HasPortSetMessage => PortSetMessage.Length > 0;

    partial void OnNewPortSetChanged(string value)
    {
        string? name = value switch
        {
            "VHF set (2 ports)" => "VHF set: two Dire Wolf ports",
            "HF set (4 ports)" => "HF set: packet, Mercury and Data2G",
            "Both sets (6 ports)" => "Both sets: VHF and HF",
            _ => null,
        };

        if (name is null) return;

        StartPreset preset = StartPreset.All.First(p => p.Name == name);

        Ports.Clear();
        foreach (var port in preset.Ports.OrderBy(p => p.PortNum))
            Ports.Add(PortEditRow.From(port));

        SelectedPort = Ports.FirstOrDefault();
        OnPropertyChanged(nameof(HasPorts));
        OnPropertyChanged(nameof(HasSelectedPort));

        PortSetMessage = $"{value} replaced the port list. Check each port below, then add or " +
            "remove ports as you need." +
            (!value.StartsWith("VHF", StringComparison.Ordinal)
                ? " Mercury and Data2G must be running, with their own audio and PTT set."
                : "");
    }

    [RelayCommand]
    private void AddPort()
    {
        int next = Ports.Count == 0 ? 1 : Ports.Max(p => p.PortNum) + 1;
        var row = PortEditRow.NewWithPreset(next, NewPortPreset);
        Ports.Add(row);
        SelectedPort = row;
        OnPropertyChanged(nameof(HasPorts));
    }

    [RelayCommand]
    private void RemovePort()
    {
        if (SelectedPort is null) return;
        int index = Ports.IndexOf(SelectedPort);
        Ports.Remove(SelectedPort);
        SelectedPort = Ports.Count > 0 ? Ports[Math.Min(index, Ports.Count - 1)] : null;
        OnPropertyChanged(nameof(HasPorts));
    }

    // ------------------------------------------------------------ network page

    [ObservableProperty] private bool _aprsIsGate;
    [ObservableProperty] private bool _winlinkRms;
    [ObservableProperty] private bool _dxCluster;
    [ObservableProperty] private bool _nodeMap;
    [ObservableProperty] private bool _snmp;
    [ObservableProperty] private bool _axipUdp;
    [ObservableProperty] private bool _telnet;
    [ObservableProperty] private bool _netRomOnHf;

    /// <summary>
    /// Warns when the sysop has enabled NET/ROM on HF. It is legal but chatty
    /// and poorly suited to the band, so they should have chosen it knowingly.
    /// </summary>
    public string NetRomOnHfWarning => NetRomOnHf
        ? "NET/ROM broadcasts NODES frequently, which is poorly suited to HF. " +
          "Consider leaving this off and running NET/ROM on VHF/UHF only."
        : "";

    partial void OnNetRomOnHfChanged(bool value) => OnPropertyChanged(nameof(NetRomOnHfWarning));

    // ---------------------------------------------------------- callsigns page

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DbModeDescription))]
    [NotifyPropertyChangedFor(nameof(ShowsLookupOption))]
    private CallsignDbMode _dbMode = CallsignDbMode.CacheOnly;

    [ObservableProperty] private int _dbRefreshIntervalDays;
    [ObservableProperty] private bool _dbOnDemandLookup;

    public IReadOnlyList<CallsignDbMode> DbModes { get; } = Enum.GetValues<CallsignDbMode>();

    /// <summary>Explains the consequence of the chosen mode in plain terms.</summary>
    public string DbModeDescription => DbMode switch
    {
        CallsignDbMode.FullLocalDatabase =>
            "The whole FCC amateur database is kept locally. Callsigns resolve with no network " +
            "access at all, which is the most private option and needs about 200 MB of disk.",
        CallsignDbMode.CacheWithLookup =>
            "A small cache is kept, and callsigns not in it can be looked up on demand. This is " +
            "the only mode that reaches the network, and only if you enable lookups below.",
        _ =>
            "Only callsigns already seen are known. Anything else is treated as unverified " +
            "and gets no RF access on any band (HF or VHF/UHF). No network access at any point.",
    };

    /// <summary>On-demand lookup is only meaningful in the lookup mode.</summary>
    public bool ShowsLookupOption => DbMode == CallsignDbMode.CacheWithLookup;

    // ----------------------------------------------------------- assistant page

    [ObservableProperty] private bool _llmEnabled;
    [ObservableProperty] private string _llmModelPath = "";

    [ObservableProperty] private string _direWolfPath = "";

    // ---------------------------------------------------------------- actions

    [RelayCommand]
    private void Back()
    {
        if (CanGoBack) CurrentPage--;
    }

    [RelayCommand]
    private async Task NextAsync()
    {
        if (!IsLastPage)
        {
            // Do not let the sysop past an invalid station page.
            if (IsStationPage && !IsStationValid) return;
            CurrentPage++;
            return;
        }

        await FinishAsync();
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);

    /// <summary>Asks the window to confirm a question before something reaches the air.</summary>
    public Func<ConfirmRequest, Task<bool>>? ConfirmAsync { get; set; }

    // ------------------------------------------------------------------- radio

    /// <summary>
    /// The five answers on the Radio page. The labels say what the thing is in
    /// plain words first, with a brand only as an example, because a sysop may
    /// have borrowed the radio or run a club node rather than bought a box.
    /// </summary>
    public static IReadOnlyList<WizardHardware> HardwareChoices { get; } =
    [
        new("A soundcard interface",
            "A box such as a DigiRig or a SignaLink, plugged into the radio and this computer's USB.",
            "A box such as a DigiRig or a SignaLink, plugged into the radio and this computer's USB. " +
            "QSPacket runs Dire Wolf to do the modem work. Set the PTT method on the next page.")
        {
            Apply = row =>
            {
                row.Kind = PortKind.SoundCard;
                row.Id = "VHF";
                row.ModemSpeed = 1200;
                row.AudioDevice = "0.0.0.0";
                row.Band = PortBand.VhfUhf;
            },
        },

        new("A TNC with a serial cable",
            "A box such as a Kantronics, TNC-X or MFJ with the modem inside.",
            "A box such as a Kantronics, TNC-X or MFJ with the modem inside. QSPacket talks to it over " +
            "a COM port. Choose the COM port and the speed the TNC uses on the next page.")
        {
            Apply = row =>
            {
                row.Kind = PortKind.Serial;
                row.Id = "VHF";
                row.BaudRate = 9600;
                row.Band = PortBand.VhfUhf;
            },
        },

        new("A modem program on this computer or another one",
            "Programs such as Dire Wolf or QtSoundModem, listening on a KISS port.",
            "Programs such as Dire Wolf or QtSoundModem. QSPacket connects to the KISS port the program " +
            "listens on. 8001 is the usual one.")
        {
            Apply = row =>
            {
                row.Kind = PortKind.Tcp;
                row.Id = "VHF";
                row.IpAddress = "127.0.0.1";
                row.TcpPort = 8001;
                row.Band = PortBand.VhfUhf;
            },
        },

        new("A Mercury or Data2G modem",
            "The modem program holds the radio, on an HF channel.",
            "The modem program holds the radio. QSPacket connects to its control and data ports. " +
            "Start the modem before the node.")
        {
            Apply = row =>
            {
                row.Kind = PortKind.VARA;
                row.Id = "HF";
                row.IpAddress = "127.0.0.1";
                row.TcpPort = 8300;
                row.VaraDataPort = 8301;
                row.VaraProgram = "MERCURY";
                row.VaraRole = "STANDBY";
                row.Band = PortBand.Hf;
            },
        },

        new("No radio yet",
            "A loopback port, so the node can be tested with no radio.",
            "A loopback port carries frames between two ends on this computer, so you can test the node " +
            "with no radio. You can add a radio port later.")
        {
            Apply = row =>
            {
                row.Kind = PortKind.Internal;
                row.Id = "TEST";
                row.Band = PortBand.Unknown;
            },
        },
    ];

    /// <summary>What the chosen answer set, in one line under the buttons.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasHardwareLine))]
    private string _hardwareLine = "";

    public bool HasHardwareLine => HardwareLine.Length > 0;

    /// <summary>
    /// The row the Radio page made. Kept so a second visit changes that row
    /// instead of adding another, and so a port list the sysop made by hand is
    /// never replaced.
    /// </summary>
    private PortEditRow? _hardwareRow;

    /// <summary>
    /// Applies one answer: it makes the port, or updates the one this page made,
    /// and selects it so the Ports page shows what was chosen.
    /// </summary>
    [RelayCommand]
    private void ChooseHardware(WizardHardware? choice)
    {
        if (choice is null) return;

        if (_hardwareRow is null || !Ports.Contains(_hardwareRow))
        {
            int number = Ports.Count == 0 ? 1 : Ports.Max(port => port.PortNum) + 1;

            _hardwareRow = PortEditRow.New(number);
            Ports.Add(_hardwareRow);
        }

        choice.Apply(_hardwareRow);

        SelectedPort = _hardwareRow;
        HardwareLine = choice.Line;
    }

    /// <summary>
    /// Keys one port's PTT line, through the row's one copy of the test. A new
    /// sysop's first question is whether the radio is keyed at all.
    /// </summary>
    [RelayCommand]
    private async Task TestPttAsync(PortEditRow? row)
    {
        if (row is null) return;

        await row.TestPttAsync(ConfirmAsync);
    }

    /// <summary>
    /// Listens on one port for ten seconds and says what it heard. The other
    /// half of the PTT test: a node whose radio keys but hears nothing looks
    /// healthy until the first station calls. Nothing is transmitted.
    /// </summary>
    [RelayCommand]
    private async Task TestReceiveAsync(PortEditRow? row)
    {
        if (row is null || IsTestingReceive) return;

        var before = _main.State.Ports.FirstOrDefault(p => p.PortNum == row.PortNum);
        string id = row.Id.Length > 0 ? row.Id : $"port {row.PortNum}";

        if (before is null)
        {
            ReceiveTestResult =
                $"{id} is not part of the running node yet. Finish the wizard, start the node, "
                + "then open the wizard again to listen.";
            return;
        }

        if (!before.IsActive)
        {
            ReceiveTestResult =
                $"{id} is down, so it cannot hear anything. Fix the link first; the port card "
                + "names what failed.";
            return;
        }

        IsTestingReceive = true;
        ReceiveTestResult = $"Listening on {id} for 10 seconds. Nothing is transmitted.";

        long frames = before.FramesRx;
        long bad = before.FramesBad;

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(10));
        }
        finally
        {
            IsTestingReceive = false;
        }

        var after = _main.State.Ports.FirstOrDefault(p => p.PortNum == row.PortNum);
        if (after is null) return;

        ReceiveTestResult = ReceiveSentence(id, (int)(after.FramesRx - frames), (int)(after.FramesBad - bad));
    }

    /// <summary>What the ten-second listen found, in one sentence.</summary>
    public static string ReceiveSentence(string id, int frames, int bad)
    {
        if (frames <= 0)
            return $"Heard nothing on {id} in 10 seconds. Check the antenna, the squelch and the "
                 + "audio level, then listen again.";

        if (bad > 0)
            return $"Heard {frames} frame(s) on {id}, but {bad} did not decode. Check the audio "
                 + "level and the modem speed.";

        return $"Good: heard {frames} frame{(frames == 1 ? "" : "s")} on {id} in 10 seconds.";
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasReceiveTestResult))]
    private string _receiveTestResult = "";

    public bool HasReceiveTestResult => ReceiveTestResult.Length > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanTestReceive))]
    private bool _isTestingReceive;

    public bool CanTestReceive => !IsTestingReceive;

    /// <summary>Raised when the wizard should close; true when it saved.</summary>
    public event EventHandler<bool>? CloseRequested;

    private async Task FinishAsync()
    {
        if (!IsStationValid) return;

        ApplyToConfig();

        await _main.SaveConfigAsync();
        await _main.ReloadConfigAsync();

        _main.AppendLine(ConsoleLineKind.Info, "");
        _main.AppendLine(ConsoleLineKind.Info, "Setup complete. The node is configured.");

        CloseRequested?.Invoke(this, true);
    }

    /// <summary>Copies the wizard's values into the live configuration.</summary>
    private void ApplyToConfig()
    {
        _working.NodeCall = NodeCall.Trim().ToUpperInvariant();
        _working.NodeAlias = NodeAlias.Trim().ToUpperInvariant();
        _working.Locator = Locator.Trim().ToUpperInvariant();
        _working.MapComment = MapComment.Trim();

        _working.IdleTimeoutMinutes = IdleTimeoutMinutes;
        _working.SysopPassword = SysopPassword;
        _working.ConnectText = ConnectText;

        _working.AprsIsGateEnabled = AprsIsGate;
        _working.WinlinkRmsEnabled = WinlinkRms;
        _working.DxClusterEnabled = DxCluster;
        _working.NodeMapEnabled = NodeMap;
        _working.SnmpEnabled = Snmp;
        _working.AxipUdpEnabled = AxipUdp;
        _working.TelnetEnabled = Telnet;

        _working.NetRomOnHfEnabled = NetRomOnHf;

        _working.CallsignDbMode = DbMode;
        _working.CallsignDbRefreshIntervalDays = DbRefreshIntervalDays;
        _working.CallsignDbOnDemandLookupEnabled = DbOnDemandLookup;

        _working.LlmEnabled = LlmEnabled;
        _working.LlmModelPath = LlmModelPath.Trim();
        _working.DireWolfPath = DireWolfPath.Trim().Length > 0 ? DireWolfPath.Trim() : "direwolf";

        // Rebuild the port list from the edited rows.
        _working.Ports.Clear();
        foreach (var row in Ports.OrderBy(p => p.PortNum))
            _working.Ports.Add(row.ToConfig());
    }
}

/// <summary>
/// One editable port row in the wizard and setup menu.
/// </summary>
public sealed partial class PortEditRow : ObservableObject
{
    [ObservableProperty] private int _portNum;
    [ObservableProperty] private string _id = "";
    [ObservableProperty] private string _type = "ASYNC";
    [ObservableProperty] private string _protocol = "KISS";
    [ObservableProperty] private string _comPort = "";
    [ObservableProperty] private string _ipAddress = "127.0.0.1";
    [ObservableProperty] private int _tcpPort;
    [ObservableProperty] private int _baudRate = 9600;
    [ObservableProperty] private int _quality = 200;
    [ObservableProperty] private int _txDelay = 300;
    [ObservableProperty] private int _slotTime = 100;
    [ObservableProperty] private int _persist = 63;

    /// <summary>
    /// MAXFRAME: how many frames may be outstanding on this port. Zero means
    /// the default, and is how a port with no MAXFRAME line stays that way.
    /// </summary>
    [ObservableProperty] private int _maxFrame;

    /// <summary>TXTAIL in ms: the hold after the last frame. Zero means the default.</summary>
    [ObservableProperty] private int _txTail;

    /// <summary>FULLDUP: the line sends and receives at the same time.</summary>
    [ObservableProperty] private bool _fullDuplex;

    /// <summary>
    /// Directives in the saved PORT block that the editor does not model,
    /// carried through unchanged. A save from Setup must not drop a line the
    /// sysop typed by hand, and the parser writes these back in source order.
    /// </summary>
    public List<RawLine> PreservedLines { get; set; } = [];
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BandText))]
    private PortBand _band = PortBand.VhfUhf;
    [ObservableProperty] private bool _allowRestrictedClasses;
    [ObservableProperty] private string _allowCalls = "";
    [ObservableProperty] private string _denyCalls = "";

    [ObservableProperty] private bool _beaconEnabled;
    [ObservableProperty] private string _beaconText = "";
    [ObservableProperty] private int _beaconIntervalMinutes;
    [ObservableProperty] private string _beaconRadioGroup = "";

    /// <summary>Dire Wolf audio device for soundcard ports.</summary>
    [ObservableProperty] private string _audioDevice = "";

    /// <summary>
    /// Modem type for Dire Wolf: 1200 = AFSK1200, 9600 = FSK9600, 300 = the HF
    /// packet modem, which is the weak-signal choice.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModemSpeedText))]
    private int _modemSpeed = 1200;

    /// <summary>PTT method for Dire Wolf: empty/"none", "CM108", "GPIO", "RTS", "DTR".</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesGpioPtt))]
    [NotifyPropertyChangedFor(nameof(UsesSerialPtt))]
    private string _pttMethod = "";

    /// <summary>GPIO pin number when PTT method is GPIO.</summary>
    [ObservableProperty] private int _pttGpioPin;

    /// <summary>UDP port of an AXUDP (AX.25 over IP) link, at both ends.</summary>
    [ObservableProperty] private int _udpPort = 10093;

    /// <summary>Dire Wolf FX.25 transmit setting for a soundcard port: 0 is off.</summary>
    [ObservableProperty] private int _fx25Tx;

    /// <summary>
    /// Dire Wolf IL2P transmit setting for a soundcard port: 0 off, 1 the
    /// recommended FEC, 2 the weaker older one. IL2P suits weak signals but is
    /// not readable by plain AX.25 stations.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Il2pText))]
    private int _il2pTx;

    /// <summary>The modem choices as a sysop reads them.</summary>
    public static IReadOnlyList<string> ModemSpeedOptions { get; } =
    [
        "1200 - AFSK, VHF and UHF",
        "9600 - FSK (G3RUH)",
        "300 - HF packet, weak signal",
    ];

    /// <summary>
    /// What the live channel is doing, for the setup window: listening, busy
    /// with a station, down or faulted. Empty for a port that is not open.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVaraState))]
    private string _varaState = "";

    public bool HasVaraState => VaraState.Length > 0;

    /// <summary>True for the channel marked ACTIVE: the one outbound work prefers.</summary>
    public bool IsPreferredOutbound =>
        UsesVara && VaraRole.Equals("ACTIVE", StringComparison.OrdinalIgnoreCase);

    /// <summary>The IL2P choices, in the order the combo box shows them.</summary>
    public static IReadOnlyList<string> Il2pOptions { get; } =
    [
        "Off",
        "On - recommended FEC",
        "On - weaker, older FEC",
    ];

    /// <summary>The preset a new port starts from, as a sysop reads it.</summary>
    public const string HfPacketPreset = "HF packet - 300 baud, IL2P, HF band";

    public static IReadOnlyList<string> PresetOptions { get; } =
    [
        "Standard - 1200 baud, VHF/UHF",
        HfPacketPreset,
    ];

    public string ModemSpeedText
    {
        get => ModemSpeed switch
        {
            9600 => ModemSpeedOptions[1],
            300 => ModemSpeedOptions[2],
            _ => ModemSpeedOptions[0],
        };
        set => ModemSpeed = value.StartsWith("9600", StringComparison.Ordinal) ? 9600
            : value.StartsWith("300", StringComparison.Ordinal) ? 300
            : 1200;
    }

    public string Il2pText
    {
        get => Il2pTx switch
        {
            1 => Il2pOptions[1],
            2 => Il2pOptions[2],
            _ => Il2pOptions[0],
        };
        set => Il2pTx = value == Il2pOptions[1] ? 1 : value == Il2pOptions[2] ? 2 : 0;
    }

    /// <summary>Serial port device for RTS/DTR PTT.</summary>
    [ObservableProperty] private string _pttPort = "";

    /// <summary>
    /// Which HF modem serves this port: MERCURY, DATA2G, or any name the sysop
    /// types. The program owns the radio, so the port only names where it
    /// listens.
    /// </summary>
    [ObservableProperty] private string _varaProgram = "";

    /// <summary>The modem's data port. The control port is <see cref="TcpPort"/>.</summary>
    [ObservableProperty] private int _varaDataPort = 8311;

    /// <summary>ACTIVE makes outbound calls; STANDBY only listens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreferredOutbound))]
    private string _varaRole = "STANDBY";

    /// <summary>The modem programs this build knows by name, as a starting point.</summary>
    public static IReadOnlyList<string> VaraPrograms { get; } = ["MERCURY", "DATA2G"];

    /// <summary>One active channel places outbound calls; the others listen.</summary>
    public static IReadOnlyList<string> VaraRoles { get; } = ["ACTIVE", "STANDBY"];

    // ------------------------------------------------------ tests and warnings

    /// <summary>What the last "Test port" found.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasTestResult))]
    private string _testResult = "";

    [ObservableProperty] private bool _isTesting;

    /// <summary>What the last PTT test found.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPttTestResult))]
    private string _pttTestResult = "";

    [ObservableProperty] private bool _isTestingPtt;

    /// <summary>
    /// True while the test waits for the one answer only the sysop can give:
    /// whether the radio's TX light came on. Two buttons answer it.
    /// </summary>
    [ObservableProperty] private bool _pttAwaitingAnswer;

    /// <summary>
    /// Configuration problems for this port, from the file as it was loaded. An
    /// unsaved edit has no warning until it is applied; the Test buttons cover
    /// the rest.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasValidation))]
    private string _validation = "";

    public bool HasTestResult => TestResult.Length > 0;
    public bool HasPttTestResult => PttTestResult.Length > 0;
    public bool HasValidation => Validation.Length > 0;

    /// <summary>
    /// Keys the line once and says what happened. The Setup window and the wizard
    /// both call this one copy, so their words cannot drift apart.
    /// <para>
    /// Keying a transmitter is not a read-only test, so it is confirmed first and
    /// named for what it is: a carrier on the air, with no data on it.
    /// </para>
    /// </summary>
    public async Task TestPttAsync(Func<ConfirmRequest, Task<bool>>? confirm)
    {
        PttAwaitingAnswer = false;

        if (!PttLine.IsTestable(PttMethod))
        {
            PttTestResult = PttMethod.Length == 0
                ? "No PTT method is set. Choose RTS or DTR to key the line from here. VOX, CM108 and GPIO are driven by Dire Wolf, so they are proved by starting the port."
                : $"{PttMethod} is driven by Dire Wolf, not by this button. Start the port and watch it report itself up, or use Test port in Setup.";
            return;
        }

        if (PttPort.Trim().Length == 0)
        {
            PttTestResult = "Name the serial port that keys the transmitter first.";
            return;
        }

        if (confirm is not null)
        {
            bool key = await confirm(new ConfirmRequest
            {
                Title = "Key the transmitter?",
                Message = $"This holds {PttMethod} on {PttPort.Trim()} for one second. " +
                          "It puts a carrier on the air even though no data is sent. " +
                          "Only do it on a clear frequency or a dummy load.",
                ConfirmLabel = "Key it",
            });

            if (!key)
            {
                PttTestResult = "Cancelled. Nothing was keyed.";
                return;
            }
        }

        IsTestingPtt = true;
        PttTestResult = $"Keying {PttMethod} on {PttPort.Trim()} for one second...";

        try
        {
            await PttLine.KeyAsync(PttPort.Trim(), PttMethod, TimeSpan.FromSeconds(1));

            PttTestResult = $"Keyed {PttMethod} on {PttPort.Trim()} for one second. "
                            + "Nothing was transmitted. Did the radio's TX light come on?";
            PttAwaitingAnswer = true;
        }
        catch (Exception ex)
        {
            PttTestResult = $"Could not key the line: {ex.Message}";
        }
        finally
        {
            IsTestingPtt = false;
        }
    }

    /// <summary>The sysop saw the TX light: the line works, so the next check is audio.</summary>
    [RelayCommand]
    private void PttSeen()
    {
        PttAwaitingAnswer = false;
        PttTestResult = "Good: the line keys the transmitter. If the node still cannot be heard, "
                        + "check the audio level next, not the PTT line.";
    }

    /// <summary>
    /// The sysop did not see the light. The causes are listed in the order that
    /// usually finds it: the port, the line, the radio, the cable.
    /// </summary>
    [RelayCommand]
    private void PttNotSeen()
    {
        PttAwaitingAnswer = false;
        PttTestResult =
            "Check these in order: the serial port is the one the interface uses; "
            + "the PTT line is RTS, not DTR (or the other way round); "
            + "the radio is in the right mode and not on VOX; "
            + "the cable is in the data port, not the microphone port. Then key the line again.";
    }

    /// <summary>How this port is reached, for the editor's dropdown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UsesSerial))]
    [NotifyPropertyChangedFor(nameof(UsesTcp))]
    [NotifyPropertyChangedFor(nameof(UsesNeither))]
    [NotifyPropertyChangedFor(nameof(UsesSoundCard))]
    [NotifyPropertyChangedFor(nameof(UsesAxudp))]
    [NotifyPropertyChangedFor(nameof(UsesVara))]
    [NotifyPropertyChangedFor(nameof(IsPreferredOutbound))]
    [NotifyPropertyChangedFor(nameof(Ownership))]
    private PortKind _kind = PortKind.Serial;

    public bool UsesSerial => Kind == PortKind.Serial;
    public bool UsesTcp => Kind == PortKind.Tcp;
    public bool UsesNeither => Kind == PortKind.Internal;
    public bool UsesSoundCard => Kind == PortKind.SoundCard;
    public bool UsesAxudp => Kind == PortKind.Axudp;

    /// <summary>A point-to-point HF channel through Mercury or Data2G.</summary>
    public bool UsesVara => Kind == PortKind.VARA;

    /// <summary>
    /// Who owns the radio settings for this kind of port. A sysop needs this
    /// beside the choice: it is the difference between a field that does
    /// something here and a field that belongs to another program.
    /// </summary>
    public string Ownership => Kind switch
    {
        PortKind.Serial =>
            "QSPacket talks KISS to the TNC. The TNC owns the audio, PTT and frequency; set them there.",
        PortKind.Tcp =>
            "QSPacket talks KISS over TCP to the modem program. That program owns the audio, PTT and frequency.",
        PortKind.SoundCard =>
            "QSPacket starts Dire Wolf and writes its configuration. Dire Wolf owns the audio and PTT; " +
            "set the radio's frequency on the radio.",
        PortKind.VARA =>
            "Mercury or Data2G owns the audio, PTT and frequency. QSPacket only connects to its control " +
            "and data ports.",
        PortKind.Axudp =>
            "QSPacket owns both ends of this link. No radio, TNC or modem is involved; each end must name the other.",
        _ =>
            "QSPacket's own loopback. No radio, TNC or modem is involved; use it to test the node with no hardware.",
    };
    public bool UsesGpioPtt => PttMethod == "GPIO";
    public bool UsesSerialPtt => PttMethod is "RTS" or "DTR";

    /// <summary>
    /// The plain-English tooltips for the timing fields. The words live in
    /// Core, so Setup, the wizard and the notes banner say the same thing.
    /// </summary>
    public string TxDelayHint => PortTimings.Explain("TXDELAY");
    public string TxTailHint => PortTimings.Explain("TXTAIL");
    public string SlotTimeHint => PortTimings.Explain("SLOTTIME");
    public string PersistHint => PortTimings.Explain("PERSIST");

    public static IReadOnlyList<PortKind> Kinds { get; } = Enum.GetValues<PortKind>();
    public static IReadOnlyList<PortBand> Bands { get; } = Enum.GetValues<PortBand>();

    /// <summary>The band choices as a sysop reads them, not as the enum spells them.</summary>
    public static IReadOnlyList<string> BandOptions { get; } =
    [
        "HF",
        "VHF/UHF",
        "Not stated (treated as HF)",
        "No radio (loopback, telnet)",
    ];

    public string BandText
    {
        get => Band switch
        {
            PortBand.VhfUhf => BandOptions[1],
            PortBand.Unknown => BandOptions[2],
            PortBand.NonRadio => BandOptions[3],
            _ => BandOptions[0],
        };
        set => Band = value == BandOptions[1] ? PortBand.VhfUhf
            : value == BandOptions[2] ? PortBand.Unknown
            : value == BandOptions[3] ? PortBand.NonRadio
            : PortBand.Hf;
    }

    public static IReadOnlyList<string> PttMethods { get; } = ["", "CM108", "GPIO", "RTS", "DTR"];

    /// <summary>Dire Wolf's FX25TX values: off, size-based, or an explicit parity count.</summary>
    public static IReadOnlyList<int> Fx25Options { get; } = [0, 1, 16, 32, 64];

    /// <summary>Serial ports this machine can see, for the picker.</summary>
    public static IReadOnlyList<string> AvailableSerialPorts =>
        Core.Ports.KissSerialTransport.AvailablePorts();

    public static PortEditRow New(int portNum) => new()
    {
        PortNum = portNum,
        Id = $"Port {portNum}",
        Kind = PortKind.Serial,
        Band = PortBand.VhfUhf,
        BaudRate = 9600,
        Quality = 200,
        AudioDevice = "0.0.0.0",
        ModemSpeed = 1200,
    };

    /// <summary>
    /// A new row from a named preset. The HF packet preset is a soundcard port
    /// with the 300 baud modem, IL2P on the recommended FEC, and the band set to
    /// HF: three settings that must agree, made in one choice.
    /// </summary>
    public static PortEditRow NewWithPreset(int portNum, string preset)
    {
        var row = New(portNum);

        if (preset != HfPacketPreset) return row;

        row.Kind = PortKind.SoundCard;
        row.Id = $"HF packet {portNum}";
        row.ModemSpeed = 300;
        row.Il2pTx = 1;
        row.Band = PortBand.Hf;
        return row;
    }

    public static PortEditRow From(PortConfig config)
    {
        var kind = config.Type.Equals("VARA", StringComparison.OrdinalIgnoreCase)
            ? PortKind.VARA
            : config.Type.Equals("INTERNAL", StringComparison.OrdinalIgnoreCase)
                ? PortKind.Internal
                : config.Type.Equals("SOUNDCARD", StringComparison.OrdinalIgnoreCase)
                    ? PortKind.SoundCard
                    : PortTypes.IsUdpLink(config.Type)
                        ? PortKind.Axudp
                        : config.TcpPort is > 0 ? PortKind.Tcp : PortKind.Serial;

        return new PortEditRow
        {
            PortNum = config.PortNum,
            Id = config.Id,
            Type = config.Type,
            Protocol = config.Protocol,
            ComPort = config.ComPort,
            // An AXUDP port with no IPADDR is a config error the parser reports;
            // defaulting it to loopback in the editor would hide that.
            IpAddress = config.IpAddr.Length > 0
                ? config.IpAddr
                : PortTypes.IsUdpLink(config.Type) ? "" : "127.0.0.1",
            TcpPort = config.TcpPort ?? 0,
            UdpPort = config.UdpPort ?? 10093,
            BaudRate = config.BaudRate ?? 9600,
            Quality = config.Quality ?? 200,
            TxDelay = config.TxDelay ?? 300,
            SlotTime = config.SlotTime ?? 100,
            Persist = config.Persist ?? 63,
            MaxFrame = config.MaxFrame ?? 0,
            TxTail = config.TxTail ?? 0,
            FullDuplex = config.FullDuplex ?? false,
            PreservedLines = config.PreservedLines,
            Band = config.Band,
            AllowRestrictedClasses = config.AllowRestrictedClasses,
            AllowCalls = string.Join(",", config.AllowCallsigns),
            DenyCalls = string.Join(",", config.DenyCallsigns),
            BeaconEnabled = config.BeaconEnabled,
            BeaconText = config.BeaconText,
            BeaconIntervalMinutes = config.BeaconIntervalMinutes,
            BeaconRadioGroup = config.BeaconRadioGroup,
            Kind = kind,
            AudioDevice = config.AudioDevice.Length > 0 ? config.AudioDevice : "0.0.0.0",
            ModemSpeed = config.ModemSpeed > 0 ? config.ModemSpeed : 1200,
            PttMethod = config.PttMethod ?? "",
            PttGpioPin = config.PttGpioPin,
            PttPort = config.PttPort ?? "",
            Fx25Tx = config.Fx25Tx,
            Il2pTx = config.Il2pTx,
            VaraProgram = config.VaraProgram,
            VaraDataPort = config.VaraDataPort ?? 8311,
            VaraRole = config.VaraRole == "ACTIVE" ? "ACTIVE" : "STANDBY",
        };
    }

    public PortConfig ToConfig()
    {
        var config = new PortConfig
        {
            PortNum = PortNum,
            Id = Id,
            Protocol = Protocol,
            Quality = Quality,
            TxDelay = TxDelay,
            SlotTime = SlotTime,
            Persist = Persist,
            Band = Band,
            AllowRestrictedClasses = AllowRestrictedClasses,
            AllowCallsigns = SplitList(AllowCalls),
            DenyCallsigns = SplitList(DenyCalls),
            BeaconEnabled = BeaconEnabled,
            BeaconText = BeaconText,
            BeaconIntervalMinutes = BeaconIntervalMinutes,
            BeaconRadioGroup = BeaconRadioGroup,

            // Port settings the editor shows in Advanced, plus the raw lines it
            // does not model: without these a save would quietly drop a port's
            // MAXFRAME, TXTAIL, FULLDUP and any hand-written directive.
            MaxFrame = MaxFrame > 0 ? MaxFrame : null,
            TxTail = TxTail > 0 ? TxTail : null,
            FullDuplex = FullDuplex ? true : null,
            PreservedLines = PreservedLines,
        };

        switch (Kind)
        {
            case PortKind.Serial:
                config.Type = "ASYNC";
                config.ComPort = ComPort;
                config.BaudRate = BaudRate;
                break;

            case PortKind.Tcp:
                config.Type = "ASYNC";
                config.IpAddr = IpAddress;
                config.TcpPort = TcpPort;
                break;

            case PortKind.Axudp:
                config.Type = "AXUDP";
                config.IpAddr = IpAddress;
                config.UdpPort = UdpPort;
                break;

            case PortKind.VARA:
                // The modem owns the radio: no audio device and no PTT line here.
                config.Type = "VARA";
                config.IpAddr = IpAddress.Trim().Length > 0 ? IpAddress.Trim() : "127.0.0.1";
                config.TcpPort = TcpPort;
                config.VaraDataPort = VaraDataPort;
                config.VaraProgram = VaraProgram.Trim().ToUpperInvariant();
                config.VaraRole = VaraRole == "ACTIVE" ? "ACTIVE" : "STANDBY";
                config.Band = PortBand.Hf;
                break;

            case PortKind.SoundCard:
                config.Type = "SOUNDCARD";
                config.AudioDevice = AudioDevice;
                config.ModemSpeed = ModemSpeed;
                config.PttMethod = PttMethod;
                config.PttGpioPin = PttGpioPin;
                config.PttPort = PttPort;
                config.Fx25Tx = Fx25Tx;
                config.Il2pTx = Il2pTx;
                config.TcpPort = DireWolfProcess.DefaultKissPort;
                break;

            default:
                config.Type = "INTERNAL";
                break;
        }

        return config;
    }

    private static List<string> SplitList(string value) =>
        value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => s.ToUpperInvariant())
            .Distinct()
            .ToList();
}

/// <summary>How a port is physically reached.</summary>
public enum PortKind
{
    /// <summary>A TNC on a serial port.</summary>
    Serial,

    /// <summary>A modem on the network: Dire Wolf, QtSoundModem, and similar.</summary>
    Tcp,

    /// <summary>AX.25 over UDP to another node: an AXIP/AXUDP tunnel.</summary>
    Axudp,

    /// <summary>
    /// Dire Wolf launched as a subprocess: a soundcard modem managed by
    /// QSPacket.
    /// </summary>
    SoundCard,

    /// <summary>The internal loopback, for testing with no hardware.</summary>
    Internal,

    /// <summary>
    /// A point-to-point HF channel through an external VARA-style modem such
    /// as Mercury or Data2G. The name is upper case so the list reads VARA.
    /// </summary>
    VARA,
}
