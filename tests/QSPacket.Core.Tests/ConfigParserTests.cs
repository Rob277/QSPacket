using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The config parser's most important property is that it never loses a sysop's
/// work. These tests hold that line.
/// </summary>
public class ConfigParserTests
{
    private readonly ConfigParser _parser = new();

    /// <summary>
    /// An AXUDP port with neither half of the link addressed is a config error,
    /// reported where the sysop can see it, not left to fail at open time.
    /// </summary>
    [Fact]
    public void AxudpPortWithoutPeerAddressOrPort_IsReported()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            ID=IP link
            TYPE=AXUDP
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);
        Assert.Contains(port.Diagnostics, d => d.Message.Contains("UDPPORT"));
        Assert.Contains(port.Diagnostics, d => d.Message.Contains("IPADDR"));
        Assert.Contains(config.AllDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    /// <summary>
    /// A forwarding peer is one FORWARD line each. The node writes them after a
    /// peer is added at the prompt, so the format has to survive being read back
    /// by a process that has never seen the object the command changed.
    /// </summary>
    [Fact]
    public void ForwardPeers_RoundTripThroughTheFile()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            FORWARD=GB7XYZ
            FORWARD=GB7ABC,PERSONAL
            FORWARD=GB7DEF,PERSONAL,2
            """);

        Assert.Equal(3, config.ForwardPeers.Count);

        Assert.False(config.ForwardPeers[0].ForwardPersonalMail);
        Assert.Equal(0, config.ForwardPeers[0].PortNum);

        Assert.True(config.ForwardPeers[1].ForwardPersonalMail);
        Assert.Equal(0, config.ForwardPeers[1].PortNum);

        Assert.True(config.ForwardPeers[2].ForwardPersonalMail);
        Assert.Equal(2, config.ForwardPeers[2].PortNum);

        var reloaded = _parser.Parse(_parser.Serialize(config));

        Assert.Equal(
            config.ForwardPeers.Select(p => (p.Callsign, p.ForwardPersonalMail, p.PortNum)),
            reloaded.ForwardPeers.Select(p => (p.Callsign, p.ForwardPersonalMail, p.PortNum)));
    }

    /// <summary>
    /// The forwarding interval has to survive the file, or a sysop's setting is
    /// lost on the next save. It is what makes the node forward by itself; 0
    /// leaves forwarding to the FWD command.
    /// </summary>
    [Fact]
    public void TheForwardingInterval_RoundTripsThroughTheFile()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            FORWARDINTERVAL=15
            """);

        Assert.Equal(15, config.ForwardIntervalMinutes);
        Assert.Contains("FORWARDINTERVAL=15", _parser.Serialize(config));

        var reloaded = _parser.Parse(_parser.Serialize(config));

        Assert.Equal(15, reloaded.ForwardIntervalMinutes);
    }

    [Fact]
    public void AnOutOfRangeForwardingInterval_IsRefused()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            FORWARDINTERVAL=99999
            """);

        Assert.Equal(0, config.ForwardIntervalMinutes);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("FORWARDINTERVAL"));
    }

    [Fact]
    public void AForwardPeerListedTwice_IsWarnedAboutAndKeptOnce()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            FORWARD=GB7XYZ
            FORWARD=GB7XYZ,PERSONAL
            """);

        Assert.Single(config.ForwardPeers);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("listed twice"));
    }

    /// <summary>
    /// NOBUTTON keeps an application off the main screen without changing how
    /// stations reach it. Both facts have to survive a round trip, or turning
    /// the button off would also take the application off the air.
    /// </summary>
    [Fact]
    public void NoButton_KeepsAnApplicationOffTheMainScreenOnly()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            APPLICATION 1,GB7TST-1,BBS
            APPLICATION 2,GB7TST-2,CHAT,NOBUTTON
            APPLICATION 3,,INFO,NODEONLY,NOBUTTON
            """);

        Assert.True(config.Applications[0].ShowsOnMainScreen);

        Assert.False(config.Applications[1].ShowsOnMainScreen);
        Assert.True(config.Applications[1].AnswersOnSsid);

        Assert.False(config.Applications[2].ShowsOnMainScreen);
        Assert.False(config.Applications[2].AnswersOnSsid);

        var reloaded = _parser.Parse(_parser.Serialize(config));

        Assert.Equal(
            config.Applications.Select(a => (a.Callsign, a.Alias, a.AnswersOnSsid, a.ShowsOnMainScreen)),
            reloaded.Applications.Select(a => (a.Callsign, a.Alias, a.AnswersOnSsid, a.ShowsOnMainScreen)));
    }

    [Fact]
    public void Fx25TransmitSetting_RoundTrips()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=VhfUhf
            FX25TX=32
            ENDPORT
            """);

        Assert.Equal(32, Assert.Single(config.Ports).Fx25Tx);
        Assert.Contains("FX25TX=32", _parser.Serialize(config));
    }

    [Fact]
    public void Fx25Transmit_RejectsAValueDireWolfDoesNotKnow()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=VhfUhf
            FX25TX=7
            ENDPORT
            """);

        Assert.Contains(Assert.Single(config.Ports).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("FX25TX"));
    }

    /// <summary>
    /// IL2P is the weak-signal layer 2. The value is kept as QSPacket's own
    /// three-way choice (off, recommended FEC, older FEC) and written back.
    /// </summary>
    [Fact]
    public void Il2pTransmitSetting_RoundTrips()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=Hf
            IL2PTX=1
            ENDPORT
            """);

        Assert.Equal(1, Assert.Single(config.Ports).Il2pTx);
        Assert.Contains("IL2PTX=1", _parser.Serialize(config));
    }

    [Theory]
    [InlineData(3)]
    [InlineData(-1)]
    public void Il2pTransmit_RejectsAValueItDoesNotKnow(int value)
    {
        var config = _parser.Parse($"""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=Hf
            IL2PTX={value}
            ENDPORT
            """);

        Assert.Contains(Assert.Single(config.Ports).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("IL2PTX"));
    }

    /// <summary>
    /// Dire Wolf sends IL2P and ignores FX.25 on the same channel, so a port with
    /// both set is told so rather than silently doing one of them.
    /// </summary>
    [Fact]
    public void Il2pWithFx25_WarnsThatOneIsIgnored()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=Hf
            FX25TX=16
            IL2PTX=1
            ENDPORT
            """);

        Assert.Contains(Assert.Single(config.Ports).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("FX.25"));
    }

    /// <summary>The HF packet modem is 300 baud; anything else is a typo.</summary>
    [Theory]
    [InlineData(300, true)]
    [InlineData(1200, true)]
    [InlineData(9600, true)]
    [InlineData(2400, false)]
    [InlineData(75, false)]
    public void ModemSpeed_AcceptsOnlyTheThreeModems(int speed, bool accepted)
    {
        var config = _parser.Parse($"""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=Hf
            MODEMSPEED={speed}
            ENDPORT
            """);

        bool hasError = Assert.Single(config.Ports).Diagnostics
            .Any(d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("MODEMSPEED"));
        Assert.Equal(!accepted, hasError);
    }

    /// <summary>
    /// Soundcard settings must survive a save. They used to be collected by the
    /// editor and then never written, so a restart silently lost the device,
    /// modem speed, PTT and FX.25 choice.
    /// </summary>
    [Fact]
    public void SoundcardPortSettings_RoundTrip()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            ID=Sound
            TYPE=SOUNDCARD
            BAND=VhfUhf
            AUDIODEVICE=plughw:1,0
            MODEMSPEED=9600
            PTTMETHOD=RTS
            PTTPORT=COM4
            PTTGPIO=0
            FX25TX=32
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);
        Assert.Equal("plughw:1,0", port.AudioDevice);
        Assert.Equal(9600, port.ModemSpeed);
        Assert.Equal("RTS", port.PttMethod);
        Assert.Equal("COM4", port.PttPort);
        Assert.Equal(32, port.Fx25Tx);

        string saved = _parser.Serialize(config);
        Assert.Contains("AUDIODEVICE=plughw:1,0", saved);
        Assert.Contains("MODEMSPEED=9600", saved);
        Assert.Contains("PTTMETHOD=RTS", saved);
        Assert.Contains("PTTPORT=COM4", saved);
        Assert.Contains("FX25TX=32", saved);
    }

    /// <summary>
    /// A setting the model gained after the file was written has no layout entry;
    /// it must still be emitted inside the port block, not lost.
    /// </summary>
    [Fact]
    public void SettingsAddedToAnExistingPort_AreWrittenInsideTheBlock()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            ID=Sound
            TYPE=SOUNDCARD
            BAND=VhfUhf
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);
        port.Fx25Tx = 16;
        port.PttMethod = "RTS";
        port.PttPort = "COM4";

        string saved = _parser.Serialize(config);
        int start = saved.IndexOf("PORT\n", StringComparison.Ordinal);
        int end = saved.IndexOf("ENDPORT", StringComparison.Ordinal);

        Assert.Contains("FX25TX=16", saved);
        Assert.Contains("PTTMETHOD=RTS", saved);
        Assert.Contains("PTTPORT=COM4", saved);
        Assert.InRange(saved.IndexOf("FX25TX=16", StringComparison.Ordinal), start, end);
    }

    [Fact]
    public void SoundcardPortWithSerialPttAndNoPort_IsReported()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=SOUNDCARD
            BAND=VhfUhf
            PTTMETHOD=RTS
            ENDPORT
            """);

        Assert.Contains(Assert.Single(config.Ports).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("PTTPORT"));
    }

    [Fact]
    public void AxudpPortWithTheMasterSwitchOff_IsExplained()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=AXUDP
            IPADDR=192.0.2.10
            UDPPORT=10093
            BAND=NonRadio
            ENDPORT
            """);

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("AXIPUDP is off"));
    }

    [Fact]
    public void AxudpPortWithBothHalves_RoundTrips()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            ID=IP link
            TYPE=AXUDP
            IPADDR=192.0.2.10
            UDPPORT=10093
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);
        Assert.Equal("AXUDP", port.Type);
        Assert.Equal("192.0.2.10", port.IpAddr);
        Assert.Equal(10093, port.UdpPort);
        Assert.DoesNotContain(port.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("UDPPORT=10093", _parser.Serialize(config));
    }

    // ------------------------------------------------------- round-trip safety

    /// <summary>
    /// Loading and saving without changes must reproduce the file exactly.
    /// If this fails, opening a config in the UI and saving it silently
    /// rewrites the sysop's file, which is unacceptable.
    /// </summary>
    [Fact]
    public void LoadThenSave_ReproducesTheFileExactly()
    {
        const string original = """
            ; My node configuration
            NODECALL=W4RSW-7
            NODEALIAS=W4RSW
            LOCATOR=FN20

            ; The VHF port
            PORT
            PORTNUM=1
            ID=VHF Port
            TYPE=ASYNC
            PROTOCOL=KISS
            COMPORT=COM1
            SPEED=9600
            QUALITY=200
            ENDPORT

            APPLICATION 1,W4RSW-1,BBS
            """;

        var config = _parser.Parse(original);
        string result = _parser.Serialize(config);

        Assert.Equal(Normalize(original), Normalize(result));
    }

    /// <summary>
    /// Directives QSPacket does not model must survive a save. A BPQ config
    /// contains many settings we do not implement yet; dropping them would
    /// break a working node.
    /// </summary>
    [Fact]
    public void UnknownDirectives_ArePreserved()
    {
        const string original = """
            NODECALL=W4RSW-7
            CTEXT=Welcome to the node
            BTINTERVAL=60
            IDINTERVAL=10
            L2COMPRESS=1
            MAXLINKS=32
            """;

        var config = _parser.Parse(original);
        string result = _parser.Serialize(config);

        Assert.Contains("CTEXT=Welcome to the node", result);
        Assert.Contains("BTINTERVAL=60", result);
        Assert.Contains("IDINTERVAL=10", result);
        Assert.Contains("L2COMPRESS=1", result);
        Assert.Contains("MAXLINKS=32", result);
    }

    [Fact]
    public void UnknownPortDirectives_ArePreserved()
    {
        const string original = """
            PORT
            PORTNUM=1
            ID=HF Port
            TYPE=ASYNC
            COMPORT=COM3
            RADIO=ICOM7300
            SLOWDCD=1
            HAMLIB=4532
            ENDPORT
            """;

        var config = _parser.Parse(original);
        string result = _parser.Serialize(config);

        Assert.Contains("RADIO=ICOM7300", result);
        Assert.Contains("SLOWDCD=1", result);
        Assert.Contains("HAMLIB=4532", result);
    }

    [Fact]
    public void Comments_ArePreserved()
    {
        const string original = """
            ; This explains why the port is set up this way
            NODECALL=W4RSW-7

            ; Another comment
            PORT
            PORTNUM=1
            ID=Test
            ENDPORT
            """;

        var config = _parser.Parse(original);
        string result = _parser.Serialize(config);

        Assert.Contains("; This explains why the port is set up this way", result);
        Assert.Contains("; Another comment", result);
    }

    /// <summary>
    /// A changed value must be written, and unchanged lines around it must be
    /// left alone.
    /// </summary>
    [Fact]
    public void ChangedValue_IsWritten_AndNeighboursAreUntouched()
    {
        const string original = """
            NODECALL=W4RSW-7
            NODEALIAS=W4RSW
            LOCATOR=FN20
            """;

        var config = _parser.Parse(original);
        config.NodeAlias = "NEWALI";

        string result = _parser.Serialize(config);

        Assert.Contains("NODEALIAS=NEWALI", result);
        Assert.Contains("NODECALL=W4RSW-7", result);
        Assert.Contains("LOCATOR=FN20", result);
        Assert.DoesNotContain("NODEALIAS=W4RSW", result);
    }

    [Fact]
    public void TrailingCommentOnADirective_IsPreserved()
    {
        const string original = "NODECALL=W4RSW-7   ; primary node callsign";

        var config = _parser.Parse(original);
        Assert.Equal("W4RSW-7", config.NodeCall);

        string result = _parser.Serialize(config);
        Assert.Contains("NODECALL=W4RSW-7   ; primary node callsign", result);
    }

    [Fact]
    public void CrlfLineEndings_ArePreserved()
    {
        string original = "NODECALL=W4RSW-7\r\nNODEALIAS=W4RSW\r\n";

        var config = _parser.Parse(original);
        string result = _parser.Serialize(config);

        Assert.Contains("\r\n", result);
        Assert.Equal(original, result);
    }

    [Fact]
    public void FileWithoutTrailingNewline_StaysWithoutOne()
    {
        const string original = "NODECALL=W4RSW-7";

        var config = _parser.Parse(original);
        string result = _parser.Serialize(config);

        Assert.Equal(original, result);
        Assert.False(result.EndsWith('\n'));
    }

    // ------------------------------------------------------ Pure RF by default

    /// <summary>
    /// Every network bridge must default to off. This is the single most
    /// important safety property of the whole application: a freshly installed
    /// node must not reach the internet until its operator says so.
    /// </summary>
    [Fact]
    public void EveryNetworkBridge_DefaultsToOff()
    {
        var config = new QspacketConfig();

        Assert.False(config.AprsIsGateEnabled);
        Assert.False(config.WinlinkRmsEnabled);
        Assert.False(config.DxClusterEnabled);
        Assert.False(config.NodeMapEnabled);
        Assert.False(config.SnmpEnabled);
        Assert.False(config.AxipUdpEnabled);
        Assert.False(config.TelnetEnabled);
    }

    [Fact]
    public void EveryNetworkBridge_DefaultsToOff_WhenParsingAnEmptyConfig()
    {
        var config = _parser.Parse("");

        Assert.False(config.AprsIsGateEnabled);
        Assert.False(config.WinlinkRmsEnabled);
        Assert.False(config.DxClusterEnabled);
        Assert.False(config.NodeMapEnabled);
        Assert.False(config.SnmpEnabled);
        Assert.False(config.AxipUdpEnabled);
        Assert.False(config.TelnetEnabled);
    }

    /// <summary>Network access for callsign data must also be opt-in.</summary>
    [Fact]
    public void CallsignDatabase_DefaultsToNoNetworkAccess()
    {
        var config = new QspacketConfig();

        Assert.Equal(CallsignDbMode.CacheOnly, config.CallsignDbMode);
        Assert.Equal(0, config.CallsignDbRefreshIntervalDays);
        Assert.False(config.CallsignDbOnDemandLookupEnabled);
    }

    [Fact]
    public void LlmAssistant_DefaultsToDisabled()
    {
        var config = new QspacketConfig();
        Assert.False(config.LlmEnabled);
    }

    [Fact]
    public void NetRomOnHf_DefaultsToOff()
    {
        var config = new QspacketConfig();
        Assert.False(config.NetRomOnHfEnabled);
    }

    /// <summary>
    /// A missing config file is a first run, not a failure: it yields defaults
    /// and an informational note, never an exception.
    /// </summary>
    [Fact]
    public void MissingFile_YieldsDefaults_WithoutThrowing()
    {
        var config = _parser.ParseFile(Path.Combine(Path.GetTempPath(), "qspacket-does-not-exist.cfg"));

        Assert.Empty(config.Ports);
        Assert.False(config.AprsIsGateEnabled);
        Assert.Contains(config.Diagnostics, d => d.Severity == DiagnosticSeverity.Info);
    }

    // ------------------------------------------------------------- boolean forms

    [Theory]
    [InlineData("1", true)]
    [InlineData("0", false)]
    [InlineData("Y", true)]
    [InlineData("N", false)]
    [InlineData("YES", true)]
    [InlineData("NO", false)]
    [InlineData("TRUE", true)]
    [InlineData("FALSE", false)]
    [InlineData("ON", true)]
    [InlineData("OFF", false)]
    public void BooleanForms_AreAccepted(string text, bool expected)
    {
        var config = _parser.Parse($"APRSISGATE={text}");
        Assert.Equal(expected, config.AprsIsGateEnabled);
    }

    /// <summary>
    /// An unrecognised value for a bridge setting must fail closed. If a sysop
    /// writes something we do not understand, the bridge stays off.
    /// </summary>
    [Theory]
    [InlineData("MAYBE")]
    [InlineData("")]
    [InlineData("2")]
    [InlineData("enabled?")]
    public void UnrecognisedBoolean_FailsClosed(string text)
    {
        var config = _parser.Parse($"APRSISGATE={text}");
        Assert.False(config.AprsIsGateEnabled);
    }

    /// <summary>
    /// The internet gateway never had a service behind it, so its directive is
    /// gone too. A configuration carried over from before is warned about, and
    /// the line is not written back: an inert setting that looks live is worse
    /// than no setting at all.
    /// </summary>
    [Fact]
    public void AWithdrawnDirective_IsWarnedAboutAndNotWrittenBack()
    {
        var config = _parser.Parse("INTERNETGATEWAY=1");

        Assert.Contains(config.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("INTERNETGATEWAY"));

        Assert.DoesNotContain("INTERNETGATEWAY", _parser.Serialize(config));
    }

    /// <summary>
    /// The services that now exist must load without a warning, or a sysop is
    /// told their working gateway is unimplemented.
    /// </summary>
    [Theory]
    [InlineData("APRSISGATE")]
    [InlineData("NODEMAP")]
    [InlineData("SNMP")]
    [InlineData("TELNET")]
    public void AnImplementedBridge_LoadsWithoutAWarning(string directive)
    {
        var config = _parser.Parse($"{directive}=1");

        Assert.DoesNotContain(config.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning && d.Message.Contains(directive));
    }

    // --------------------------------------------------------------------- ports

    [Fact]
    public void Ports_AreParsed_WithAllSettings()
    {
        const string text = """
            PORT
            PORTNUM=2
            ID=HF 40m
            TYPE=ASYNC
            PROTOCOL=KISS
            COMPORT=COM3
            SPEED=4800
            QUALITY=180
            MAXFRAME=2
            TXDELAY=300
            SLOTTIME=120
            PERSIST=128
            TXTAIL=10
            FULLDUP=0
            BAND=Hf
            ENDPORT
            """;

        var config = _parser.Parse(text);
        var port = Assert.Single(config.Ports);

        Assert.Equal(2, port.PortNum);
        Assert.Equal("HF 40m", port.Id);
        Assert.Equal("ASYNC", port.Type);
        Assert.Equal("KISS", port.Protocol);
        Assert.Equal("COM3", port.ComPort);
        Assert.Equal(4800, port.BaudRate);
        Assert.Equal(180, port.Quality);
        Assert.Equal(2, port.MaxFrame);
        Assert.Equal(300, port.TxDelay);
        Assert.Equal(120, port.SlotTime);
        Assert.Equal(128, port.Persist);
        Assert.Equal(10, port.TxTail);
        Assert.False(port.FullDuplex);
        Assert.Equal(PortBand.Hf, port.Band);
    }

    /// <summary>BPQ spells the serial speed SPEED; some configs use BAUDRATE.</summary>
    [Fact]
    public void BaudRate_AcceptsBothSpellings()
    {
        var a = _parser.Parse("PORT\nPORTNUM=1\nSPEED=9600\nENDPORT");
        Assert.Equal(9600, a.Ports[0].BaudRate);

        var b = _parser.Parse("PORT\nPORTNUM=1\nBAUDRATE=19200\nENDPORT");
        Assert.Equal(19200, b.Ports[0].BaudRate);
    }

    /// <summary>
    /// The previous implementation accepted SPEED in the parser but never wrote
    /// it back, so saving silently lost the serial speed. This test holds that
    /// regression closed.
    /// </summary>
    [Fact]
    public void BaudRate_SurvivesARoundTrip()
    {
        const string text = "PORT\nPORTNUM=1\nID=Test\nSPEED=9600\nENDPORT";

        var config = _parser.Parse(text);
        string result = _parser.Serialize(config);

        Assert.Contains("SPEED=9600", result);
    }

    [Fact]
    public void PortsWithoutNumbers_GetSequentialDefaults()
    {
        const string text = """
            PORT
            ID=First
            ENDPORT
            PORT
            ID=Second
            ENDPORT
            """;

        var config = _parser.Parse(text);

        Assert.Equal(1, config.Ports[0].PortNum);
        Assert.Equal(2, config.Ports[1].PortNum);
    }

    [Fact]
    public void DuplicatePortNumbers_AreReportedAsAnError()
    {
        const string text = """
            PORT
            PORTNUM=1
            ID=A
            ENDPORT
            PORT
            PORTNUM=1
            ID=B
            ENDPORT
            """;

        var config = _parser.Parse(text);

        Assert.Contains(config.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Port number 1"));
    }

    /// <summary>
    /// An unstated band is treated as HF, which is the safe default. The sysop
    /// is told, because it silently restricts who can connect.
    /// </summary>
    [Fact]
    public void UnstatedBand_WarnsAndDefaultsToUnknown()
    {
        var config = _parser.Parse("PORT\nPORTNUM=1\nID=Test\nENDPORT");

        Assert.Equal(PortBand.Unknown, config.Ports[0].Band);
        Assert.Contains(config.Ports[0].Diagnostics,
            d => d.Message.Contains("no BAND set"));
    }

    [Fact]
    public void UnknownBandValue_WarnsAndKeepsTheOldValue()
    {
        var config = _parser.Parse("PORT\nPORTNUM=1\nBAND=SixMetres\nENDPORT");

        Assert.Equal(PortBand.Unknown, config.Ports[0].Band);
        Assert.Contains(config.Ports[0].Diagnostics, d => d.Message.Contains("Unknown BAND"));
    }

    [Fact]
    public void InvalidNumber_WarnsRatherThanThrowing()
    {
        var config = _parser.Parse("PORT\nPORTNUM=1\nQUALITY=notanumber\nENDPORT");

        Assert.Null(config.Ports[0].Quality);
        Assert.Contains(config.Ports[0].Diagnostics, d => d.Message.Contains("Invalid QUALITY"));
    }

    [Fact]
    public void InvalidPortNum_IsAnError()
    {
        var config = _parser.Parse("PORT\nPORTNUM=abc\nENDPORT");

        Assert.Contains(config.Ports[0].Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    // -------------------------------------------------------------- access lists

    [Fact]
    public void PerPortAccessLists_AreParsed()
    {
        const string text = """
            PORT
            PORTNUM=1
            BAND=Hf
            ALLOWRESTRICTEDCLASSES=1
            ALLOWCALLS=W1ABC,KD9XYZ
            DENYCALLS=KC0BAD
            ENDPORT
            """;

        var config = _parser.Parse(text);
        var port = config.Ports[0];

        Assert.True(port.AllowRestrictedClasses);
        Assert.Equal(["W1ABC", "KD9XYZ"], port.AllowCallsigns);
        Assert.Equal(["KC0BAD"], port.DenyCallsigns);
    }

    [Fact]
    public void AccessLists_AreNormalisedToUpperCaseAndDeduplicated()
    {
        var config = _parser.Parse(
            "PORT\nPORTNUM=1\nALLOWCALLS=w1abc,W1ABC,W1ABC\nENDPORT");

        Assert.Equal(["W1ABC"], config.Ports[0].AllowCallsigns);
    }

    // --------------------------------------------------------------- applications

    [Fact]
    public void Applications_AreParsed()
    {
        const string text = "APPLICATION 1,W4RSW-1,BBS\nAPPLICATION 2,W4RSW-2,CHAT";

        var config = _parser.Parse(text);

        Assert.Equal(2, config.Applications.Count);
        Assert.Equal(1, config.Applications[0].ApplNum);
        Assert.Equal("W4RSW-1", config.Applications[0].Callsign);
        Assert.Equal("BBS", config.Applications[0].Alias);
        Assert.Equal("CHAT", config.Applications[1].Alias);
    }

    /// <summary>
    /// An application answers on its own callsign unless it says otherwise,
    /// which is what BPQ does and what a station dialling -1 for the BBS
    /// expects.
    /// </summary>
    [Fact]
    public void ApplicationAnswersOnItsCallsignByDefault()
    {
        var config = _parser.Parse("APPLICATION 1,W4RSW-1,BBS");

        Assert.True(config.Applications[0].AnswersOnSsid);
    }

    [Fact]
    public void NodeOnlyApplication_IsParsedAndRoundTripped()
    {
        const string text = "APPLICATION 1,W4RSW-1,BBS\nAPPLICATION 2,W4RSW-4,CHAT,200,NODEONLY";

        var config = _parser.Parse(text);

        Assert.True(config.Applications[0].AnswersOnSsid);
        Assert.False(config.Applications[1].AnswersOnSsid);
        Assert.Equal(200, config.Applications[1].Quality);
        Assert.Equal(Normalize(text), Normalize(_parser.Serialize(config)));
    }

    [Fact]
    public void TurningOffTheCallsignAnswer_IsWrittenToTheFile()
    {
        var config = _parser.Parse("APPLICATION 1,W4RSW-1,BBS");
        config.Applications[0].AnswersOnSsid = false;

        Assert.Contains("APPLICATION 1,W4RSW-1,BBS,NODEONLY", _parser.Serialize(config));
    }

    [Fact]
    public void MalformedApplication_ReportsAnError()
    {
        var config = _parser.Parse("APPLICATION notanumber,CALL,ALIAS");

        Assert.Contains(config.Applications[0].Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ACommandOnlyApplication_WithoutACallsign_IsNotAWarning()
    {
        // It is reached by typing its alias, so it has no address to give.
        var config = _parser.Parse("APPLICATION 1,,BBS,NODEONLY");

        Assert.DoesNotContain(config.Applications[0].Diagnostics,
            d => d.Severity == DiagnosticSeverity.Warning);
    }

    [Fact]
    public void AnApplicationThatAnswersOnAnSsid_WithoutACallsign_Warns()
    {
        // Nothing can dial this one, so the sysop has to hear about it.
        var config = _parser.Parse("APPLICATION 2,,CHAT");

        Assert.Contains(config.Applications[0].Diagnostics,
            d => d.Severity == DiagnosticSeverity.Warning);
    }

    // ------------------------------------------------- BPQ's long APPLICATION form

    /// <summary>
    /// A real bpq32.cfg writes APPLICATION n,CMD,New Command,Call,Alias,Quality.
    /// Read in QSPacket's shorter shape, the command would land in the callsign
    /// field and a save would delete the address stations dial.
    /// </summary>
    [Fact]
    public void ARealBpqApplicationLine_KeepsItsCallsignAndAlias()
    {
        const string text = "APPLICATION 1,BBS,,W4RSW-1,BLUBBS,255";

        var config = _parser.Parse(text);
        var app = config.Applications[0];

        Assert.True(app.UsesBpqForm);
        Assert.Equal("BBS", app.Alias);
        Assert.Equal("W4RSW-1", app.Callsign);
        Assert.Equal("BLUBBS", app.AdvertisedAlias);
        Assert.Equal(255, app.Quality);
        Assert.True(app.AnswersOnSsid);
        Assert.Equal(Normalize(text), Normalize(_parser.Serialize(config)));
    }

    [Fact]
    public void AnApplicationThatRunsANodeCommand_KeepsTheCommand()
    {
        const string text = "APPLICATION 2,RMS,C 2 CMS,W4RSW-10,BLURMS,255";

        var config = _parser.Parse(text);

        Assert.Equal("C 2 CMS", config.Applications[0].Expansion);
        Assert.Equal("W4RSW-10", config.Applications[0].Callsign);
        Assert.Equal(Normalize(text), Normalize(_parser.Serialize(config)));
    }

    /// <summary>A blank call means the name is typed, never dialled.</summary>
    [Fact]
    public void ABpqApplicationWithNoCall_IsTypedOnlyAndIsNotAWarning()
    {
        const string text = "APPLICATION 3,DX,C DXCLUS";

        var config = _parser.Parse(text);
        var app = config.Applications[0];

        Assert.Equal("DX", app.Alias);
        Assert.Equal("C DXCLUS", app.Expansion);
        Assert.Equal("", app.Callsign);
        Assert.False(app.AnswersOnSsid);
        Assert.DoesNotContain(app.Diagnostics, d => d.Severity == DiagnosticSeverity.Warning);
        Assert.Equal(Normalize(text), Normalize(_parser.Serialize(config)));
    }

    /// <summary>
    /// BPQ's manual names an L2 alias after the quality. Whatever sits there is
    /// not ours to understand, but it is not ours to delete either.
    /// </summary>
    [Fact]
    public void AnExtraBpqApplicationField_IsWrittenBack()
    {
        const string text = "APPLICATION 4,FBB,C 3 BBS s,W4RSW-4,BLUFBB,255,BLUFB2";

        var config = _parser.Parse(text);

        Assert.Equal("BLUFB2", config.Applications[0].Extra);
        Assert.Equal(Normalize(text), Normalize(_parser.Serialize(config)));
    }

    /// <summary>
    /// BPQ's own example files put a description after a semicolon on the same
    /// line. It is not a field, and the quality before it must still be read.
    /// </summary>
    [Fact]
    public void AnApplicationLineWithATrailingComment_StillGivesItsQuality()
    {
        var config = _parser.Parse(
            "APPLICATION 4,BBS,,A1ABC-3,ABCBBS,255\t\t;A1ABC-3 BPQMail on this machine");
        var app = config.Applications[0];

        Assert.Equal(255, app.Quality);
        Assert.Equal("ABCBBS", app.AdvertisedAlias);
        Assert.Empty(app.Extra);
        Assert.Empty(app.Diagnostics);
        Assert.Equal(";A1ABC-3 BPQMail on this machine", app.Comment);

        // The line is written back as it stood, note and spacing included.
        const string text =
            "APPLICATION 4,BBS,,A1ABC-3,ABCBBS,255\t\t;A1ABC-3 BPQMail on this machine";
        Assert.Equal(text, _parser.Serialize(_parser.Parse(text)).TrimEnd());
    }

    /// <summary>
    /// An edited application keeps the note the sysop wrote after it: the note
    /// belongs to the line, not to the values that changed.
    /// </summary>
    [Fact]
    public void AnEditedApplication_KeepsTheSysopsNote()
    {
        var config = _parser.Parse(
            "APPLICATION 1,BBS,,W4RSW-1,BLUBBS,255 ; the mailbox");
        config.Applications[0].Quality = 200;

        Assert.Contains(
            "APPLICATION 1,BBS,,W4RSW-1,BLUBBS,200 ; the mailbox",
            _parser.Serialize(config));
    }

    /// <summary>
    /// A loopback or telnet port is not on the air, so it has no band to set and
    /// asking for one buries the ports that do.
    /// </summary>
    [Fact]
    public void AnOffAirPort_IsNotAskedForABand()
    {
        var config = _parser.Parse(
            "PORT\nPORTNUM=1\nID=LOOPBACK\nTYPE=INTERNAL\nENDPORT\n" +
            "PORT\nPORTNUM=2\nID=Telnet\nTYPE=TELNET\nENDPORT");

        Assert.All(config.Ports, p => Assert.DoesNotContain(p.Diagnostics,
            d => d.Message.Contains("no BAND set")));
    }

    // ------------------------------------------------------------------ comments

    [Fact]
    public void BlockComments_AreSkipped()
    {
        const string text = """
            /* this is
               a block comment */
            NODECALL=W4RSW-7
            """;

        var config = _parser.Parse(text);
        Assert.Equal("W4RSW-7", config.NodeCall);
    }

    [Fact]
    public void UnterminatedBlockComment_Warns()
    {
        var config = _parser.Parse("/* never closed\nNODECALL=W4RSW-7");

        Assert.Contains(config.Diagnostics,
            d => d.Message.Contains("Unterminated"));
    }

    [Fact]
    public void HashComments_AreSupported()
    {
        var config = _parser.Parse("# a comment\nNODECALL=W4RSW-7");
        Assert.Equal("W4RSW-7", config.NodeCall);
    }

    // ---------------------------------------------------------------- validation

    [Fact]
    public void MissingNodeCall_Warns()
    {
        var config = _parser.Parse("NODEALIAS=TEST");
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("NODECALL is not set"));
    }

    [Fact]
    public void InvalidNodeCall_IsAnError()
    {
        var config = _parser.Parse("NODECALL=NOT!!VALID");
        Assert.Contains(config.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("valid callsign"));
    }

    [Fact]
    public void OverlongNodeAlias_Warns()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nNODEALIAS=TOOLONGALIAS");
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("longer than the 6 characters"));
    }

    [Fact]
    public void NetRomOnHfWithAnHfPort_Warns()
    {
        var config = _parser.Parse("""
            NODECALL=W4RSW-7
            NETROMONHF=1
            PORT
            PORTNUM=1
            BAND=Hf
            ENDPORT
            """);

        Assert.True(config.NetRomOnHfEnabled);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("NETROMONHF is enabled"));
    }

    [Fact]
    public void CacheWithLookupButLookupDisabled_IsExplained()
    {
        var config = _parser.Parse("CALLSIGNDBMODE=CacheWithLookup");

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("lookups will never happen"));
    }

    [Fact]
    public void LlmEnabledWithoutAModel_IsExplainedAtInfoLevel()
    {
        var config = _parser.Parse("LLMENABLED=1");

        Assert.True(config.LlmEnabled);

        // No model installed is a normal state: the node and its commands
        // work without one, so this must not read as a fault.
        var diagnostic = Assert.Single(
            config.Diagnostics, d => d.Message.Contains("no LLMMODEL path"));
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
    }

    [Fact]
    public void UnknownCallsignDbMode_WarnsAndKeepsTheDefault()
    {
        var config = _parser.Parse("CALLSIGNDBMODE=SomethingElse");

        Assert.Equal(CallsignDbMode.CacheOnly, config.CallsignDbMode);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("Unknown CALLSIGNDBMODE"));
    }

    // ------------------------------------------------------------------- writing

    /// <summary>
    /// A config created from scratch has no layout, so it is written in
    /// canonical form with every setting stated explicitly.
    /// </summary>
    [Fact]
    public void FreshConfig_IsWrittenCanonically()
    {
        var config = new QspacketConfig
        {
            NodeCall = "W4RSW-7",
            NodeAlias = "W4RSW",
            Locator = "FN20",
        };

        string result = _parser.Serialize(config);

        Assert.Contains("NODECALL=W4RSW-7", result);
        Assert.Contains("NODEALIAS=W4RSW", result);
        Assert.Contains("LOCATOR=FN20", result);

        // Every bridge must be stated explicitly as off, not omitted.
        Assert.Contains("APRSISGATE=0", result);
        Assert.Contains("WINLINKRMS=0", result);
        Assert.Contains("DXCLUSTER=0", result);
        Assert.Contains("NODEMAP=0", result);
        Assert.Contains("SNMP=0", result);
        Assert.Contains("AXIPUDP=0", result);
    }

    [Fact]
    public void FreshConfig_RoundTrips()
    {
        var config = new QspacketConfig
        {
            NodeCall = "W4RSW-7",
            NodeAlias = "W4RSW",
            Ports =
            [
                new PortConfig
                {
                    PortNum = 1,
                    Id = "VHF",
                    Band = PortBand.VhfUhf,
                    BaudRate = 9600,
                    Quality = 200,
                }
            ],
            Applications = [new ApplicationConfig { ApplNum = 1, Callsign = "W4RSW-1", Alias = "BBS" }],
        };

        string first = _parser.Serialize(config);
        var reparsed = _parser.Parse(first);
        string second = _parser.Serialize(reparsed);

        Assert.Equal(first, second);
        Assert.Equal("W4RSW-7", reparsed.NodeCall);
        Assert.Single(reparsed.Ports);
        Assert.Equal(9600, reparsed.Ports[0].BaudRate);
        Assert.Equal(PortBand.VhfUhf, reparsed.Ports[0].Band);
        Assert.Single(reparsed.Applications);
    }

    /// <summary>
    /// A new port added after loading must be appended without disturbing the
    /// existing content.
    /// </summary>
    [Fact]
    public void AddingAPort_PreservesExistingContent()
    {
        const string original = """
            NODECALL=W4RSW-7
            ; keep me
            PORT
            PORTNUM=1
            ID=Existing
            ENDPORT
            """;

        var config = _parser.Parse(original);
        config.Ports.Add(new PortConfig
        {
            PortNum = 2,
            Id = "New",
            Band = PortBand.VhfUhf,
        });

        string result = _parser.Serialize(config);

        Assert.Contains("; keep me", result);
        Assert.Contains("ID=Existing", result);
        Assert.Contains("ID=New", result);
        Assert.Contains("PORTNUM=2", result);
    }

    [Fact]
    public void RemovingAPort_RemovesItsBlock()
    {
        const string original = """
            PORT
            PORTNUM=1
            ID=Keep
            ENDPORT
            PORT
            PORTNUM=2
            ID=Remove
            ENDPORT
            """;

        var config = _parser.Parse(original);
        config.Ports.RemoveAll(p => p.PortNum == 2);

        string result = _parser.Serialize(config);

        Assert.Contains("ID=Keep", result);
        Assert.DoesNotContain("ID=Remove", result);
    }

    // -------------------------------------------------------------- layout model

    [Fact]
    public void Layout_RecordsEveryLine()
    {
        const string text = """
            NODECALL=W4RSW-7

            PORT
            PORTNUM=1
            ENDPORT
            """;

        var config = _parser.Parse(text);

        Assert.NotEmpty(config.Layout.Entries);
        Assert.Contains(config.Layout.Entries, e => e.Kind == LayoutEntryKind.GlobalDirective);
        Assert.Contains(config.Layout.Entries, e => e.Kind == LayoutEntryKind.PortStart);
        Assert.Contains(config.Layout.Entries, e => e.Kind == LayoutEntryKind.PortDirective);
        Assert.Contains(config.Layout.Entries, e => e.Kind == LayoutEntryKind.PortEnd);
        Assert.Contains(config.Layout.Entries, e => e.Kind == LayoutEntryKind.Preserved);
    }

    [Fact]
    public void Diagnostics_CarryLineNumbers()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\n\nPORT\nPORTNUM=1\nQUALITY=bad\nENDPORT");

        var portDiag = config.Ports[0].Diagnostics.First(d => d.Message.Contains("Invalid QUALITY"));
        Assert.Equal(5, portDiag.LineNumber);
    }

    /// <summary>Normalises line endings so the assertion is about content.</summary>
    private static string Normalize(string text) =>
        text.Replace("\r\n", "\n").TrimEnd('\n');

    // ------------------------------------------------------------- NET/ROM

    /// <summary>
    /// The NET/ROM tuning knobs are BPQ's own names, so an existing BPQ config
    /// is understood rather than silently ignored.
    /// </summary>
    [Fact]
    public void NetRomTuningDirectives_AreParsed()
    {
        const string text = """
            NODECALL=W4RSW-7
            OBSINIT=8
            OBSMIN=5
            MINQUAL=150
            MAXNODES=512
            NODESPACLEN=200
            """;

        var config = _parser.Parse(text);

        Assert.Equal(8, config.NetRomObsInit);
        Assert.Equal(5, config.NetRomObsMin);
        Assert.Equal(150, config.NetRomMinQuality);
        Assert.Equal(512, config.NetRomMaxNodes);
        Assert.Equal(200, config.NetRomNodesPacLen);
    }

    /// <summary>
    /// A config that does not mention them must keep the canonical NET/ROM
    /// defaults, which are what the routing engine expects.
    /// </summary>
    [Fact]
    public void NetRomDefaults_AreTheCanonicalOnes()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7");

        Assert.Equal(6, config.NetRomObsInit);
        Assert.Equal(4, config.NetRomObsMin);
        Assert.Equal(0, config.NetRomMinQuality);
        Assert.Equal(1024, config.NetRomMaxNodes);
        Assert.Null(config.NetRomNodesPacLen);
    }

    [Fact]
    public void NetRomDirectives_SurviveARoundTrip()
    {
        const string text = """
            NODECALL=W4RSW-7
            OBSINIT=8
            OBSMIN=5
            MINQUAL=150
            MAXNODES=512
            NODESPACLEN=200
            """;

        var config = _parser.Parse(text);
        string result = _parser.Serialize(config);

        Assert.Equal(Normalize(text), Normalize(result));
    }

    /// <summary>
    /// Quality is a 0-255 value. An out-of-range one is clamped with a warning
    /// rather than accepted, because a quality above 255 would corrupt every
    /// route derived through it.
    /// </summary>
    [Fact]
    public void OutOfRangeQuality_IsClampedWithAWarning()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nMINQUAL=300");

        Assert.Equal(255, config.NetRomMinQuality);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("outside the NET/ROM range"));
    }

    [Fact]
    public void ANonNumericQuality_IsWarnedAbout()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nMINQUAL=high");

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("Invalid MINQUAL"));
    }

    /// <summary>
    /// OBSMIN above OBSINIT would mean a route is never advertised: it arrives
    /// at OBSINIT and is immediately below the advertise gate. That is a silent
    /// network failure, so the parser corrects it and says so.
    /// </summary>
    [Fact]
    public void ObsMinAboveObsInit_IsCorrectedWithAWarning()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nOBSINIT=3\nOBSMIN=9");

        Assert.Equal(3, config.NetRomObsMin);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("no route would ever be advertised"));
    }

    [Fact]
    public void ObsMinEqualObsInit_IsNotWarnedAbout()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nOBSINIT=6\nOBSMIN=6");

        Assert.DoesNotContain(config.Diagnostics,
            d => d.Message.Contains("no route would ever be advertised"));
    }

    // ------------------------------------------------------------------ LLM

    /// <summary>
    /// A remote LLM endpoint is a network path, and every other network path
    /// in QSPacket is off by default. Enabled with a URL, it deserves a
    /// distinct warning rather than looking like a local model.
    /// </summary>
    [Fact]
    public void RemoteLlmEndpoint_IsWarnedAbout()
    {
        var config = _parser.Parse(
            "NODECALL=W4RSW-7\nLLMENABLED=1\nLLMMODEL=https://api.example.com/v1/chat/completions|gpt-4o");

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("remote endpoint"));
    }

    /// <summary>
    /// A local path that does not exist means the assistant silently fails to
    /// start, which is worse than saying so at load time.
    /// </summary>
    [Fact]
    public void MissingLocalLlmModel_IsWarnedAbout()
    {
        var config = _parser.Parse(
            "NODECALL=W4RSW-7\nLLMENABLED=1\nLLMMODEL=C:\\models\\nope.gguf");

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("no file exists"));
    }

    [Fact]
    public void EnabledWithoutModel_IsExplainedAtInfoLevel()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nLLMENABLED=1");

        var diagnostic = Assert.Single(
            config.Diagnostics, d => d.Message.Contains("no LLMMODEL path"));
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
    }

    [Fact]
    public void DisabledLlm_ProducesNoWarnings()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nLLMENABLED=0");

        Assert.DoesNotContain(config.Diagnostics,
            d => d.Message.Contains("LLM") || d.Message.Contains("remote endpoint"));
    }

    /// <summary>
    /// The Dire Wolf binary every soundcard port runs. Setup edits it, so it
    /// has to reach the model and come back out of a save.
    /// </summary>
    [Fact]
    public void DireWolfPath_IsReadFromTheFile()
    {
        var config = _parser.Parse(
            "NODECALL=W4RSW-7\nDIREWOLFPATH=C:\\Program Files\\Dire Wolf\\direwolf.exe");

        Assert.Equal(@"C:\Program Files\Dire Wolf\direwolf.exe", config.DireWolfPath);
    }

    /// <summary>
    /// A bare name means "on PATH", so a blank value is the default rather
    /// than a port that cannot start.
    /// </summary>
    [Fact]
    public void BlankDireWolfPath_FallsBackToTheDefaultName()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7\nDIREWOLFPATH=");

        Assert.Equal("direwolf", config.DireWolfPath);
    }

    [Fact]
    public void DireWolfPath_SurvivesASave()
    {
        var config = _parser.Parse(
            "NODECALL=W4RSW-7\nDIREWOLFPATH=/opt/direwolf/bin/direwolf");

        Assert.Contains("DIREWOLFPATH=/opt/direwolf/bin/direwolf", _parser.Serialize(config));
    }

    [Fact]
    public void ChangedDireWolfPath_IsWrittenToAFileThatHadNone()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7");
        config.DireWolfPath = @"C:\Dire Wolf\direwolf.exe";

        Assert.Contains(@"DIREWOLFPATH=C:\Dire Wolf\direwolf.exe", _parser.Serialize(config));
    }

    /// <summary>
    /// The default is the name on PATH, so an unchanged configuration must not
    /// grow a line it never had.
    /// </summary>
    [Fact]
    public void DefaultDireWolfPath_IsNotWritten()
    {
        var config = _parser.Parse("NODECALL=W4RSW-7");

        Assert.DoesNotContain("DIREWOLFPATH", _parser.Serialize(config));
    }

    [Fact]
    public void MissingDireWolfBinary_IsWarnedAboutOnlyWhenASoundcardPortUsesIt()
    {
        const string soundcard = """
            NODECALL=W4RSW-7
            DIREWOLFPATH=C:\nowhere\direwolf.exe
            PORT
            PORTNUM=1
            ID=vhf
            TYPE=SOUNDCARD
            ENDPORT
            """;

        var config = _parser.Parse(soundcard);

        Assert.Contains(config.Diagnostics, d => d.Message.Contains("no file exists there"));

        // With no soundcard port the path is unused, so it is not a fault.
        var unused = _parser.Parse("NODECALL=W4RSW-7\nDIREWOLFPATH=C:\\nowhere\\direwolf.exe");

        Assert.DoesNotContain(unused.Diagnostics, d => d.Message.Contains("no file exists there"));
    }

    /// <summary>
    /// ARDOP carries Winlink on HF; the settings have to survive a save as well
    /// as a load, or a sysop's bandwidth and modem address are lost on the next
    /// start.
    /// </summary>
    [Fact]
    public void ArdopSettings_RoundTrip()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            ARDOPENABLED=1
            ARDOPCALL=GB7TST-10
            ARDOPHOST=192.168.1.20
            ARDOPCMDPORT=8525
            ARDOPDATAPORT=8526
            ARDOPBW=500
            ARDOPBUSYBLOCK=0
            """);

        Assert.True(config.ArdopEnabled);
        Assert.Equal("GB7TST-10", config.ArdopCallsign);
        Assert.Equal("192.168.1.20", config.ArdopHost);
        Assert.Equal(8525, config.ArdopCommandPort);
        Assert.Equal(8526, config.ArdopDataPort);
        Assert.Equal(500, config.ArdopBandwidth);
        Assert.False(config.ArdopBusyBlock);

        string saved = _parser.Serialize(config);
        Assert.Contains("ARDOPENABLED=1", saved);
        Assert.Contains("ARDOPCALL=GB7TST-10", saved);
        Assert.Contains("ARDOPBW=500", saved);

        var reloaded = _parser.Parse(saved);
        Assert.Equal(config.ArdopBandwidth, reloaded.ArdopBandwidth);
        Assert.Equal(config.ArdopCommandPort, reloaded.ArdopCommandPort);
        Assert.False(reloaded.ArdopBusyBlock);
    }

    /// <summary>
    /// The CMS relay is the one part of the gateway that talks to the internet,
    /// so its host, port, password and interval have to survive a restart. The
    /// password is the account's Winlink password, not the API access key.
    /// </summary>
    [Fact]
    public void CmsSettings_RoundTrip()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            WINLINKRMS=1
            CMSPASSWORD=secret-pass
            CMSHOST=cms.winlink.org
            CMSPORT=8772
            CMSPOLL=15
            """);

        Assert.True(config.WinlinkRmsEnabled);
        Assert.Equal("secret-pass", config.CmsPassword);
        Assert.Equal("cms.winlink.org", config.CmsHost);
        Assert.Equal(8772, config.CmsPort);
        Assert.Equal(15, config.CmsPollMinutes);

        string saved = _parser.Serialize(config);
        Assert.Contains("CMSPASSWORD=secret-pass", saved);
        Assert.Contains("CMSHOST=cms.winlink.org", saved);
        Assert.Contains("CMSPORT=8772", saved);
        Assert.Contains("CMSPOLL=15", saved);

        var reloaded = _parser.Parse(saved);
        Assert.Equal(config.CmsPassword, reloaded.CmsPassword);
        Assert.Equal(config.CmsPort, reloaded.CmsPort);
        Assert.Equal(config.CmsPollMinutes, reloaded.CmsPollMinutes);
    }

    [Fact]
    public void CmsPollWithoutAPassword_WarnsAndSaysWhatToSet()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            WINLINKRMS=1
            CMSPOLL=10
            """);

        Assert.Contains(config.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Warning
                && d.Message.Contains("CMSPASSWORD"));
    }

    [Fact]
    public void ArdopWithABandwidthTheModemCannotUse_IsAnError()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            ARDOPENABLED=1
            ARDOPCALL=GB7TST-10
            ARDOPBW=300
            ARDOPCMDPORT=8515
            ARDOPDATAPORT=8515
            """);

        Assert.Contains(config.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains("ARDOPCMDPORT"));
        Assert.Contains(config.Diagnostics,
            d => d.Message.Contains("ARDOPBW"));
    }

    [Fact]
    public void ArdopWithoutACallsign_SaysTheGatewayWillNotStart()
    {
        var config = _parser.Parse("NODECALL=GB7TST-7\nARDOPENABLED=1");

        Assert.Contains(config.Diagnostics,
            d => d.Message.Contains("ARDOPCALL is empty"));
    }

    // ------------------------------------------------- settings that must persist

    /// <summary>
    /// The Setup screens have always offered these three, but the parser had no
    /// directive for them: a change was accepted, Save wrote nothing, and the
    /// next start brought the old value back.
    /// </summary>
    [Fact]
    public void TheNodeSettingsAreReadFromTheFile()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            SYSOPPASSWORD=letmein
            CONNECTTEXT=Welcome to GB7TST\nMail is welcome after 22:00\n
            IDLETIMEOUTMINUTES=30
            """);

        Assert.Equal("letmein", config.SysopPassword);
        Assert.Equal("Welcome to GB7TST\nMail is welcome after 22:00\n", config.ConnectText);
        Assert.Equal(30, config.IdleTimeoutMinutes);
        Assert.DoesNotContain(config.AllDiagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void TheNodeSettingsSurviveASaveAndReload()
    {
        var config = _parser.Parse("NODECALL=GB7TST-7\n");

        config.SysopPassword = "a=b=c";
        config.ConnectText = "First line\n\nThird line\\end";
        config.IdleTimeoutMinutes = 45;

        string saved = _parser.Serialize(config);

        // One line each, so the file stays one directive per line.
        Assert.Contains("SYSOPPASSWORD=a=b=c", saved);
        Assert.Contains("CONNECTTEXT=First line\\n\\nThird line\\\\end", saved);
        Assert.Contains("IDLETIMEOUTMINUTES=45", saved);

        var reloaded = _parser.Parse(saved);

        Assert.Equal("a=b=c", reloaded.SysopPassword);
        Assert.Equal("First line\n\nThird line\\end", reloaded.ConnectText);
        Assert.Equal(45, reloaded.IdleTimeoutMinutes);
    }

    [Fact]
    public void AnEditedNodeSettingIsUpdatedWhereItStands()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            ; the operators' shared secret
            SYSOPPASSWORD=old
            IDLETIMEOUTMINUTES=15
            """);

        config.SysopPassword = "new";
        config.IdleTimeoutMinutes = 20;

        string saved = _parser.Serialize(config);

        Assert.Contains("SYSOPPASSWORD=new", saved);
        Assert.Contains("IDLETIMEOUTMINUTES=20", saved);

        // The comment above it stays, and no second copy of the line appears.
        Assert.Contains("; the operators' shared secret", saved);
        Assert.Equal(1, saved.Split('\n').Count(l => l.StartsWith("SYSOPPASSWORD=", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnIdleTimeoutThatIsNotANumberIsReportedAndIgnored()
    {
        var config = _parser.Parse("NODECALL=GB7TST-7\nIDLETIMEOUTMINUTES=soon\n");

        Assert.Equal(15, config.IdleTimeoutMinutes);
        Assert.Contains(config.AllDiagnostics, d => d.Message.Contains("IDLETIMEOUTMINUTES"));
    }

    [Fact]
    public void TheSysopPasswordIsHiddenInAnythingThatLeavesTheNode()
    {
        string text = "SYSOPPASSWORD=letmein\nCONNECTTEXT=hello\n";

        string redacted = QSPacket.Core.Node.SecretRedaction.Redact(text);

        Assert.DoesNotContain("letmein", redacted);
        Assert.Contains("SYSOPPASSWORD=(hidden)", redacted);
        Assert.Contains("CONNECTTEXT=hello", redacted);
    }
}
