using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A configuration written out and read back, which is how the app makes a copy:
/// the setup window edits one, the preview builds one and the diff compares two.
/// A copy that quietly loses a setting would make the window edit a smaller
/// node, and a first save would drop the setting from the file.
/// </summary>
public sealed class ConfigCopyTests
{
    private static QspacketConfig RoundTrip(QspacketConfig config)
    {
        var parser = new ConfigParser();
        return parser.Parse(parser.Serialize(config));
    }

    /// <summary>
    /// Every setting changed away from its default, so a writer that forgets one
    /// has something to forget.
    /// </summary>
    private static QspacketConfig Everything()
    {
        var config = new QspacketConfig
        {
            NodeCall = "W1ABC-7",
            NodeAlias = "ALPHA",
            Locator = "FN20aa",
            MapComment = "Test node",
            IdleTimeoutMinutes = 42,
            SysopPassword = "secret",
            ConnectText = "Welcome",

            AprsIsGateEnabled = true,
            AprsIsHost = "example.net",
            AprsIsPort = 14581,
            AprsIsFilter = "r/51/-1/50",
            AprsRfPort = 2,
            WebStatusPort = 8090,
            WebStatusBind = "192.0.2.10",
            WebStatusToken = "token-1234",

            WinlinkRmsEnabled = true,
            RmsAccessKey = "KEY",
            CmsPassword = "cmspass",
            CmsHost = "cms.example.net",
            CmsPort = 8773,
            CmsPollMinutes = 30,
            RmsTelnetPort = 8300,
            RmsTelnetBind = "192.0.2.11",
            RmsTelnetPassword = "telpass",

            ArdopEnabled = true,
            ArdopCallsign = "W1ABC-10",
            ArdopModem = "INTERNAL",
            ArdopCapture = "3",
            ArdopPlayback = "4",
            ArdopPtt = "RTS",
            ArdopPttPort = "COM9",
            ArdopGrid = "FN20",
            ArdopHost = "192.0.2.12",
            ArdopCommandPort = 8517,
            ArdopDataPort = 8518,
            ArdopBandwidth = 500,

            DxClusterEnabled = true,
            DxClusterHost = "dx.example.net",
            DxClusterPort = 7301,

            NodeMapEnabled = true,
            NodeMapServer = "map.example.net",
            NodeMapPort = 8081,
            NodeMapIntervalMinutes = 7,

            SnmpEnabled = true,
            SnmpPort = 1161,
            SnmpBind = "192.0.2.13",
            SnmpCommunity = "public-ish",

            AxipUdpEnabled = true,
            TelnetEnabled = true,
            TelnetPort = 6300,
            TelnetBind = "192.0.2.14",

            NetRomOnHfEnabled = true,
            Inp3Enabled = true,
            NodesIntervalMinutes = 11,
            NetRomObsInit = 5,
            NetRomObsMin = 3,
            NetRomMinQuality = 40,
            NetRomMaxNodes = 99,
            NetRomNodesPacLen = 200,

            CallsignDbMode = CallsignDbMode.FullLocalDatabase,
            CallsignDbRefreshIntervalDays = 30,
            CallsignDbOnDemandLookupEnabled = true,

            LlmEnabled = true,
            LlmModelPath = "C:\\models\\one.gguf",
            DireWolfPath = "C:\\Dire Wolf\\direwolf.exe",

            ForwardIntervalMinutes = 20,
            MailExpiryDays = 14,
            StatisticsRetentionDays = 30,
        };

        config.AreaExpiries.Add(new AreaExpiryConfig { Area = "PERSONAL", Days = 7 });
        config.ForwardPeers.Add(new ForwardPeerConfig
        {
            Callsign = "GB7ABC",
            ForwardPersonalMail = true,
            PortNum = 1,
            ForwardIntervalMinutes = 20,
            RetryLimit = 7,
            WindowStartHour = 22,
            WindowEndHour = 6,
        });

        config.Ports.Add(new PortConfig
        {
            PortNum = 1,
            Id = "2m",
            Type = "SOUNDCARD",
            Protocol = "KISS",
            Band = PortBand.VhfUhf,
            Quality = 192,
            BeaconEnabled = true,
            BeaconText = "QSPacket W1ABC-7",
            BeaconIntervalMinutes = 30,
        });

        config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1,
            Alias = "BBS",
            Callsign = "W1ABC-1",
        });

        return config;
    }

    [Fact]
    public void Every_setting_survives_a_round_trip()
    {
        var parser = new ConfigParser();
        QspacketConfig original = Everything();

        QspacketConfig copy = RoundTrip(original);

        // The set of directives and values, not their order: a config written
        // from scratch is canonical, while one read from a file keeps that
        // file's order, and both are right. A missing line is the fault this
        // looks for, and it shows up as a shorter set.
        Assert.Equal(Lines(parser.Serialize(original)), Lines(parser.Serialize(copy)));
    }

    private static string[] Lines(string text) => text
        .Split('\n')
        .Select(line => line.Trim())
        .Where(line => line.Length > 0 && line[0] != ';')
        .OrderBy(line => line, StringComparer.Ordinal)
        .ToArray();

    [Fact]
    public void The_identity_and_a_port_survive()
    {
        var config = new QspacketConfig
        {
            NodeCall = "W1ABC-7",
            NodeAlias = "ALPHA",
            Locator = "FN20aa",
        };

        config.Ports.Add(new PortConfig
        {
            PortNum = 1,
            Id = "2m",
            Type = "SOUNDCARD",
            Protocol = "KISS",
            Band = PortBand.VhfUhf,
        });

        QspacketConfig copy = RoundTrip(config);

        Assert.Equal("W1ABC-7", copy.NodeCall);
        Assert.Equal("ALPHA", copy.NodeAlias);
        Assert.Equal("FN20aa", copy.Locator);

        PortConfig port = Assert.Single(copy.Ports);
        Assert.Equal(1, port.PortNum);
        Assert.Equal("2m", port.Id);
        Assert.Equal("SOUNDCARD", port.Type);
        Assert.Equal(PortBand.VhfUhf, port.Band);
    }

    /// <summary>
    /// A setting changed after the file was read must reach the file. A config
    /// read from text keeps that text's layout, and the layout writer asks this
    /// code for the value of each line it keeps: a directive it does not know is
    /// written back unchanged, so the edit was silently dropped. Telnet, SNMP,
    /// the node map, APRS-IS, the statistics retention and the status page were
    /// all in that hole.
    /// </summary>
    [Fact]
    public void A_setting_changed_after_loading_is_written_back()
    {
        var parser = new ConfigParser();
        QspacketConfig config = RoundTrip(Everything());

        config.WebStatusPort = 9090;
        config.WebStatusToken = "new";
        config.TelnetPort = 6400;
        config.SnmpPort = 2161;
        config.AprsIsPort = 14582;
        config.NodeMapPort = 82;
        config.StatisticsRetentionDays = 45;

        string text = parser.Serialize(config);

        Assert.Contains("WEBPORT=9090", text);
        Assert.Contains("WEBTOKEN=new", text);
        Assert.Contains("TELNETPORT=6400", text);
        Assert.Contains("SNMPPORT=2161", text);
        Assert.Contains("APRSISNETPORT=14582", text);
        Assert.Contains("NODEMAPPORT=82", text);
        Assert.Contains("STATSRETENTION=45", text);
    }

    /// <summary>
    /// The same check for a port block: the port writer asks GetPortValue for
    /// the value of each line it keeps, so a port directive missing from that
    /// list would be written back unchanged and the edit lost. Every directive
    /// the parser reads inside a port block is covered here.
    /// </summary>
    [Fact]
    public void A_port_setting_changed_after_loading_is_written_back()
    {
        var parser = new ConfigParser();

        QspacketConfig config = parser.Parse("""
            NODECALL=W1ABC-7
            PORT
             PORTNUM=1
             ID=VHF
             TYPE=ASYNC
             BAND=VhfUhf
             MAXFRAME=4
             TXTAIL=10
             FULLDUP=0
             SPEED=1200
             BEACONTEXT=old
            ENDPORT
            """);

        PortConfig port = Assert.Single(config.Ports);

        port.Id = "2m";
        port.Band = PortBand.Hf;
        port.MaxFrame = 7;
        port.TxTail = 20;
        port.FullDuplex = true;
        port.BaudRate = 9600;
        port.BeaconEnabled = true;
        port.BeaconText = "new";
        port.AudioDevice = "3";
        port.PttMethod = "RTS";
        port.AllowCallsigns.Add("K1ABC");

        string text = parser.Serialize(config);

        Assert.Contains("ID=2m", text);
        Assert.Contains("BAND=Hf", text);
        Assert.Contains("MAXFRAME=7", text);
        Assert.Contains("TXTAIL=20", text);
        Assert.Contains("FULLDUP=1", text);
        Assert.Contains("SPEED=9600", text);
        Assert.Contains("BEACON=1", text);
        Assert.Contains("BEACONTEXT=new", text);
        Assert.Contains("AUDIODEVICE=3", text);
        Assert.Contains("PTTMETHOD=RTS", text);
        Assert.Contains("ALLOWCALLS=K1ABC", text);
    }

    /// <summary>
    /// A first-run config is written canonically, and a path typed in the
    /// wizard was dropped there: the copy had no Dire Wolf, so a soundcard port
    /// could not start on the next run.
    /// </summary>
    [Fact]
    public void A_named_Dire_Wolf_program_survives()
    {
        var config = new QspacketConfig { DireWolfPath = @"C:\Program Files\Dire Wolf\direwolf.exe" };

        Assert.Equal(
            @"C:\Program Files\Dire Wolf\direwolf.exe",
            RoundTrip(config).DireWolfPath);

        // The default name is on PATH, so it is not written and comes back.
        Assert.Equal("direwolf", RoundTrip(new QspacketConfig()).DireWolfPath);
    }
}
