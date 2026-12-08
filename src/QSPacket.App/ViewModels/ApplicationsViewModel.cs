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
        NodeCall = main.Config.NodeCall;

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

        SelectedTab = Tabs.FirstOrDefault();
    }

    /// <summary>The callsign the node answers on, used to build application callsigns.</summary>
    public string NodeCall { get; }

    public string ConfigPath => _main.ConfigPath;

    public ObservableCollection<ApplicationTabViewModel> Tabs { get; } = [];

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

    [RelayCommand]
    private void Remove()
    {
        if (SelectedTab is not { IsCustom: true } tab) return;

        int index = Tabs.IndexOf(tab);
        Tabs.Remove(tab);

        SelectedTab = Tabs.Count > 0 ? Tabs[Math.Min(index, Tabs.Count - 1)] : null;
    }

    // ------------------------------------------------------------- saving

    /// <summary>Raised when the window should close; true when it saved.</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>
    /// Writes the switched-on applications into the configuration. The node
    /// itself is not one of them: it always answers on its own callsign.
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
        }
    }

    [RelayCommand]
    private async Task ApplyAsync()
    {
        Apply();
        await _main.SaveConfigAsync();
        await _main.ReloadConfigAsync();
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
        bool isCustom)
    {
        _owner = owner;
        Alias = info.Alias;
        Description = info.Description;
        Slot = slot;
        IsCustom = isCustom;

        Slot.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(ApplicationEditRow.Callsign) or nameof(ApplicationEditRow.AnswerOnSsid))
                SyncMode();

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
    /// What belongs in the settings panel. Said plainly rather than shown as an
    /// empty box, so a panel that has nothing is not mistaken for a fault.
    /// </summary>
    public string MenuNote
    {
        get
        {
            if (IsNode)
                return "The node's own settings are not an application slot. They live in Setup; " +
                       "its commands are on the node prompt.";

            if (Slot.Alias.Equals("BBS", StringComparison.OrdinalIgnoreCase))
                return "The mailbox keeps its messages in bbs-messages.json beside the configuration. " +
                       "Forwarding peers are managed from the node with FWDADD, FWDDROP and FWDALL.";

            if (Slot.Alias.Equals("WX", StringComparison.OrdinalIgnoreCase))
                return "Weather comes from Open-Meteo, which needs no key. It uses the locator in " +
                       "Setup → Identity; a station may name another square with WX <grid>.";

            if (Slot.Alias.Equals("PROP", StringComparison.OrdinalIgnoreCase))
                return "Space weather comes from NOAA SWPC, which needs no key. PROP shows the Kp index, " +
                       "the 24-hour maximum and the three-day forecast.";

            if (Slot.Alias.Equals("NETLOG", StringComparison.OrdinalIgnoreCase))
                return "Reads the bulletins held in the mailbox, so the BBS has to be switched on " +
                       "to have any. A station lists them with L and reads one with R <number>.";

            if (Slot.Alias.Equals("SYSOP", StringComparison.OrdinalIgnoreCase))
                return "A station's view of the node: uptime, ports and how to leave mail for the sysop. " +
                       "Sysop commands still need PASSWORD at the node prompt.";

            if (Slot.Alias.Equals("DX", StringComparison.OrdinalIgnoreCase))
                return "The cluster feed uses the host in Setup → Network → DX cluster. Spots are kept in " +
                       "memory, and a station filters them with F <band>.";

            if (Slot.Alias.Equals("RMS", StringComparison.OrdinalIgnoreCase))
                return "Packet (peer-to-peer) B2F works now: Winlink Express, Pat and Paclink can dial this " +
                       "callsign and exchange mail with the node, attachments included. Reaching the Winlink " +
                       "CMS needs the gateway account's Winlink password (CMSPASSWORD), a poll interval " +
                       "(CMSPOLL), and Winlink's authorisation for the call; until then internet mail is " +
                       "held here. The API access key is a different thing and signs nothing in.";

            return $"Nothing to set for {Slot.Alias.ToUpperInvariant()} yet. When a service runs behind " +
                   "this alias, its own settings belong here.";
        }
    }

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
    }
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

    /// <summary>The node call this row builds its suggested callsign from.</summary>
    private string _nodeCall = "";

    /// <summary>The node call without its SSID: GB7TST from GB7TST-7.</summary>
    private string _baseCall = "";

    /// <summary>The callsign filled in for the sysop, while it is still untouched.</summary>
    private string _suggestedCall = "";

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
            Callsign = CorrectedCallsign(config.Callsign, nodeCall),
            Alias = config.Alias,
            AnswerOnSsid = config.AnswersOnSsid,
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

    public ApplicationConfig ToConfig() => new()
    {
        ApplNum = ApplNum,
        Callsign = Callsign.Trim().ToUpperInvariant(),
        Alias = Alias.Trim().ToUpperInvariant(),
        AnswersOnSsid = AnswerOnSsid,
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
