using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The Applications window: one tab per application the node can offer, each
/// with its own switch and its own panel for the application's settings.
/// <para>
/// Applications are separate from the node's settings, so they have a window of
/// their own rather than a tab in the setup menu. A switch that is off leaves
/// the application out of the configuration entirely: it has no callsign on the
/// air and no alias at the node prompt.
/// </para>
/// </summary>
public sealed partial class ApplicationsViewModel : ObservableObject
{
    private readonly MainWindowViewModel _main;

    public ApplicationsViewModel(MainWindowViewModel main)
    {
        _main = main;

        LoadInfoPage();

        // One tab per application a node usually offers. The node's own call is
        // shown too, because that is what a station dials for the node prompt.
        foreach (var info in ApplicationEditRow.CommonApplications)
        {
            var existing = main.Config.Applications.FirstOrDefault(a =>
                a.Alias.Equals(info.Alias, StringComparison.OrdinalIgnoreCase));

            var slot = existing is null
                ? ApplicationEditRow.New(Tabs.Count + 1, NodeCall)
                : ApplicationEditRow.From(existing, NodeCall);

            if (existing is null)
            {
                slot.Alias = info.Alias;

                // The four doors operators expect answer on their own callsign;
                // everything else is reached by typing its alias at the node
                // prompt until someone gives it an SSID.
                slot.AnswerOnSsid = ApplicationEditRow.ConventionalSsid(info.Alias) is not null;
            }

            Tabs.Add(new ApplicationTabViewModel(
                this,
                info,
                slot,
                isOn: existing is not null || info.Alias == "NODE",
                isCustom: false));
        }

        // Configured applications the catalogue does not know still need a tab,
        // or a custom slot could never be examined or switched off.
        foreach (var application in main.Config.Applications.OrderBy(a => a.ApplNum))
        {
            if (Tabs.Any(t => t.Alias.Equals(application.Alias, StringComparison.OrdinalIgnoreCase)))
                continue;

            Tabs.Add(new ApplicationTabViewModel(
                this,
                new ApplicationInfo
                {
                    Alias = application.Alias,
                    Description = "A custom application configured on this node.",
                },
                ApplicationEditRow.From(application, NodeCall),
                isOn: true,
                isCustom: true));
        }

        BindSettings();

        foreach (var tab in Tabs) tab.OpenSetupSection = OpenSetupSection;

        SelectedTab = Tabs.FirstOrDefault();
    }

    /// <summary>
    /// Reads the configuration into every tab's settings panel. Done whenever
    /// the window opens or the configuration is reloaded, and immediately after
    /// an Apply, so the panels never show a value the file no longer holds.
    /// </summary>
    public void BindSettings()
    {
        foreach (var tab in Tabs) tab.BindSettings(_main.Config);
    }

    // ----------------------------------------------------------- INFO page

    private readonly InfoPageSettings _infoPage = new();

    private string _infoPageAsRead = "";

    private bool _infoPageChanged;

    /// <summary>The INFO page's text, as the tab edits it.</summary>
    public InfoPageSettings InfoPage => _infoPage;

    /// <summary>Where the INFO page is written: <c>info.txt</c> beside the configuration.</summary>
    public string InfoPagePath => Path.Combine(
        Path.GetDirectoryName(_main.ConfigPath) ?? ".", "info.txt");

    private void LoadInfoPage()
    {
        string text = "";

        try
        {
            if (File.Exists(InfoPagePath)) text = File.ReadAllText(InfoPagePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // A page that cannot be read is reported when the window opens
            // rather than silently replaced on the next save.
            SaveError = $"Could not read {InfoPagePath}: {ex.Message}";
        }

        _infoPageAsRead = text;
        _infoPage.Text = text;
        _infoPageChanged = false;
    }

    /// <summary>
    /// Writes the INFO page only when it was edited. Removing every line deletes
    /// the file, which is how a sysop says there is no page; writing an empty
    /// file would leave the INFO tab saying "no page" while a zero-byte file sat
    /// on disk claiming there was one.
    /// </summary>
    private void WriteInfoPage()
    {
        if (!_infoPageChanged) return;

        try
        {
            if (_infoPage.Text.Trim().Length == 0)
            {
                if (File.Exists(InfoPagePath)) File.Delete(InfoPagePath);
            }
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(InfoPagePath) ?? ".");
                File.WriteAllText(InfoPagePath, _infoPage.Text);
            }

            _infoPageAsRead = _infoPage.Text;
            _infoPageChanged = false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SaveError = $"Could not write {InfoPagePath}: {ex.Message}";
            OnPropertyChanged(nameof(HasSaveError));
        }
    }

    /// <summary>What went wrong on the last save, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSaveError))]
    private string _saveError = "";

    public bool HasSaveError => SaveError.Length > 0;

    /// <summary>The callsign the node answers on, read live from the configuration.</summary>
    public string NodeCall => _main.Config.NodeCall;

    public string ConfigPath => _main.ConfigPath;

    public ObservableCollection<ApplicationTabViewModel> Tabs { get; } = [];

    /// <summary>The port list the mailbox's forwarding peers pick from.</summary>
    private BbsSettings? Mailbox =>
        Tabs.FirstOrDefault(t => t.Settings is BbsSettings)?.Settings as BbsSettings;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanRemoveSelected))]
    private ApplicationTabViewModel? _selectedTab;

    /// <summary>Only a hand-added application can be taken off the list.</summary>
    public bool CanRemoveSelected => SelectedTab is { IsCustom: true };

    public string Hint =>
        "Each tab is one application. Switch it on to give it a slot; switch it off to take the slot away. " +
        "The node's own call is not a slot.";

    // --------------------------------------------------------------- switches

    /// <summary>
    /// Called when an application's switch is changed. Switching one on gives it
    /// a callsign; switching it off keeps what was typed, so turning it back on
    /// restores the same slot.
    /// </summary>
    internal void ApplicationSwitched(ApplicationTabViewModel tab, bool on)
    {
        // A command-only application is never dialled, so its callsign is free
        // to sit wherever it likes.
        if (on && tab.Slot.AnswerOnSsid) EnsureCallsign(tab);
    }

    /// <summary>
    /// Gives a switched-on application its conventional SSID, or the lowest free
    /// one when the convention is unknown or already taken. Two live
    /// applications must never share a callsign, or only one of them is answered.
    /// </summary>
    internal void EnsureCallsign(ApplicationTabViewModel tab)
    {
        if (NodeCall.Length == 0) return;

        string callsign = tab.Slot.Callsign.Trim();
        if (callsign.Length > 0 && !IsCallsignTaken(callsign, tab)) return;

        int? conventional = ApplicationEditRow.ConventionalSsid(tab.Slot.Alias);

        string baseCall = ApplicationEditRow.BaseCall(NodeCall);

        tab.Slot.Callsign = conventional is { } wanted && IsSsidFree(wanted)
            ? $"{baseCall}-{wanted}"
            : $"{baseCall}-{NextFreeSsid()}";
    }

    private bool IsCallsignTaken(string callsign, ApplicationTabViewModel except) =>
        Tabs.Any(t => !ReferenceEquals(t, except) && t.IsOn &&
                      t.Slot.Callsign.Equals(callsign, StringComparison.OrdinalIgnoreCase));

    private bool IsSsidFree(int ssid) =>
        !Tabs.Any(t => t.IsOn && SsidOf(t.Slot.Callsign) == ssid);

    private int NextFreeSsid()
    {
        for (int ssid = 1; ssid <= 15; ssid++)
            if (IsSsidFree(ssid)) return ssid;

        return Tabs.Count + 1;
    }

    private static int? SsidOf(string callsign)
    {
        int dash = callsign.LastIndexOf('-');
        return dash > 0 && int.TryParse(callsign[(dash + 1)..], out int ssid) ? ssid : null;
    }

    // ------------------------------------------------------------ custom slots

    [RelayCommand]
    private void Add()
    {
        int number = 1;
        while (Tabs.Any(t => t.Alias.Equals($"APP{number}", StringComparison.OrdinalIgnoreCase)))
            number++;

        var slot = ApplicationEditRow.New(Tabs.Count + 1, NodeCall);
        slot.Alias = $"APP{number}";
        slot.AnswerOnSsid = false;
        if (NodeCall.Length > 0) slot.Callsign = $"{NodeCall}-{NextFreeSsid()}";

        var tab = new ApplicationTabViewModel(
            this,
            new ApplicationInfo
            {
                Alias = slot.Alias,
                Description = "A hand-added application.",
            },
            slot,
            isOn: true,
            isCustom: true);

        Tabs.Add(tab);
        SelectedTab = tab;
    }

    /// <summary>Asks the window before a tab is removed. Null refuses.</summary>
    public Func<ConfirmRequest, Task<bool>>? ConfirmAsync { get; set; }

    /// <summary>What the last removal attempt had to say, or empty.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemoveStatus))]
    private string _removeStatus = "";

    public bool HasRemoveStatus => RemoveStatus.Length > 0;

    [RelayCommand]
    private async Task RemoveAsync()
    {
        if (SelectedTab is not { IsCustom: true } tab) return;

        if (ConfirmAsync is null)
        {
            RemoveStatus = $"Nothing removed: {tab.Alias} would go, and the window did not ask.";
            return;
        }

        bool agreed = await ConfirmAsync(new ConfirmRequest
        {
            Title = "Remove this application?",
            Message = $"Remove {tab.Alias}? Its settings on this tab go with it.",
            ConfirmLabel = "Remove",
        });

        if (!agreed)
        {
            RemoveStatus = "Nothing removed.";
            return;
        }

        int index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);

        SelectedTab = Tabs.Count > 0 ? Tabs[Math.Min(index, Tabs.Count - 1)] : null;
        RemoveStatus = $"{tab.Alias} removed. Press Apply to save the change.";
    }

    // ------------------------------------------------------------- saving

    /// <summary>Raised when the window should close; true when it saved.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>
    /// Set by the window, so a panel can send the sysop to the Setup tab that
    /// holds a setting it depends on (the WX locator, for instance) instead of
    /// asking them to find it.
    /// </summary>
    public Action<string>? OpenSetupSection { get; set; }

    /// <summary>
    /// Writes the switched-on applications into the configuration. The node
    /// itself is not one of them: it always answers on its own callsign.
    /// <para>
    /// A tab that is switched off writes nothing at all, including its
    /// settings: an application that has no slot on air has no settings either,
    /// and writing the panel of an application the sysop turned off would
    /// change the node behind their back.
    /// </para>
    /// </summary>
    public void Apply()
    {
        var config = _main.Config;
        config.Applications.Clear();

        int number = 0;
        foreach (var tab in Tabs)
        {
            if (!tab.IsOn || tab.IsNode) continue;

            var application = tab.Slot.ToConfig();
            application.ApplNum = ++number;
            config.Applications.Add(application);

            tab.Settings.Apply(config);
        }

        // The INFO page is a file beside the configuration rather than a
        // directive, because a page of prose in a KEY=VALUE file would need an
        // escape for every newline.
        _infoPageChanged = _infoPage.Text != _infoPageAsRead;
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        await SaveForTestAsync();
        await _main.ReloadConfigAsync();
    }

    /// <summary>
    /// Saves what the window holds without restarting the node, which is what a
    /// test wants to see when it checks the files on disk.
    /// </summary>
    public async Task SaveForTestAsync()
    {
        Apply();
        await _main.SaveConfigAsync();
        WriteInfoPage();
    }

    [RelayCommand]
    private async Task OkAsync()
    {
        await ApplyAsync();
        CloseRequested?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);
}

/// <summary>
/// One application's tab: its switch, the slot it occupies, and the panel where
/// the application's own settings belong.
/// </summary>
public sealed partial class ApplicationTabViewModel : ObservableObject
{
    private readonly ApplicationsViewModel _owner;

    /// <summary>Set while the switch is being set from code, so nothing is applied.</summary>
    private bool _settingState;

    public ApplicationTabViewModel(
        ApplicationsViewModel owner,
        ApplicationInfo info,
        ApplicationEditRow slot,
        bool isOn,
        bool isCustom,
        Action<string>? openSetupSection = null)
    {
        _owner = owner;
        OpenSetupSection = openSetupSection;
        Alias = info.Alias;
        Description = info.Description;
        Slot = slot;
        IsCustom = isCustom;
        Settings = CreateSettings(Alias);

        Settings.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(SetupLinkLabel));
            OnPropertyChanged(nameof(ShowsSetupLink));
            OnPropertyChanged(nameof(MenuNote));
        };

        Slot.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ApplicationEditRow.Callsign) or
            nameof(ApplicationEditRow.AnswerOnSsid))
            {
                SyncMode();
                OnPropertyChanged(nameof(ShowsCallsign));
            }

            Refresh();
        };

        SetOnState(isOn);
        SyncMode();
    }

    /// <summary>The slot's values. Kept while the application is switched off.</summary>
    public ApplicationEditRow Slot { get; }

    /// <summary>The catalogue alias, or whatever a custom slot is called.</summary>
    public string Alias { get; }

    public string Description { get; }

    /// <summary>True for a hand-added application rather than a catalogued one.</summary>
    public bool IsCustom { get; }

    /// <summary>Catalogued aliases are what stations expect, so they are fixed.</summary>
    public bool IsCatalogue => !IsCustom;

    /// <summary>The node itself always answers on its own callsign.</summary>
    public bool IsNode => Alias.Equals("NODE", StringComparison.OrdinalIgnoreCase);

    public bool CanToggle => !IsNode;

    /// <summary>False for the node, which is not a slot on the air.</summary>
    public bool ShowsSlot => !IsNode;

    /// <summary>The tab label; an application that is off says so.</summary>
    public string Header =>
        Slot.Alias.Length > 0
            ? $"{Slot.Alias}{(IsOn ? "" : " (off)")}"
            : $"Slot {Slot.ApplNum}{(IsOn ? "" : " (off)")}";

    public string Status
    {
        get
        {
            if (!IsOn) return "Off — this node does not offer the application.";

            if (IsNode) return $"The node itself answers on {_owner.NodeCall}.";

            if (Slot.AnswerOnSsid && Slot.Callsign.Length > 0)
                return $"Stations reach it by connecting to {Slot.Callsign.Trim().ToUpperInvariant()}.";

            return $"Reached by typing {Slot.Alias} at the node prompt.";
        }
    }

    /// <summary>Heading over the application's own settings panel.</summary>
    public string MenuTitle => IsNode
        ? "Node settings"
        : $"{Slot.Alias.ToUpperInvariant()} settings";

    /// <summary>
    /// What the settings panel shows at the top: a plain sentence about what
    /// this application is and which settings it writes. A panel with nothing to
    /// set says so rather than showing an empty box, so it is not mistaken for a
    /// fault.
    /// </summary>
    public string MenuNote => Settings switch
    {
        DxSettings => DxSettings.Scope,
        RmsSettings => RmsSettings.Scope,
        LivePageSettings live => live.Note,
                    BbsSettings when !IsNode =>
                "The mailbox keeps its messages in bbs-messages.json beside the configuration. " +
                "The peers below are the node's forwarding list, the same one FWDADD, FWDDROP " +
                "and FWDALL edit at the node prompt.",
            BbsSettings =>
                "The forwarding peers listed here belong to the node's mailbox, and are edited " +
                "on the BBS tab.",
        PropagationSettings => "Space weather comes from NOAA SWPC, which needs no key. " +
                               "PROP shows the Kp index, the 24-hour maximum and the three-day forecast.",
        _ when IsNode =>
            "The node's own settings are not an application slot. They live in Setup; " +
            "its commands are on the node prompt.",
        _ => $"Settings for {Slot.Alias.ToUpperInvariant()}.",
    };

    /// <summary>
    /// The settings this application edits. One object per tab, created with the
    /// tab and kept while it is switched off, so turning an application off and
    /// on again does not lose what was typed.
    /// </summary>
    public ApplicationSettings Settings { get; }

    /// <summary>True while the application is on; a switched-off tab's panel is dimmed.</summary>
    public bool IsEditable => IsOn || IsNode;

    /// <summary>The lamp beside the tab name: green when on, quiet when off.</summary>
    public string LampBrush => IsOn ? "UpBrush" : "MutedBrush";

    /// <summary>A switched-off panel is dimmed, not hidden: its tabs stay in place.</summary>
    public double ContentOpacity => IsEditable ? 1.0 : 0.55;

    /// <summary>
    /// The sentence under "Reached on", built from the same call sign and alias
    /// the node answers on. Empty when the application is off or has no slot.
    /// </summary>
    public string ReachPreview
    {
        get
        {
            if (!IsOn || IsNode) return "";

            string alias = Slot.Alias.Trim().ToUpperInvariant();

            if (Slot.AnswerOnSsid && Slot.Callsign.Length > 0)
            {
                string call = Slot.Callsign.Trim().ToUpperInvariant();
                return alias.Length > 0
                    ? $"Stations connect to {call} or type {alias}."
                    : $"Stations connect to {call}.";
            }

            return alias.Length > 0 ? $"Stations type {alias} at the node prompt." : "";
        }
    }

    /// <summary>
    /// True when this application has a callsign on the air. A command-only
    /// application has none, so its panel must not show one: an SSID nothing
    /// answers on is worse than a blank, because a sysop will try to dial it.
    /// </summary>
    public bool ShowsCallsign => !IsNode && Slot.AnswerOnSsid;

    /// <summary>Set by the window, so WX can send the sysop to the locator.</summary>
    public Action<string>? OpenSetupSection { get; set; }

    /// <summary>Opens Setup on the tab that holds a setting this panel depends on.</summary>
    [RelayCommand]
    private void OpenSetup() => OpenSetupSection?.Invoke(SetupSection);

    /// <summary>Which Setup tab holds the setting this panel depends on.</summary>
    private string SetupSection => Slot.Alias.ToUpperInvariant() switch
    {
        "WX" => "identity",
        _ => "network",
    };

    /// <summary>Label for the button that sends the sysop to Setup, when it applies.</summary>
    public string? SetupLinkLabel => Settings switch
    {
        WeatherSettings { HasLocator: false } => "Set the locator in Setup → Identity",
        _ => null,
    };

    public bool ShowsSetupLink => SetupLinkLabel is not null;

    /// <summary>Reads the current configuration into this tab's settings.</summary>
    public void BindSettings(QspacketConfig config)
    {
        Settings.Bind(config);
        OnPropertyChanged(nameof(Summary));
    }

    /// <summary>The tab header's detail: this tab's settings as they stand.</summary>
    public string Summary => Settings.Summary;

    /// <summary>
    /// How the application is reached: never dialled, only typed at the node
    /// prompt, or one of the SSIDs stations know how to dial.
    /// </summary>
    public const string CommandOnly = "Command only";

    /// <summary>
    /// The choices for how stations reach this application. "Command only" comes
    /// first because it is the safe answer: nothing is offered on the air until
    /// somebody gives the application an SSID.
    /// </summary>
    public IReadOnlyList<string> Modes { get; } =
        new[] { CommandOnly }
            .Concat(Enumerable.Range(0, 16).Select(n => $"-{n}"))
            .ToList();

    /// <summary>The chosen way in: "Command only", or the suffix it answers on.</summary>
    [ObservableProperty] private string _selectedMode = CommandOnly;

    /// <summary>Set while the choice is being read back from the slot.</summary>
    private bool _settingMode;

    partial void OnSelectedModeChanged(string value)
    {
        if (_settingMode) return;

        if (value == CommandOnly)
        {
            Slot.AnswerOnSsid = false;
            return;
        }

        if (_owner.NodeCall.Length == 0) return;

        Slot.AnswerOnSsid = true;

        // The base call plus the chosen suffix: an application is GB7TST-4 even
        // when the node itself answers on GB7TST-7.
        Slot.Callsign = ApplicationEditRow.BaseCall(_owner.NodeCall) + value;

        // Picking a suffix already in use by a live application moves this one
        // to a free one, which the combo then shows.
        if (IsOn) _owner.EnsureCallsign(this);
    }

    /// <summary>Reads the choice back out of the slot, e.g. -10 from GB7TST-10.</summary>
    private void SyncMode()
    {
        string mode = CommandOnly;

        if (Slot.AnswerOnSsid)
        {
            int dash = Slot.Callsign.LastIndexOf('-');

            if (dash > 0 && int.TryParse(Slot.Callsign[(dash + 1)..], out int number) &&
                number is >= 0 and <= 15)
            {
                mode = $"-{number}";
            }
        }

        _settingMode = true;
        try
        {
            SelectedMode = mode;
        }
        finally
        {
            _settingMode = false;
        }
    }

    [ObservableProperty] private bool _isOn;

    /// <summary>Sets the switch from code without applying it.</summary>
    public void SetOnState(bool on)
    {
        _settingState = true;
        try
        {
            IsOn = on;
        }
        finally
        {
            _settingState = false;
        }

        Refresh();
    }

    partial void OnIsOnChanged(bool value)
    {
        if (_settingState) return;

        // The node cannot be switched off. The switch is disabled in the window,
        // but it must not be able to say otherwise.
        if (IsNode)
        {
            SetOnState(true);
            return;
        }

        _owner.ApplicationSwitched(this, value);
        Refresh();
    }

    private void Refresh()
    {
        OnPropertyChanged(nameof(Header));
        OnPropertyChanged(nameof(Status));
        OnPropertyChanged(nameof(MenuTitle));
        OnPropertyChanged(nameof(MenuNote));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(IsEditable));
        OnPropertyChanged(nameof(LampBrush));
        OnPropertyChanged(nameof(ContentOpacity));
        OnPropertyChanged(nameof(ReachPreview));
        OnPropertyChanged(nameof(ShowsCallsign));
        OnPropertyChanged(nameof(SetupLinkLabel));
        OnPropertyChanged(nameof(ShowsSetupLink));
    }

    /// <summary>
    /// The settings panel for an alias. An alias with its own service gets a
    /// real editor; a page answered from the node's live state says that it has
    /// nothing to set, which is a true answer and not a placeholder.
    /// </summary>
    private static ApplicationSettings CreateSettings(string alias) =>
        alias.ToUpperInvariant() switch
        {
            "NODE" => new LivePageSettings(
                "The node prompt has no settings of its own; PORTS, NODES, MHEARD and the rest are " +
                "commands. The node's identity, timeout, sysop password and connect text are in Setup."),

            "INFO" => new InfoPageSettings(),
            "BBS" or "NETLOG" => new BbsSettings(),
            "DX" => new DxSettings(),
            "RMS" => new RmsSettings(),
            "WX" => new WeatherSettings(),
            "PROP" => new PropagationSettings(),

            "HELP" => new LivePageSettings(
                "The command list, built from what this node actually answers. Nothing to set. Each " +
                "application's own HELP is reached by typing H inside it."),

            "WHO" => new LivePageSettings(
                "Who is connected right now, from the node's session list. Nothing to set. The same " +
                "list is on the node's Users tab and behind the USERS command."),

            "HEARD" => new LivePageSettings(
                "Stations recently heard, from the port layer's own record. Nothing to set. " +
                "MHEARD at the node prompt shows the same thing."),

            "SYSOP" => new LivePageSettings(
                "A station's view of the node: uptime, ports, and where to leave mail for the sysop. " +
                "Nothing to set. Sysop commands still need PASSWORD at the node prompt."),

            "TALK" => new LivePageSettings(
                "One-to-one chat between two stations. Nothing to set; a station picks who to talk " +
                "to with TALK <callsign>."),

            _ => new LivePageSettings(
                $"Nothing to set for {alias}. If a service starts running behind this alias, " +
                "its settings belong here."),
        };
}

/// <summary>
/// A common application, offered as its own tab. Reference material for the
/// alias and the SSID stations expect.
/// </summary>
public sealed class ApplicationInfo
{
    public required string Alias { get; init; }

    public required string Description { get; init; }
}

/// <summary>One application's callsign, alias and answer mode.</summary>
public sealed partial class ApplicationEditRow : ObservableObject
{
    [ObservableProperty] private int _applNum;
    [ObservableProperty] private string _callsign = "";
    [ObservableProperty] private string _alias = "";

    /// <summary>
    /// True when stations may reach the application by dialling its callsign.
    /// False keeps it to the node prompt, reachable by typing its alias.
    /// </summary>
    [ObservableProperty] private bool _answerOnSsid = true;

    /// <summary>
    /// True when the application gets a button on the main screen's app bar.
    /// Independent of whether it answers on air: a sysop may offer an
    /// application without wanting it in their own shortcut row.
    /// </summary>
    [ObservableProperty] private bool _showsOnMainScreen = true;

    /// <summary>The node call this row builds its suggested callsign from.</summary>
    private string _nodeCall = "";

    /// <summary>The node call without its SSID: GB7TST from GB7TST-7.</summary>
    private string _baseCall = "";

    /// <summary>The callsign filled in for the sysop, while it is still untouched.</summary>
    private string _suggestedCall = "";

    // The parts of BPQ's long APPLICATION form that this window does not edit.
    // They are carried through a save untouched: this window changes who may
    // dial the application, not what the line means in the file.
    private bool _usesBpqForm;
    private string _expansion = "";
    private string _advertisedAlias = "";
    private string _extra = "";
    private string _comment = "";

    public static ApplicationEditRow New(int applNum, string nodeCall)
    {
        var row = new ApplicationEditRow
        {
            ApplNum = applNum,
            Alias = applNum == 1 ? "BBS" : $"APP{applNum}",
        };

        row._nodeCall = nodeCall;
        row._baseCall = BaseCall(nodeCall);
        row.SetSuggestedCall(ConventionalSsid(row.Alias) ?? applNum);
        return row;
    }

    public static ApplicationEditRow From(ApplicationConfig config, string nodeCall = "")
    {
        var row = new ApplicationEditRow
        {
            ApplNum = config.ApplNum,
            // A command-only slot has no address, and any base call other than
            // the node's own is stale: the sysop never chose it.
            Callsign = config.AnswersOnSsid
                ? AlignToNodeBase(CorrectedCallsign(config.Callsign, nodeCall), nodeCall)
                : "",
            Alias = config.Alias,
            AnswerOnSsid = config.AnswersOnSsid,
            ShowsOnMainScreen = config.ShowsOnMainScreen,
            _usesBpqForm = config.UsesBpqForm,
            _expansion = config.Expansion,
            _advertisedAlias = config.AdvertisedAlias,
            _extra = config.Extra,
            _comment = config.Comment,
        };

        row._nodeCall = nodeCall;
        row._baseCall = BaseCall(nodeCall);
        return row;
    }

    /// <summary>
    /// The node's call without its SSID: GB7TST from GB7TST-7. An application's
    /// callsign is the base call plus one suffix, so building it from a node call
    /// that already carries one would give GB7TST-7-4, which is not a callsign
    /// and cannot be dialled.
    /// </summary>
    public static string BaseCall(string call)
    {
        string trimmed = (call ?? "").Trim().ToUpperInvariant();
        int dash = trimmed.LastIndexOf('-');

        return dash > 0 && int.TryParse(trimmed[(dash + 1)..], out _)
            ? trimmed[..dash]
            : trimmed;
    }

    /// <summary>
    /// Puts right a callsign left double-suffixed by an earlier version, which
    /// appended an application's suffix to a node call that already had one.
    /// Only a callsign built exactly that way is touched.
    /// </summary>
    public static string CorrectedCallsign(string callsign, string nodeCall)
    {
        string baseCall = BaseCall(nodeCall);
        string call = (callsign ?? "").Trim();

        if (baseCall.Length == 0 || nodeCall.Length <= baseCall.Length) return call;

        return call.StartsWith(nodeCall.Trim() + "-", StringComparison.OrdinalIgnoreCase)
            ? baseCall + call[nodeCall.Trim().Length..]
            : call;
    }

    /// <summary>
    /// Puts a callsign under the node's own base call, keeping its SSID: GB7TST-1
    /// on a node called W4RSW-7 becomes W4RSW-1. An application is answered on
    /// the node's callsigns, so a base left over from an earlier configuration
    /// is an address the node no longer holds.
    /// </summary>
    public static string AlignToNodeBase(string callsign, string nodeCall)
    {
        string baseCall = BaseCall(nodeCall);
        string call = (callsign ?? "").Trim().ToUpperInvariant();

        if (baseCall.Length == 0 || call.Length == 0) return call;

        int dash = call.LastIndexOf('-');
        return dash > 0 && int.TryParse(call[(dash + 1)..], out _)
            ? baseCall + call[dash..]
            : baseCall;
    }

    public ApplicationConfig ToConfig() => new()
    {
        ApplNum = ApplNum,

        // Only a slot a station can dial carries a callsign; a command-only one
        // is reached by typing its alias and has no address to write down.
        Callsign = AnswerOnSsid ? Callsign.Trim().ToUpperInvariant() : "",
        Alias = Alias.Trim().ToUpperInvariant(),
        AnswersOnSsid = AnswerOnSsid,
        ShowsOnMainScreen = ShowsOnMainScreen,
        UsesBpqForm = _usesBpqForm,
        Expansion = _expansion,
        AdvertisedAlias = _advertisedAlias,
        Extra = _extra,
        Comment = _comment,
    };

    /// <summary>
    /// The SSID a well-known alias answers on, in the arrangement packet
    /// operators expect: BBS -1, CHAT -4, NODE -7, RMS -10.
    /// </summary>
    public static int? ConventionalSsid(string alias) => alias.Trim().ToUpperInvariant() switch
    {
        "BBS" => 1,
        "CHAT" => 4,
        "NODE" => 7,
        "RMS" => 10,
        _ => null,
    };

    private void SetSuggestedCall(int ssid)
    {
        if (_baseCall.Length == 0) return;

        _suggestedCall = $"{_baseCall}-{ssid}";
        Callsign = _suggestedCall;
    }

    /// <summary>
    /// Typing a well-known alias moves the callsign to its conventional SSID,
    /// as long as the sysop has not put a callsign of their own there.
    /// </summary>
    partial void OnAliasChanged(string value)
    {
        if (_nodeCall.Length == 0) return;
        if (Callsign.Length > 0 &&
            !string.Equals(Callsign, _suggestedCall, StringComparison.OrdinalIgnoreCase)) return;
        if (ConventionalSsid(value) is not int ssid) return;

        SetSuggestedCall(ssid);
    }

    /// <summary>
    /// The applications a node usually offers, with the SSIDs stations expect.
    /// Shown as one tab each.
    /// </summary>
    public static IReadOnlyList<ApplicationInfo> CommonApplications { get; } =
    [
        new ApplicationInfo { Alias = "NODE", Description = "The node command interface itself; this is the node's own callsign, conventionally -7." },
        new ApplicationInfo { Alias = "BBS", Description = "A mailbox: store-and-forward messages for stations. Conventionally -1." },
        new ApplicationInfo { Alias = "CHAT", Description = "A multi-station chat room. Conventionally -4." },
        new ApplicationInfo { Alias = "RMS", Description = "A Winlink RMS gateway: internet mail for radio users. Conventionally -10." },
        new ApplicationInfo { Alias = "DX", Description = "A DX cluster feed of spots and band activity." },
        new ApplicationInfo { Alias = "INFO", Description = "A text information page stations can read." },
        new ApplicationInfo { Alias = "HELP", Description = "Command help and usage notes." },
        new ApplicationInfo { Alias = "WHO", Description = "Who is connected to the node right now." },
        new ApplicationInfo { Alias = "HEARD", Description = "Stations recently heard on each port." },
        new ApplicationInfo { Alias = "NETLOG", Description = "The mailbox's bulletins, read without the mail commands." },
        new ApplicationInfo { Alias = "SYSOP", Description = "A status page for the station, and where to leave mail for the sysop." },
        new ApplicationInfo { Alias = "WX", Description = "Weather reports and forecasts." },
        new ApplicationInfo { Alias = "PROP", Description = "HF propagation conditions from NOAA space weather." },
        new ApplicationInfo { Alias = "TALK", Description = "One-to-one chat between two stations." },
    ];
}
