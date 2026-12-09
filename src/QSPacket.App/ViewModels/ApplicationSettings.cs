using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using QSPacket.Core.Config;

namespace QSPacket.App.ViewModels;

/// <summary>
/// The settings behind one application, edited in that application's own tab.
/// <para>
/// Each application has a different question to answer, so each has its own
/// class. What they share is the contract: <see cref="Bind"/> reads the current
/// configuration into the editor and <see cref="Apply"/> writes it back, and a
/// property the application does not use is left alone rather than cleared.
/// </para>
/// <para>
/// The settings here are the ones the sysop would otherwise have to find in a
/// configuration file. Where a value belongs to a service rather than an alias
/// (the BBS mailbox, the DX cluster feed) it is still edited in the tab of the
/// application that needs it, because that is where a sysop looks for it; the
/// DX tab says which service it is writing so there is no illusion of a
/// per-alias copy.
/// </para>
/// </summary>
public abstract class ApplicationSettings : ObservableObject
{
    /// <summary>Reads the current configuration into this editor.</summary>
    public abstract void Bind(QspacketConfig config);

    /// <summary>Writes the editor's values back into the configuration.</summary>
    public abstract void Apply(QspacketConfig config);

    /// <summary>
    /// A one-line answer for the tab header: what this application will do with
    /// the settings as they stand. Empty when there is nothing to say.
    /// </summary>
    public virtual string Summary => "";
}

/// <summary>The INFO page: free text a station reads.</summary>
public sealed partial class InfoPageSettings : ApplicationSettings
{
    /// <summary>
    /// Lines of the page, held as one string. The page is prose, so it is kept
    /// as it was typed rather than as a list that would need re-joining.
    /// </summary>
    [ObservableProperty] private string _text = "";

    public int LineCount =>
        Text.Split('\n').Count(line => line.Trim().Length > 0);

    partial void OnTextChanged(string value) => OnPropertyChanged(nameof(LineCount));

    public override string Summary =>
        LineCount == 0 ? "No page written" : $"{LineCount} line{(LineCount == 1 ? "" : "s")}";

    public override void Bind(QspacketConfig config) { }

    public override void Apply(QspacketConfig config) { }
}

/// <summary>
/// The mailbox. Its settings are the node's BBS settings, not a copy per alias:
/// there is one mailbox, and the tab says so.
/// </summary>
public sealed partial class BbsSettings : ApplicationSettings
{
    /// <summary>Forwarding peers, the list FWDADD/FWDDROP would edit.</summary>
    public ObservableCollection<ForwardPeerRow> Peers { get; } = [];

    [ObservableProperty] private string _newPeerCall = "";

    [ObservableProperty] private bool _newPeerPersonal;

    [ObservableProperty] private int _newPeerPort;

    /// <summary>
    /// Minutes between automatic forwarding runs, as typed. Empty or 0 means
    /// the node forwards only when a sysop types FWD.
    /// </summary>
    [ObservableProperty] private string _forwardInterval = "0";

    /// <summary>Ports a peer can be pinned to, 0 meaning whichever is best.</summary>
    public ObservableCollection<PortChoice> Ports { get; } = [];

    [ObservableProperty] private PortChoice? _selectedNewPeerPort;

    /// <summary>Set while choosing a port for a new peer, so nothing is applied.</summary>
    private bool _choosingPort;

    partial void OnSelectedNewPeerPortChanged(PortChoice? value)
    {
        if (!_choosingPort && value is not null) NewPeerPort = value.PortNum;
    }

    public override string Summary
    {
        get
        {
            // The mailbox's job is to move mail, so the tab says both halves:
            // who it forwards to, and whether it does so on its own.
            string schedule = int.TryParse(ForwardInterval.Trim(), out int minutes) && minutes > 0
                ? $"every {minutes} min"
                : "manual only";

            return Peers.Count == 0
                ? $"No forwarding peers; {schedule}"
                : $"{Peers.Count} forwarding peer{(Peers.Count == 1 ? "" : "s")}; {schedule}";
        }
    }

    public override void Bind(QspacketConfig config)
    {
        Peers.Clear();
        foreach (var peer in config.ForwardPeers)
            Peers.Add(new ForwardPeerRow { Callsign = peer.Callsign, ForwardPersonal = peer.ForwardPersonalMail, PortNum = peer.PortNum });

        ForwardInterval = config.ForwardIntervalMinutes > 0
            ? config.ForwardIntervalMinutes.ToString()
            : "0";

        BuildPortChoices(config);
    }

    public override void Apply(QspacketConfig config)
    {
        // An interval out of range is refused rather than written as junk, the
        // same way the CMS poll interval is.
        config.ForwardIntervalMinutes =
            int.TryParse(ForwardInterval.Trim(), out int interval) && interval is >= 0 and <= 1440
                ? interval
                : 0;

        config.ForwardPeers.Clear();

        foreach (var row in Peers)
        {
            string call = row.Callsign.Trim().ToUpperInvariant();
            if (call.Length == 0) continue;

            // Two rows naming the same peer would forward twice and make
            // FWDDROP ambiguous, so only the first is kept.
            if (config.ForwardPeers.Any(p => p.Callsign.Equals(call, StringComparison.OrdinalIgnoreCase)))
                continue;

            config.ForwardPeers.Add(new ForwardPeerConfig
            {
                Callsign = call,
                ForwardPersonalMail = row.ForwardPersonal,
                PortNum = row.PortNum,
            });
        }
    }

    /// <summary>
    /// Adds the peer typed in the new-peer row. A duplicate is refused rather
    /// than silently added twice, since two rows naming one peer would forward
    /// twice and make FWDDROP ambiguous.
    /// </summary>
    [RelayCommand]
    public void AddPeer()
    {
        string call = NewPeerCall.Trim().ToUpperInvariant();
        if (call.Length == 0) return;

        if (!Peers.Any(p => p.Callsign.Equals(call, StringComparison.OrdinalIgnoreCase)))
        {
            Peers.Add(new ForwardPeerRow
            {
                Callsign = call,
                ForwardPersonal = NewPeerPersonal,
                PortNum = NewPeerPort,
            });
        }

        NewPeerCall = "";
        NewPeerPersonal = false;
        NewPeerPort = 0;
    }

    /// <summary>Removes the peer whose row's button was clicked.</summary>
    [RelayCommand]
    public void RemovePeer(ForwardPeerRow? row)
    {
        if (row is not null) Peers.Remove(row);
    }

    /// <summary>Rebuilds the port list after the node's ports change.</summary>
    public void BuildPortChoices(QspacketConfig config)
    {
        Ports.Clear();
        Ports.Add(new PortChoice { PortNum = 0, Label = "Any port (best NET/ROM route)" });

        foreach (var port in config.Ports.OrderBy(p => p.PortNum))
            Ports.Add(new PortChoice { PortNum = port.PortNum, Label = $"{port.PortNum} — {port.Id}" });

        _choosingPort = true;
        try
        {
            SelectedNewPeerPort = Ports.FirstOrDefault(p => p.PortNum == NewPeerPort) ?? Ports[0];
        }
        finally
        {
            _choosingPort = false;
        }
    }
}

/// <summary>One forwarding peer in the mailbox's list.</summary>
public sealed partial class ForwardPeerRow : ObservableObject
{
    [ObservableProperty] private string _callsign = "";
    [ObservableProperty] private bool _forwardPersonal;
    [ObservableProperty] private int _portNum;
}

/// <summary>
/// The DX cluster feed. These are the node's DXCLUSTER settings; the tab edits
/// them because a sysop looking for "why does DX show nothing" goes to DX.
/// </summary>
public sealed partial class DxSettings : ApplicationSettings
{
    [ObservableProperty] private bool _enabled;

    [ObservableProperty] private string _host = "";

    /// <summary>Held as text so a half-typed number is not silently replaced.</summary>
    [ObservableProperty] private string _port = "";

    /// <summary>The feed is the node's, and the tab says so rather than implying a copy.</summary>
    public const string Scope =
        "This is the node's DX cluster feed (DXCLUSTER, DXCLUSTERHOST, DXCLUSTERPORT). " +
        "Turning it off here turns it off for the node.";

    public override string Summary => !Enabled
        ? "Feed is off"
        : Port.Length == 0 ? $"{Host} (no port)" : $"{Host} port {Port}";

    public override void Bind(QspacketConfig config)
    {
        Enabled = config.DxClusterEnabled;
        Host = config.DxClusterHost;
        Port = config.DxClusterPort.ToString();
    }

    public override void Apply(QspacketConfig config)
    {
        config.DxClusterEnabled = Enabled;
        config.DxClusterHost = Host.Trim();

        if (int.TryParse(Port.Trim(), out int port) && port is > 0 and <= 65535)
            config.DxClusterPort = port;
    }
}

/// <summary>
/// The Winlink RMS gateway. The gateway is the node's, so the tab edits the
/// node's WINLINKRMS settings and says so.
/// </summary>
public sealed partial class RmsSettings : ApplicationSettings
{
    [ObservableProperty] private bool _enabled;

    [ObservableProperty] private string _cmsPassword = "";

    [ObservableProperty] private string _cmsHost = "";

    [ObservableProperty] private string _cmsPort = "";

    /// <summary>Minutes between polls; 0 means the gateway holds mail rather than collecting it.</summary>
    [ObservableProperty] private string _cmsPollMinutes = "0";

    [ObservableProperty] private string _telnetPort = "";

    [ObservableProperty] private string _telnetBind = "";

    [ObservableProperty] private string _telnetPassword = "";

    public const string Scope =
        "These are the node's gateway settings (WINLINKRMS, CMSPASSWORD, CMSHOST, CMSPORT, CMSPOLL, " +
        "RMSTELNET*). They apply to the gateway, whichever alias reaches it.";

    public override string Summary
    {
        get
        {
            if (!Enabled) return "Gateway is off";

            bool polling = int.TryParse(CmsPollMinutes.Trim(), out int minutes) && minutes > 0;

            if (CmsPassword.Length == 0) return "Gateway on; no CMS password, so mail is held here";
            if (!polling) return "Gateway on; polling off, so mail is held here";

            return $"Gateway on; polling every {CmsPollMinutes} min";
        }
    }

    public override void Bind(QspacketConfig config)
    {
        Enabled = config.WinlinkRmsEnabled;
        CmsPassword = config.CmsPassword;
        CmsHost = config.CmsHost;
        CmsPort = config.CmsPort.ToString();
        CmsPollMinutes = config.CmsPollMinutes.ToString();
        TelnetPort = config.RmsTelnetPort > 0 ? config.RmsTelnetPort.ToString() : "";
        TelnetBind = config.RmsTelnetBind;
        TelnetPassword = config.RmsTelnetPassword;
    }

    public override void Apply(QspacketConfig config)
    {
        config.WinlinkRmsEnabled = Enabled;
        config.CmsPassword = CmsPassword;

        config.CmsHost = CmsHost.Trim().Length > 0 ? CmsHost.Trim() : "cms.winlink.org";
        config.CmsPort =
            int.TryParse(CmsPort.Trim(), out int cmsPort) && cmsPort is > 0 and <= 65535
                ? cmsPort
                : 8772;
        config.CmsPollMinutes =
            int.TryParse(CmsPollMinutes.Trim(), out int poll) && poll is >= 0 and <= 1440
                ? poll
                : 0;

        config.RmsTelnetPort =
            int.TryParse(TelnetPort.Trim(), out int telnetPort) && telnetPort is >= 0 and <= 65535
                ? telnetPort
                : 0;
        config.RmsTelnetBind =
            TelnetBind.Trim().Length > 0 ? TelnetBind.Trim() : "127.0.0.1";
        config.RmsTelnetPassword = TelnetPassword.Trim();
    }
}

/// <summary>
/// The weather page. It reads the node's locator, so the tab shows that locator
/// and links to the one setting it depends on rather than copying it.
/// </summary>
public sealed partial class WeatherSettings : ApplicationSettings
{
    [ObservableProperty] private string _locator = "";

    public bool HasLocator => Locator.Trim().Length > 0;

    public string Note => HasLocator
        ? $"Weather is for {Locator.Trim().ToUpperInvariant()}, from the locator in Setup → Identity."
        : "There is no locator in Setup → Identity, so WX cannot say where it is for. A station can " +
          "still name a square with WX <grid>.";

    partial void OnLocatorChanged(string value)
    {
        OnPropertyChanged(nameof(HasLocator));
        OnPropertyChanged(nameof(Note));
    }

    public override string Summary => HasLocator ? $"For {Locator.Trim().ToUpperInvariant()}" : "No locator set";

    public override void Bind(QspacketConfig config) => Locator = config.Locator;

    public override void Apply(QspacketConfig config) { }
}

/// <summary>
/// The propagation page. It reads NOAA, which needs no key and has nothing to
/// set; the panel says that rather than offering an empty box.
/// </summary>
public sealed class PropagationSettings : ApplicationSettings
{
    public override string Summary => "Needs nothing";

    public override void Bind(QspacketConfig config) { }

    public override void Apply(QspacketConfig config) { }
}

/// <summary>
/// Pages answered from the node's live state: who is connected, what has been
/// heard, the bulletins, the node's own help and status. There is nothing to
/// configure, and saying so is more useful than a blank panel.
/// </summary>
public sealed class LivePageSettings(string note) : ApplicationSettings
{
    public string Note { get; } = note;

    public override string Summary => "Nothing to set";

    public override void Bind(QspacketConfig config) { }

    public override void Apply(QspacketConfig config) { }
}

/// <summary>One entry in a port list.</summary>
public sealed class PortChoice
{
    public required int PortNum { get; init; }

    public required string Label { get; init; }
}
