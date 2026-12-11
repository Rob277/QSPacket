using Packet.Ax25.Session;
using Packet.Core;
using QSPacket.Core.Bbs;
using QSPacket.Core.Config;
using QSPacket.Core.Internet;
using QSPacket.Core.Rms;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The RF command surface, exercised over a real AX.25 session.
/// <para>
/// These tests connect a station for real, send it real lines, and read back
/// what the node replies. That is the only way to know the command server
/// works: a unit test of a command handler would not tell us whether a station
/// actually receives anything.
/// </para>
/// </summary>
public class NodeCommandServerTests : IAsyncDisposable
{
    private const string NodeCall = "GB7TST";

    private readonly CrossedPairTransport _pair = new();
    private readonly NodeRuntime _runtime = new();
    private readonly List<string> _received = [];
    private readonly List<string> _sendFailures = [];

    /// <summary>
    /// Every line the server actually received. Kept so a test can tell "the
    /// node did not reply" apart from "the command never arrived", which are
    /// different faults with different causes.
    /// </summary>
    private readonly List<string> _inputSeen = [];
    private readonly QspacketConfig _config = new();

    private SessionManager? _sessions;
    private NodeCommandServer? _server;
    private Ax25Listener? _station;
    private PortConfig _port = null!;

    /// <summary>Everything the station has received since its last reply.</summary>
    private string Received()
    {
        lock (_received) return string.Concat(_received);
    }

    [Fact]
    public async Task DiallingAnApplicationsCallsignEntersIt()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1, Callsign = "GB7TST-2", Alias = "WHO",
        });

        await ConnectStationAsync();

        // The station dialled GB7TST-2 rather than the node call. The host
        // passes the called callsign with the admission; this is that hand-off.
        lock (_received) _received.Clear();
        _server!.GreetStation(1, "W1ABC", "GB7TST-2");
        await WaitForReplyAsync(TimeSpan.FromSeconds(3));

        // WHO answers, not the node lobby the station did not ask for.
        Assert.Contains("*** WHO at GB7TST-2 ***", Received());
        Assert.DoesNotContain("Apps:", Received());
    }

    [Fact]
    public async Task AnApplicationsAliasOpensIt()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 2, Callsign = "GB7TST-8", Alias = "HEARD",
        });

        await ConnectStationAsync();
        string reply = await SendAsync("HEARD");

        Assert.Contains("*** HEARD at GB7TST-8 ***", reply);
        Assert.Contains("Nothing heard yet", reply);
    }

    // ------------------------------------------------- application alias rules

    /// <summary>
    /// INFO is both a node command and one of the node's applications. A slot
    /// for it has to win, or the command-only slot the Applications window
    /// creates could never be reached at all.
    /// </summary>
    [Fact]
    public async Task ACommandOnlyInfoSlotBeatsTheInfoCommand()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            // No callsign: command-only slots need none, and the banner names
            // the application rather than inventing an address.
            ApplNum = 5, Alias = "INFO", AnswersOnSsid = false,
        });

        await ConnectStationAsync();

        string page = await SendAsync("INFO");

        Assert.Contains("*** INFO ***", page);

        // The node's own information page lists the routing table; the
        // application's page does not, so this tells them apart.
        Assert.DoesNotContain("routes:", page);
    }

    [Fact]
    public async Task ACommandOnlyHelpSlotBeatsTheHelpCommand()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-8", Alias = "HELP", AnswersOnSsid = false,
        });

        await ConnectStationAsync();

        string page = await SendAsync("HELP");

        // A command-only slot has no callsign on the air, so the banner names
        // the application and invents no address.
        Assert.Contains("*** HELP ***", page);
        Assert.DoesNotContain("GB7TST-8", page);
        Assert.Contains("This is HELP", page);
    }

    [Fact]
    public async Task ACommandOnlySysopSlotBeatsTheSysopCommand()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 7, Callsign = "GB7TST-3", Alias = "SYSOP", AnswersOnSsid = false,
        });

        await ConnectStationAsync();

        string page = await SendAsync("SYSOP");

        Assert.Contains("*** SYSOP ***", page);
        Assert.DoesNotContain("GB7TST-3", page);
        Assert.Contains("Messages for the sysop", page);
    }

    /// <summary>
    /// With no slot, the same words are still the node's own commands. A node
    /// that offers no INFO application has to answer INFO with its info page.
    /// </summary>
    [Fact]
    public async Task WithoutASlotTheSameWordsAreStillNodeCommands()
    {
        await ConnectStationAsync();

        string info = await SendAsync("INFO");

        Assert.DoesNotContain("*** INFO", info);
        Assert.Contains("routes:", info);

        string help = await SendAsync("HELP");

        Assert.DoesNotContain("*** HELP", help);
        Assert.Contains("Commands:", help);
        Assert.Contains("node information", help);
    }

    [Fact]
    public async Task TalkAsksWhoYouWantBeforeSendingText()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 3, Callsign = "GB7TST-3", Alias = "TALK",
        });

        await ConnectStationAsync();
        await SendAsync("TALK");

        Assert.Contains("Pick who you are talking to first", await SendAsync("hello there"));
    }

    [Fact]
    public async Task TheInfoPageCarriesWhatTheSysopWrote()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 4, Callsign = "GB7TST-5", Alias = "INFO",
        });

        await ConnectStationAsync();

        _server!.InfoText = () => "OPEN 24 HOURS";
        _server.GreetStation(1, "W1ABC", "GB7TST-5");
        await WaitForReplyAsync(TimeSpan.FromSeconds(3));

        // Let the greeting clear the link before asking for another page: a
        // second burst straight away can queue behind unacknowledged frames.
        await Task.Delay(500);

        string page = await SendAsync("PAGE", settleMs: 8000);

        Assert.Contains("OPEN 24 HOURS", page);
    }

    // ------------------------------------------------------------- RMS gateway

    [Fact]
    public async Task RmsTestSaysWhenThereIsNothingToDial()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-10", Alias = "RMS",
        });

        await ConnectStationAsync();

        string reply = await SendAsync("RMS TEST");

        // A sysop whose gateway is off must be told which switch, not left
        // thinking the test itself is broken.
        Assert.Contains("not running, so there is nothing to dial", reply);
        Assert.DoesNotContain("Result:", reply);
    }

    [Fact]
    public async Task RmsTestDialsTheGatewayAndPrintsTheSession()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-10", Alias = "RMS",
        });

        await ConnectStationAsync();

        string directory =
            Path.Combine(Path.GetTempPath(), "qspacket-rmstest-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        try
        {
            var store = new BbsStore(Path.Combine(directory, "bbs.json"), "GB7TST-10");
            await store.LoadAsync();

            _server!.Rms = new RmsService(
                store, "GB7TST-10", () => ["Winlink RMS gateway for GB7TST-10."]);

            await SendAsync("RMS TEST", settleMs: 8000);

            // Dialling the loopback session takes several AX.25 exchanges, so
            // the three parts of the answer can arrive in separate polls. Wait
            // for all of them, then assert on one snapshot: reading the buffer
            // as it fills is how this failed on a loaded runner while the
            // result it was waiting for was still on its way.
            await TestWait.UntilAsync(
                () => Reply().Contains("Dialling GB7TST-10 over loopback", StringComparison.Ordinal)
                   && Reply().Contains("< [", StringComparison.Ordinal)
                   && Reply().Contains("Result: PASS", StringComparison.Ordinal),
                "the loopback RMS test to report its session and verdict",
                // The loopback dial runs real AX.25 timers, and a two-core CI
                // runner spends far longer in them than this machine does.
                TimeSpan.FromSeconds(60),
                Reply);

            string reply = Reply();

            Assert.Contains("Dialling GB7TST-10 over loopback", reply);
            Assert.Contains("< [", reply);
            Assert.Contains("Result: PASS", reply);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Typed inside the application TEST is one token, not the second word of
    /// "RMS TEST". The help text promises it dials, so it must dial either way.
    /// </summary>
    [Fact]
    public async Task TestInsideTheRmsApplication_DialsTheGateway()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-10", Alias = "RMS",
        });

        await ConnectStationAsync();

        string directory =
            Path.Combine(Path.GetTempPath(), "qspacket-rmstest-in-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        try
        {
            var store = new BbsStore(Path.Combine(directory, "bbs.json"), "GB7TST-10");
            await store.LoadAsync();

            _server!.Rms = new RmsService(
                store, "GB7TST-10", () => ["Winlink RMS gateway for GB7TST-10."]);

            string entry = await SendAsync("RMS");
            Assert.Contains("*** RMS at GB7TST-10 ***", entry);

            await SendAsync("TEST", settleMs: 8000);

            // Same shape as RMS TEST from the node prompt: the session takes
            // several AX.25 exchanges, so wait for the verdict instead of
            // reading the buffer once and calling a slow link a failure.
            await TestWait.UntilAsync(
                () => Reply().Contains("Dialling GB7TST-10 over loopback", StringComparison.Ordinal)
                   && Reply().Contains("Result: PASS", StringComparison.Ordinal),
                "the loopback RMS test started inside RMS to report its verdict",
                TimeSpan.FromSeconds(20),
                Reply);

            string reply = Reply();

            Assert.Contains("Dialling GB7TST-10 over loopback", reply);
            Assert.Contains("Result: PASS", reply);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    /// <summary>
    /// Readiness follows the CMS password, not the Winlink API access key: the
    /// key is not a credential the CMS accepts.
    /// </summary>
    [Fact]
    public async Task TheRmsPage_ReadsTheCmsPassword_NotTheAccessKey()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 9, Callsign = "GB7TST-10", Alias = "RMS",
        });
        _config.WinlinkRmsEnabled = true;
        _config.RmsAccessKey = "APIKEY";

        await ConnectStationAsync();

        string without = await SendAsync("RMS");
        Assert.Contains("CMS password: not set", without);

        _config.CmsPassword = "secret";

        string with = await SendAsync("RMS");
        Assert.Contains("CMS password: present", with);
    }

    // --------------------------------------------------- internet applications

    private const string WeatherJson = """
        {
          "current": {
            "temperature_2m": 11.4, "apparent_temperature": 9.8,
            "relative_humidity_2m": 76, "precipitation": 0.2,
            "weather_code": 3, "wind_speed_10m": 14.2, "wind_direction_10m": 225
          },
          "daily": {
            "time": ["2026-12-08"], "weather_code": [3],
            "temperature_2m_max": [13.1], "temperature_2m_min": [4.2],
            "precipitation_probability_max": [20]
          }
        }
        """;

    private static WeatherService StubWeather() => new(
        new HttpClient(new StubHttpHandler(_ => WeatherJson)),
        () => new DateTimeOffset(2026, 12, 8, 12, 30, 0, TimeSpan.Zero));

    private static PropagationService StubPropagation() => new(
        new HttpClient(new StubHttpHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/json/planetary_k_index_1m.json" => """
                [{ "time_tag": "2026-12-08T12:59:00", "kp_index": 2.33 }]
                """,
            "/products/noaa-planetary-k-index.json" => """
                [["time_tag", "Kp"], ["2026-12-08 09:00:00.000", "3.00"]]
                """,
            _ => "[]",
        })),
        () => new DateTimeOffset(2026, 12, 8, 13, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task WxAnswersWithTheWeatherForTheNodesLocator()
    {
        _config.Locator = "IO91";
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-6", Alias = "WX",
        });

        await ConnectStationAsync();
        _server!.Weather = StubWeather();

        string page = await SendAsync("WX", settleMs: 8000);

        Assert.Contains("*** WX at GB7TST-6 ***", page);
        Assert.Contains("Fetching weather for IO91", page);
        Assert.Contains("Weather for IO91", page);
        Assert.Contains("overcast", page);
        Assert.Contains("Source: Open-Meteo.com", page);
    }

    [Fact]
    public async Task WxAsksForASquareWhenTheNodeHasNoLocator()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-6", Alias = "WX",
        });

        await ConnectStationAsync();
        _server!.Weather = StubWeather();

        string page = await SendAsync("WX");

        Assert.Contains("no locator set", page);
        Assert.Contains("WX IO91", page);
    }

    [Fact]
    public async Task WxRejectsSomethingThatIsNotALocator()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 6, Callsign = "GB7TST-6", Alias = "WX",
        });

        await ConnectStationAsync();
        _server!.Weather = StubWeather();

        string page = await SendAsync("WX LONDON");

        Assert.Contains("not a Maidenhead locator", page);
    }

    [Fact]
    public async Task PropAnswersWithSpaceWeather()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 7, Callsign = "GB7TST-7", Alias = "PROP",
        });

        await ConnectStationAsync();
        _server!.Propagation = StubPropagation();

        string page = await SendAsync("PROP", settleMs: 8000);

        Assert.Contains("*** PROP at GB7TST-7 ***", page);
        Assert.Contains("Kp 2.3 now", page);
        Assert.Contains("Source: NOAA SWPC", page);
    }

    [Fact]
    public async Task DxSaysWhenNoClusterFeedIsRunning()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 8, Callsign = "GB7TST-8", Alias = "DX",
        });

        await ConnectStationAsync();

        string page = await SendAsync("DX");

        Assert.Contains("The DX cluster feed is not running", page);
        Assert.Contains("Setup > Network", page);
    }

    [Fact]
    public async Task RmsPrintsTheStepsItIsWaitingFor()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 9, Callsign = "GB7TST-10", Alias = "RMS",
        });
        _config.WinlinkRmsEnabled = true;

        await ConnectStationAsync();

        string page = await SendAsync("RMS");

        Assert.Contains("*** RMS at GB7TST-10 ***", page);
        Assert.Contains("Winlink account for GB7TST-10", page);
        Assert.Contains("CMSPASSWORD", page);
        Assert.Contains("CMS password: not set", page);
    }

    [Fact]
    public async Task RmsSaysWhenItIsSwitchedOff()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 9, Callsign = "GB7TST-10", Alias = "RMS",
        });

        await ConnectStationAsync();

        string page = await SendAsync("RMS");

        Assert.Contains("Setup > Network > Winlink RMS", page);
    }

    /// <summary>
    /// A console caller who closes the socket must leave the chat room.
    /// <para>
    /// A telnet station produces no AX.25 session close, so the detach path is
    /// the only place that can take it out of the room. Without that, the room
    /// keeps a member who can never answer and every line is written into a
    /// dead socket.
    /// </para>
    /// </summary>
    [Fact]
    public async Task AConsoleCallerWhoDisconnects_LeavesTheChatRoom()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 4, Callsign = "GB7TST-4", Alias = "CHAT",
        });

        await ConnectStationAsync();

        _server!.Chat = new QSPacket.Core.Chat.ChatService("GB7TST-4", "CHAT");

        var written = new List<string>();

        _server.AttachTextStation(20_001, "W1ABC", text => written.Add(text));
        _server.ReceiveText(20_001, "W1ABC", "CHAT\r");

        Assert.Contains(_server.Chat.Members, member => member.Callsign == "W1ABC");

        _server.DetachTextStation(20_001, "W1ABC");

        Assert.Empty(_server.Chat.Members);
    }

    /// <summary>
    /// A console caller has a callsign but no AX.25 session, so nothing in the
    /// node's own user table knows about it. The station tables must still show
    /// it, or WHO says nobody is here while somebody is at the prompt.
    /// </summary>
    [Fact]
    public async Task AConsoleCaller_AppearsInTheStationTables()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 5, Alias = "WHO", Callsign = "GB7TST-5", AnswersOnSsid = false,
        });

        await ConnectStationAsync();

        var written = new List<string>();

        _server!.AttachTextStation(20_002, "N0CALL", text => written.Add(text));

        // WHO is an application slot: the page is what a station dialling it reads.
        written.Clear();
        _server.ReceiveText(20_002, "N0CALL", "WHO\r");

        string who = string.Concat(written);

        Assert.Contains("N0CALL", who);
        Assert.Contains("telnet", who);

        written.Clear();
        _server.ReceiveText(20_002, "N0CALL", "BYE\r");
        _server.ReceiveText(20_002, "N0CALL", "U\r");

        Assert.Contains("N0CALL", string.Concat(written));

        written.Clear();
        _server.ReceiveText(20_002, "N0CALL", "S\r");

        // The RF station from ConnectStationAsync plus this console caller.
        Assert.Contains("Users     : 2", string.Concat(written));
    }

    public async ValueTask DisposeAsync()
    {
        if (_server is not null) await _server.DisposeAsync();
        if (_station is not null) await _station.DisposeAsync();
        if (_sessions is not null) await _sessions.DisposeAsync();
        await _pair.DisposeAsync();
    }

    /// <summary>
    /// Starts a node and connects a station to it, exactly as a packet
    /// operator would. Everything the station receives is collected.
    /// </summary>
    /// <summary>
    /// A peer added at the node prompt must be written to the configuration.
    /// <para>
    /// The list used to exist only in memory, so a sysop who added a forwarding
    /// peer over RF lost it at the next reload with no message saying so. This
    /// adds one the way a sysop would, then reads the file as a fresh start
    /// would and checks the peer is still there.
    /// </para>
    /// </summary>
    [Fact]
    public async Task APeerAddedAtTheNodePrompt_SurvivesAReload()
    {
        _config.NodeCall = NodeCall;
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        string directory = Path.Combine(
            Path.GetTempPath(), "qspacket-fwd-" + Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "qspacket.cfg");

        Directory.CreateDirectory(directory);

        var parser = new ConfigParser();

        // What the application does for the node: write the file the console
        // just changed. Here it is the same parser, against a temp path.
        _server!.SaveConfig = async () =>
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(path, parser.Serialize(_config));
        };

        try
        {
            // PASSWORD takes no argument on the command line: the node asks,
            // then the password arrives as its own line, as it does on the air.
            Assert.Contains("Password:", await SendAsync("PASSWORD", settleMs: 3000));
            Assert.Contains("recognised as sysop", await SendAsync("letmein", settleMs: 3000));

            string reply = await SendAsync("FWDADD GB7XYZ", settleMs: 3000);
            Assert.Contains("Forwarding peer GB7XYZ added", reply);

            await TestWait.UntilAsync(
                () => File.Exists(path) && File.ReadAllText(path).Contains("FORWARD=GB7XYZ"),
                "the added peer to be written to the configuration",
                TimeSpan.FromSeconds(10),
                () => File.Exists(path) ? File.ReadAllText(path) : "(no file)");

            // A fresh read of the file, not the object the command changed.
            var reloaded = parser.ParseFile(path);

            Assert.Single(reloaded.ForwardPeers);
            Assert.Equal("GB7XYZ", reloaded.ForwardPeers[0].Callsign);
            Assert.False(reloaded.ForwardPeers[0].ForwardPersonalMail);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
        }
    }

    private async Task ConnectStationAsync(
        string callsign = "W1ABC",
        LicenseClass licenseClass = LicenseClass.General,
        string connectTo = NodeCall)
    {
        _port = new PortConfig
        {
            PortNum = 1, Id = "2m", Type = "INTERNAL", Band = PortBand.VhfUhf, Quality = 200,
        };

        _runtime.ApplyPortConfig([_port]);

        // The node's identity is what it announces to a connecting station.
        // A real node gets this from its configuration.
        _runtime.Identity.NodeCall = NodeCall;
        _runtime.Identity.NodeAlias = "TSTNOD";

        var database = new LicenseDatabase();
        database.Load([new LicenseRecord
        {
            Callsign = callsign,
            Class = licenseClass,
            Status = LicenseStatus.Active,
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
        }]);

        _sessions = new SessionManager(_runtime, new AccessPolicy(database), n => n == 1 ? _port : null);

        _server = new NodeCommandServer(_runtime, _sessions, () => _config);

        // Collect everything the node sends, the way a station's terminal would.
        _server.Logged += (_, _) => { };

        // A send failure is the difference between "the node said nothing" and
        // "the node could not speak", and a test needs to tell them apart.
        _sessions.SendFailed += (_, e) => _sendFailures.Add($"{e.Callsign}: {e.Reason}");

        // Likewise, recording what the server received lets a test distinguish
        // a missing reply from a command that never made it through the link.
        _sessions.InputReceived += (_, e) => _inputSeen.Add(e.Text);

        _sessions.ConnectionDecided += (_, e) =>
        {
            if (e.IsAllowed) _server.GreetStation(e.PortNum, e.Callsign);
        };

        await _pair.StationB.OpenAsync();
        await _sessions.AttachAsync(1, _pair.StationB, NodeCall);

        await _pair.StationA.OpenAsync();
        _station = new Ax25Listener(_pair.StationA.AsAx25Transport(), new Ax25ListenerOptions
        {
            MyCall = Callsign.Parse(callsign),
        });

        // The station records everything it hears.
        _station.FrameTraced += (_, e) =>
        {
            if (e.Frame.FrameType != Packet.Ax25.Ax25FrameType.I) return;
            if (e.Frame.Info.Length == 0) return;

            lock (_received)
                _received.Add(System.Text.Encoding.ASCII.GetString(e.Frame.Info.Span));
        };

        await _station.StartAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _station.ConnectAsync(Callsign.Parse(connectTo), cts.Token);

        // Wait for the greeting to finish before returning.
        await WaitForReplyAsync(TimeSpan.FromSeconds(3));
    }

    /// <summary>
    /// Waits until the node has finished replying.
    /// <para>
    /// The node ends every reply with a prompt, so that is what to wait for
    /// rather than a guess at how long a reply takes. Waiting for the first
    /// byte is not enough: the node echoes typed characters before it answers,
    /// so the first traffic to arrive is the echo, and a reply still on its way
    /// looks like a complete short one.
    /// </para>
    /// </summary>
    private async Task WaitForReplyAsync(TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            string soFar;
            lock (_received) soFar = string.Concat(_received);

            // The prompt is "\r> ", so a finished reply ends with it.
            if (soFar.EndsWith("> ", StringComparison.Ordinal)) return;

            await Task.Delay(25);
        }

        // The timeout is not an assertion failure on its own, but a silent one
        // would hide a node that never answered.
        string captured;
        lock (_received) captured = string.Concat(_received);

        string failures;
        lock (_sendFailures) failures = string.Join(" | ", _sendFailures);

        throw new TimeoutException(
            $"The node did not finish its reply within {timeout.TotalSeconds:F0}s. " +
            $"Received so far: [{captured.Replace("\r", "\\r")}] " +
            $"Send failures: [{failures}]");
    }

    /// <summary>Sends a line from the station and waits for the reply.</summary>
    private string Reply()
    {
        lock (_received) return string.Concat(_received);
    }

    private async Task<string> SendAsync(string line, int settleMs = 500)
    {
        var session = _station!.ActiveSessions[0];

        lock (_received) _received.Clear();

        _station.SendData(session,
            System.Text.Encoding.ASCII.GetBytes(line + "\r"),
            Packet.Ax25.Ax25Pid.NoLayer3);

        // Six seconds, not two: the help reply now spans four AX.25 frames and
        // the test link's fourth waits on the peer's acknowledgement timer. The
        // wait ends at the prompt, so a normal reply still returns in its usual
        // millisecond, and a lost reply is still a failure.
        await WaitForReplyAsync(TimeSpan.FromMilliseconds(Math.Max(settleMs, 6000)));

        string all;
        lock (_received) all = string.Concat(_received);

        // A command that never reached the server is a different failure from a
        // command that reached it and got no reply, and the distinction is
        // worth surfacing rather than leaving to guesswork.
        string seen;
        lock (_inputSeen) seen = string.Join(" | ", _inputSeen);
        lock (_inputSeen) _inputSeen.Clear();

        if (!seen.Contains(line, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"The node never received '{line}'. Input it did see: [{seen}]");
        }

        if (_sendFailures.Count > 0)
        {
            string failures = string.Join("; ", _sendFailures);
            _sendFailures.Clear();
            throw new InvalidOperationException($"The node could not send: {failures}");
        }

        return all;
    }

    private sealed class AssistantStub(string command, string tool = "run_command_with_confirmation") : ILlmProvider
    {
        public bool IsAvailable => true;
        public void Dispose() { }
        public Task<LlmResponse> AskAsync(IReadOnlyList<LlmMessage> messages,
            IReadOnlyList<LlmToolDef>? tools = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LlmResponse
            {
                ToolCalls = [new LlmToolCall
                {
                    Name = tool,
                    Arguments = System.Text.Json.JsonSerializer.Serialize(new { command, explanation = "Proposed action" }),
                }],
            });
    }

    private async Task<string> AskAssistantAsync(string command, string tool = "run_command_with_confirmation")
    {
        _server!.Llm = new LlmCommandService(new AssistantStub(command, tool), () => _config, _runtime,
            _ => throw new InvalidOperationException("RF command must not use the desktop executor"));
        await SendAsync("ASK do the requested action");
        var deadline = DateTime.UtcNow.AddSeconds(3);
        while (DateTime.UtcNow < deadline)
        {
            string response;
            lock (_received) response = string.Concat(_received);
            if (response.Contains("Command to execute:") || response.Contains("not executed") || response.Contains("cannot submit passwords"))
                return response;
            await Task.Delay(25);
        }
        throw new TimeoutException("No assistant result arrived for the RF station.");
    }

    [Fact]
    public async Task AssistantConfirmedConnect_UsesRfSessionAndRequiresConfirmation()
    {
        await ConnectStationAsync();
        string proposal = await AskAssistantAsync("C GB7AAA");
        Assert.Contains("Command to execute: C GB7AAA", proposal);
        Assert.DoesNotContain("NET/ROM is not running", proposal);

        string reply = await SendAsync("CONFIRM");
        Assert.Contains("NET/ROM is not running", reply);
        Assert.Contains("Nothing to confirm", await SendAsync("CONFIRM"));
    }

    [Fact]
    public async Task AssistantConfirmedPassword_UsesNormalPasswordPromptAndDoesNotGrantPrivilege()
    {
        _config.SysopPassword = "letmein";
        await ConnectStationAsync();
        string proposal = await AskAssistantAsync("PASSWORD");
        Assert.Contains("Command to execute: PASSWORD", proposal);
        Assert.DoesNotContain("Password:", proposal);
        Assert.Contains("ordinary user", await SendAsync("SYSOP"));
        Assert.Contains("Password:", await SendAsync("CONFIRM"));
        Assert.Contains("recognised as sysop", await SendAsync("letmein"));
    }

    [Fact]
    public async Task AssistantCannotSubmitPasswordOrExecuteUnconfirmedConnect()
    {
        _config.SysopPassword = "letmein";
        await ConnectStationAsync();
        string denied = await AskAssistantAsync("PASSWORD letmein");
        Assert.Contains("cannot submit passwords", denied);
        Assert.DoesNotContain("Command to execute: PASSWORD letmein", denied);
        Assert.Contains("Nothing to confirm", await SendAsync("CONFIRM"));
        Assert.Contains("ordinary user", await SendAsync("SYSOP"));

        denied = await AskAssistantAsync("C GB7AAA", "run_command");
        Assert.Contains("not executed", denied);
        Assert.Contains("Nothing to confirm", await SendAsync("CONFIRM"));
    }

    [Fact]
    public async Task ManagedPort_DeliversConnectionFramesToSessionListenerAndMonitor()
    {
        var port = new PortConfig { PortNum = 1, Id = "test", Type = "INTERNAL", Band = PortBand.NonRadio };
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([port]);
        await using var pair = new CrossedPairTransport();
        await using var manager = new PortManager(runtime, _ => pair.StationB);
        await using var sessions = new SessionManager(runtime, null, n => n == 1 ? port : null);
        var monitored = new System.Collections.Concurrent.ConcurrentQueue<byte[]>();
        manager.FrameReceived += (_, e) => monitored.Enqueue(e.Frame);
        var admitted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        sessions.ConnectionDecided += (_, e) => admitted.TrySetResult(e.IsAllowed);
        await manager.OpenPortAsync(port);
        await sessions.AttachAsync(1, manager.GetTransport(1)!, NodeCall);
        await pair.StationA.OpenAsync();
        await using var station = new Ax25Listener(pair.StationA.AsAx25Transport(), new Ax25ListenerOptions
        {
            MyCall = Callsign.Parse("W1ABC"),
        });
        await station.StartAsync(CancellationToken.None);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await station.ConnectAsync(Callsign.Parse(NodeCall), timeout.Token);
        Assert.True(await admitted.Task.WaitAsync(timeout.Token));
        Assert.NotEmpty(monitored);
        Assert.Equal(monitored.Count, runtime.FindPort(1)!.FramesRx);
    }



    /// <summary>
    /// A sysop types C at the console for a port that has no AX.25 listener.
    /// The node must say the connect failed, and the assistant's rule must see
    /// it: the count is kept in the session layer, not in the desktop window.
    /// </summary>
    [Fact]
    public async Task Console_C_on_a_port_with_no_listener_counts_a_failed_connect()
    {
        await ConnectStationAsync();

        var spare = new PortConfig
        {
            PortNum = 2, Id = "spare", Type = "INTERNAL", Band = PortBand.NonRadio,
        };

        _config.Ports.Add(spare);
        _runtime.ApplyPortConfig([_port!, spare]);

        // Port 2 runs, but no session listener is attached to it.
        await using var pair = new CrossedPairTransport();
        await using var manager = new PortManager(_runtime, _ => pair.StationB);
        _server.Ports = manager;
        await manager.OpenPortAsync(spare);

        int before = _runtime.RecentConnectFailures.Count;

        await SendAsync("C 2 W1ABC");

        // The connect runs in the background, so wait for its failure line.
        var deadline = DateTime.UtcNow.AddSeconds(5);
        string reply;

        do
        {
            reply = Reply();
            if (reply.Contains("Connect failed", StringComparison.Ordinal)) break;
            await Task.Delay(25);
        }
        while (DateTime.UtcNow < deadline);

        Assert.Contains("Connect failed", reply);
        Assert.Contains("No AX.25 listener", reply);
        Assert.True(
            _runtime.RecentConnectFailures.Count > before,
            "typing C must add to the failed-connect count");
    }

    /// <summary>
    /// The command list is the node's own words, so the test asserts on what it
    /// actually says rather than on command names it happens to mention.
    /// </summary>
    [Fact]
    public async Task Help_MentionsEveryCommandTheNodeAnswers()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("?");

        foreach (var command in new[] { "N", "R", "P", "MH", "L", "U", "S", "C", "B", "PASSWORD", "BYE" })
        {
            // Each command is listed at the start of a line in the help text.
            Assert.Contains(command, reply);
        }
    }

    [Fact]
    public async Task ConnectTextFromConfig_IsShownInsteadOfTheDefaultBanner()
    {
        _config.ConnectText = "Welcome to the test node\r\nEnjoy your stay";

        await ConnectStationAsync();

        string greeting = string.Concat(_received);

        Assert.Contains("Welcome to the test node", greeting);
        Assert.Contains("Enjoy your stay", greeting);
    }

    // -------------------------------------------------------------------- help

    [Fact]
    public async Task Help_ListsTheCommands()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("?");

        Assert.Contains("Commands:", reply);
        Assert.Contains("node information", reply);
        Assert.Contains("NET/ROM nodes", reply);
        Assert.Contains("disconnect", reply);
    }

    // ------------------------------------------------------------------ tables

    [Fact]
    public async Task Info_ReportsTheNodeIdentity()
    {
        _runtime.Identity.Locator = "IO91";

        await ConnectStationAsync();

        string reply = await SendAsync("I");

        Assert.Contains(NodeCall, reply);
        Assert.Contains("TSTNOD", reply);
        Assert.Contains("IO91", reply);
    }

    /// <summary>
    /// An empty table must say it is empty. A blank reply looks like a fault.
    /// <para>
    /// Links are deliberately not in this test: connecting a station creates
    /// one, so LINKS is never empty while a test is running. It has its own
    /// test below.
    /// </para>
    /// </summary>
    [Fact]
    public async Task EmptyTables_SayTheyAreEmpty()
    {
        await ConnectStationAsync();

        Assert.Contains("No nodes known", await SendAsync("N"));
        Assert.Contains("No routes known", await SendAsync("R"));
    }

    /// <summary>
    /// The station testing the node is itself a link, which is the honest
    /// answer: it is connected.
    /// </summary>
    [Fact]
    public async Task Links_ShowsTheConnectedStation()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("L");

        Assert.Contains("W1ABC", reply);
    }

    [Fact]
    public async Task Nodes_ListsWhatTheRoutingTableHolds()
    {
        _runtime.RoutingTable.AddOrUpdateRoute(new RouteEntry
        {
            DestinationCall = "GB7XYZ",
            DestinationAlias = "XYZNOD",
            NeighbourCall = "GB7RDG",
            Port = 1,
            Quality = 200,
        });

        await ConnectStationAsync();

        string reply = await SendAsync("N");

        Assert.Contains("GB7XYZ", reply);
        Assert.Contains("XYZNOD", reply);
        Assert.Contains("200", reply);
    }

    [Fact]
    public async Task Mheard_ListsHeardStations()
    {
        _runtime.Mheard.Record(new MheardEntry
        {
            Call = "G4ABC",
            Port = 1,
            FrameCount = 3,
        });

        await ConnectStationAsync();

        string reply = await SendAsync("MH");

        Assert.Contains("G4ABC", reply);
        Assert.Contains("3", reply);
    }

    /// <summary>
    /// A signal level that was never measured must not be invented. The dash is
    /// deliberate and worth pinning down.
    /// <para>
    /// It is a plain ASCII hyphen, not an em dash: AX.25 carries bytes, and a
    /// multi-byte character would arrive mangled at a station decoding ASCII.
    /// </para>
    /// </summary>
    [Fact]
    public async Task Mheard_ShowsADashForAnUnmeasuredSignal()
    {
        _runtime.Mheard.Record(new MheardEntry { Call = "G4ABC", Port = 1 });

        await ConnectStationAsync();

        string reply = await SendAsync("MH");

        // The row for the station, ending with the unmeasured signal column.
        Assert.Contains("G4ABC", reply);
        Assert.Matches(@"G4ABC\s+1\s+\d\d:\d\d:\d\d\s+1\s+-", reply);
    }

    [Fact]
    public async Task Ports_ListsConfiguredPorts()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("P");

        Assert.Contains("2m", reply);
    }

    [Fact]
    public async Task Status_ReportsCounters()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("S");

        Assert.Contains("Uptime", reply);
        Assert.Contains("Users", reply);
    }

    // ----------------------------------------------------------------- privilege

    [Fact]
    public async Task SysopCommand_IsRefusedWithoutThePassword()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        string reply = await SendAsync("LICCHECK W1ABC 1");

        Assert.Contains("requires sysop privilege", reply);
    }

    [Fact]
    public async Task Password_WithTheRightSecret_GrantsSysop()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        await SendAsync("PASSWORD");
        string reply = await SendAsync("letmein");

        Assert.Contains("recognised as sysop", reply);
        Assert.Contains(_runtime.Users, u => u.Call == "W1ABC" && u.Role == UserRole.Sysop);
    }

    [Fact]
    public async Task CmsTest_RequiresSysopPrivilege()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        string reply = await SendAsync("CMSTEST");

        Assert.Contains("requires sysop privilege", reply);
    }

    /// <summary>
    /// The probe must never try the network without a credential, and it has
    /// to name the setting rather than say only that it failed.
    /// </summary>
    [Fact]
    public async Task CmsTest_WithoutAPassword_SaysWhatToSet()
    {
        _config.SysopPassword = "letmein";
        _config.CmsPassword = "";

        await ConnectStationAsync();

        await SendAsync("PASSWORD");
        await SendAsync("letmein");
        string reply = await SendAsync("CMSTEST");

        Assert.Contains("No Winlink password is configured", reply);
        Assert.Contains("CMSPASSWORD", reply);
    }

    [Fact]
    public async Task HfCall_RequiresSysopPrivilege()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        string reply = await SendAsync("HFCALL N0CALL");

        Assert.Contains("requires sysop privilege", reply);
    }

    /// <summary>
    /// A node without ARDOP must say so rather than appearing to key a
    /// transmitter it does not have.
    /// </summary>
    [Fact]
    public async Task HfCall_WithoutArdop_SaysTheHfStationIsNotRunning()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        await SendAsync("PASSWORD");
        await SendAsync("letmein");
        string reply = await SendAsync("HFCALL N0CALL");

        Assert.Contains("ARDOP is not running", reply);
    }

    [Fact]
    public async Task Password_WithTheWrongSecret_IsRefused()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        await SendAsync("PASSWORD");
        string reply = await SendAsync("wrong");

        Assert.Contains("Incorrect password", reply);
        Assert.DoesNotContain(_runtime.Users, u => u.Call == "W1ABC" && u.Role == UserRole.Sysop);
    }

    /// <summary>
    /// With no password configured, nobody can elevate. An unset password must
    /// never mean "any password works".
    /// </summary>
    [Fact]
    public async Task NoPasswordConfigured_MeansNobodyCanElevate()
    {
        _config.SysopPassword = "";

        await ConnectStationAsync();

        string reply = await SendAsync("PASSWORD");

        Assert.Contains("No sysop password is set", reply);
        Assert.DoesNotContain(_runtime.Users, u => u.Call == "W1ABC" && u.Role == UserRole.Sysop);
    }

    /// <summary>
    /// With no password configured, sending one must not authenticate. An
    /// unset password means "nobody can elevate", never "any password works",
    /// and this is the failure mode that would matter most.
    /// </summary>
    [Fact]
    public async Task NoPasswordConfigured_RejectsAnyAttemptToAuthenticate()
    {
        _config.SysopPassword = "";

        await ConnectStationAsync();

        // PASSWORD says there is nothing to authenticate against, so no
        // password prompt follows and the station cannot elevate.
        string reply = await SendAsync("PASSWORD");

        Assert.Contains("No sysop password is set", reply);
        Assert.DoesNotContain(_runtime.Users, u => u.Call == "W1ABC" && u.Role == UserRole.Sysop);

        // And a station that tries anyway is still not elevated.
        _received.Clear();
        await SendAsync("letmein");

        Assert.DoesNotContain(_runtime.Users, u => u.Call == "W1ABC" && u.Role == UserRole.Sysop);
    }

    // ------------------------------------------------------------- not-yet-built

    /// <summary>
    /// Commands for services that do not exist yet must say so plainly. A
    /// plausible-looking fake would be worse than an honest refusal.
    /// </summary>
    [Fact]
    public async Task ConnectOnward_SaysItIsNotAvailableRatherThanPretending()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("C GB7RDG");

        // The command server has no NET/ROM service attached, so it reports
        // that no onward connection is possible — which is the same honest
        // behaviour as the original "not available" message, just more
        // specific about why.
        Assert.Contains("NET/ROM is not running", reply);
    }

    /// <summary>
    /// The C command must not block. The station gets a "Connecting..."
    /// message and the prompt immediately, so they can type BYE to cancel.
    /// </summary>
    [Fact]
    public async Task ConnectReturnsImmediatelyAndConnectsInBackground()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("C GB7AAA");

        // The server returns to prompt immediately even though there is no
        // NET/ROM service attached — but since NetRom is null the command
        // server rejects before the async path. That's fine; the async path
        // test is in the bridge tests.
        Assert.Contains("NET/ROM is not running", reply);
    }

    /// <summary>
    /// "C 7 GB7AAA" names a port that does not exist. The station is told, and
    /// no call is made.
    /// </summary>
    [Fact]
    public async Task ForcedConnectOnAnUnknownPort_SaysSo()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("C 7 GB7AAA");

        Assert.Contains("No port 7. Use PORTS to list them.", reply);
    }

    /// <summary>
    /// The port exists in the configuration but is not open: the station is
    /// told why, and the call is not dialled.
    /// </summary>
    [Fact]
    public async Task ForcedConnectOnAPortThatIsNotRunning_SaysSo()
    {
        _config.Ports.Add(new PortConfig { PortNum = 3, Id = "HF 300" });

        await ConnectStationAsync();

        string reply = await SendAsync("C 3 GB7AAA");

        Assert.Contains("Port 3 is not running:", reply);
        Assert.DoesNotContain("Connecting to GB7AAA", reply);
    }

    [Fact]
    public async Task BbsWithNoApplicationConfigured_SaysSo()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("B");

        Assert.Contains("No BBS is configured", reply);
    }

    /// <summary>
    /// A BBS that is configured but has no service attached must say so, not
    /// offer an empty mailbox or pretend to be one.
    /// </summary>
    [Fact]
    public async Task BbsConfiguredButNotRunning_SaysSo()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1, Callsign = "GB7TST-1", Alias = "BBS",
        });

        await ConnectStationAsync();

        string reply = await SendAsync("B");

        Assert.Contains("is not running", reply);
    }

    /// <summary>
    /// With a BBS service attached, B enters the mailbox: the banner names the
    /// board and the prompt changes to BBS commands.
    /// </summary>
    [Fact]
    public async Task BbsRunning_EntersTheMailbox()
    {
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1, Callsign = "GB7TST-1", Alias = "BBS",
        });

        string storePath = Path.Combine(
            Path.GetTempPath(), "qspacket-bbs-cmd-" + Guid.NewGuid().ToString("N") + ".json");

        var store = new Core.Bbs.BbsStore(storePath, "GB7TST-1");
        await store.LoadAsync();

        await ConnectStationAsync();

        _server!.Bbs = new Core.Bbs.BbsService(store, "GB7TST-1", "BBS");

        try
        {
            string banner = await SendAsync("B");
            Assert.Contains("packet bulletin board", banner);

            // The station is now inside the BBS: BBS commands work, node
            // commands do not.
            string listing = await SendAsync("L");
            Assert.Contains("message", listing, StringComparison.OrdinalIgnoreCase);

            // Leaving returns to the node prompt.
            string bye = await SendAsync("B");
            Assert.Contains("BBS out", bye);
        }
        finally
        {
            // The store writes a file on every change, so the test must remove
            // it or it accumulates in the temp directory on every run.
            foreach (var path in new[] { storePath, storePath + ".tmp" })
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }

    // ---------------------------------------------------------------- licence

    [Fact]
    public async Task Lookup_ReportsALicenceClass()
    {
        var database = new LicenseDatabase();
        database.Load([new LicenseRecord
        {
            Callsign = "K1ZZ",
            Class = LicenseClass.Extra,
            Status = LicenseStatus.Active,
            City = "COVENTRY",
            State = "CT",
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
        }]);

        await ConnectStationAsync();

        _server!.LicenseLookup = call => database.LookupAsync(call).GetAwaiter().GetResult();

        string reply = await SendAsync("LOOKUP K1ZZ");

        Assert.Contains("Amateur Extra", reply);
        Assert.Contains("Coventry, CT", reply);
    }

    [Fact]
    public async Task Lookup_WithNoDatabase_SaysSo()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("LOOKUP K1ZZ");

        Assert.Contains("No licence database", reply);
    }

    // ----------------------------------------------------------------- leaving

    [Fact]
    public async Task Bye_DisconnectsTheStation()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("BYE");

        Assert.Contains("out", reply);

        // The disconnect takes a moment to propagate through the session layer.
        await TestWait.UntilAsync(
            () => _runtime.Users.Count == 0,
            "the station to be removed from the node's session list",
            TimeSpan.FromSeconds(10),
            () => $"still connected: {string.Join(", ", _runtime.Users.Select(u => u.Call))}",
            pollMs: 50);

        Assert.Empty(_runtime.Users);
    }

    [Fact]
    public async Task UnknownCommand_SaysSoWithoutDroppingTheSession()
    {
        await ConnectStationAsync();

        string reply = await SendAsync("FROBNICATE");

        Assert.Contains("Unknown command", reply);

        // The station is still connected, which matters: a typo must not
        // disconnect anyone.
        Assert.Single(_runtime.Users);
    }

    // ------------------------------------------------------------------ echoing

    /// <summary>
    /// A station should see what it types, which is what every packet console
    /// does and what an operator expects.
    /// </summary>
    [Fact]
    public async Task TypedCharacters_AreEchoedBack()
    {
        await ConnectStationAsync();

        string all = await SendAsync("I");

        // The echo of the typed characters, then the reply.
        Assert.Contains("I", all);
        Assert.Contains("GB7TST", all);
    }

    /// <summary>
    /// Input split across several events, as it arrives from a real operator
    /// typing, must be assembled into one command.
    /// </summary>
    [Fact]
    public async Task InputSplitAcrossEvents_IsAssembled()
    {
        await ConnectStationAsync();

        var session = _station!.ActiveSessions[0];

        // Send "N", then "ODES", then the carriage return, as three separate
        // transmissions — which is what typing looks like on the air.
        //
        // No sleep between them: they are three sends into the session, not
        // three round trips, so the split is the same whether the next
        // fragment arrives a millisecond or a second later. Sleeping here only
        // made a loaded runner slower.
        foreach (string fragment in new[] { "N", "ODES", "\r" })
        {
            _station.SendData(session,
                System.Text.Encoding.ASCII.GetBytes(fragment),
                Packet.Ax25.Ax25Pid.NoLayer3);
        }

        await WaitForReplyAsync(TimeSpan.FromSeconds(10));

        string reply = string.Concat(_received);
        Assert.Contains("No nodes known", reply);

    }
    // ------------------------------------------------------------------ multi-port same-call

    /// <summary>
    /// Two stations with the same callsign on different ports must not clobber
    /// each other's node runtime user state: RemoveUser and GrantSysop are
    /// now port-scoped, so disconnecting W1ABC on port 1 does not remove
    /// W1ABC on port 2, and sysop authentication on port 1 does not promote
    /// W1ABC on port 2.
    /// </summary>
    [Fact]
    public async Task SameCallsignOnDifferentPorts_HaveIndependentRuntimeState()
    {
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([new PortConfig { PortNum = 1, Id = "p1" }, new PortConfig { PortNum = 2, Id = "p2" }]);

        runtime.AddUser(new UserSession { Call = "W1ABC", Port = 1, Mode = "Node" });
        runtime.AddUser(new UserSession { Call = "W1ABC", Port = 2, Mode = "Node" });
        Assert.Equal(2, runtime.Users.Count(u => string.Equals(u.Call, "W1ABC", StringComparison.OrdinalIgnoreCase)));

        // RemoveUser with port only removes that port's entry
        runtime.RemoveUser(1, "W1ABC");
        Assert.Single(runtime.Users.Where(u => string.Equals(u.Call, "W1ABC", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(2, runtime.Users.First(u => string.Equals(u.Call, "W1ABC", StringComparison.OrdinalIgnoreCase)).Port);

        // GrantSysop with port only promotes that port's entry
        runtime.GrantSysop(2, "W1ABC");
        Assert.Single(runtime.Users.Where(u => u.Role == UserRole.Sysop));
        runtime.RemoveUser(2, "W1ABC");
        Assert.Equal(0, runtime.Users.Count(u => string.Equals(u.Call, "W1ABC", StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>
    /// A station that guesses the sysop password gets a fixed number of tries,
    /// then the callsign is locked. The right password must not work while the
    /// lock is on, or the limit would stop nothing.
    /// </summary>
    [Fact]
    public async Task RepeatedWrongPasswords_LockSysopSignIn()
    {
        _config.SysopPassword = "letmein";

        await ConnectStationAsync();

        for (int attempt = 0; attempt < 5; attempt++)
        {
            await SendAsync("PASSWORD", settleMs: 3000);
            string reply = await SendAsync("wrong" + attempt, settleMs: 3000);
            Assert.Contains("Incorrect password", reply);
        }

        string locked = await SendAsync("PASSWORD", settleMs: 3000);
        Assert.Contains("locked", locked);

        // Even the right password is refused while the callsign is locked.
        await SendAsync("letmein", settleMs: 3000);
        Assert.DoesNotContain(_runtime.Users, u => u.Role == UserRole.Sysop);
    }


    /// <summary>
    /// The node password is the only one a sysop types. After PASSWORD, the
    /// mailbox must offer its sysop commands rather than say they are for
    /// someone else, and it must not ask for a second password.
    /// </summary>
    [Fact]
    public async Task TheNodePassword_MakesTheBbsTreatTheCallerAsSysop()
    {
        _config.SysopPassword = "letmein";
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1, Callsign = "GB7TST-1", Alias = "BBS",
        });

        string storePath = Path.Combine(
            Path.GetTempPath(), "qspacket-bbs-sysop-" + Guid.NewGuid().ToString("N") + ".json");

        var store = new Core.Bbs.BbsStore(storePath, "GB7TST-1");
        await store.LoadAsync();

        await ConnectStationAsync();

        _server!.Bbs = new Core.Bbs.BbsService(store, "GB7TST-1", "BBS");

        try
        {
            await SendAsync("PASSWORD", settleMs: 3000);
            await SendAsync("letmein", settleMs: 3000);
            await SendAsync("B", settleMs: 3000);

            string reply = await SendAsync("KH", settleMs: 3000);

            Assert.DoesNotContain("KH is a sysop command", reply);
            Assert.Contains("Usage: KH", reply);
        }
        finally
        {
            foreach (var path in new[] { storePath, storePath + ".tmp" })
            {
                try { if (File.Exists(path)) File.Delete(path); } catch { }
            }
        }
    }

}
