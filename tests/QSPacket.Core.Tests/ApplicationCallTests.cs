using Packet.Ax25;
using Packet.Ax25.Session;
using Packet.Core;
using QSPacket.Core.Bbs;
using QSPacket.Core.Chat;
using QSPacket.Core.Config;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Rms;
using QSPacket.Core.Services;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Applications reached by their own callsign, over a real AX.25 link.
/// <para>
/// A station dialling GB7TST-1 expects the mailbox, not the node lobby, and a
/// station dialling GB7TST expects the node. Only a real connect can show which
/// one answers, so these tests dial for real and read what comes back.
/// </para>
/// </summary>
public sealed class ApplicationCallTests : IDisposable
{
    private const string NodeCall = "GB7TST-7";
    private const string BbsCall = "GB7TST-1";
    private const string ChatCall = "GB7TST-4";
    private const string RmsCall = "GB7TST-10";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-appcall-" + Guid.NewGuid().ToString("N"));

    private readonly CrossedPairTransport _pair = new();
    private readonly NodeRuntime _runtime = new();
    private readonly QspacketConfig _config = new();
    private readonly List<string> _received = [];

    private readonly PortConfig _port = new()
    {
        PortNum = 1, Id = "2m", Type = "INTERNAL", Band = PortBand.VhfUhf, Quality = 200,
    };

    private SessionManager? _sessions;
    private NodeCommandServer? _server;
    private Ax25Listener? _station;

    public void Dispose()
    {
        _station?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _server?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _sessions?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        _pair.DisposeAsync().AsTask().GetAwaiter().GetResult();

        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    /// <summary>
    /// Starts a node on its own -7 with a BBS on -1 and an RMS slot on -10 that
    /// has nothing behind it. The chat slot on -4 answers on its callsign only
    /// when <paramref name="chatAnswers"/> says so, so the test that types CHAT
    /// at the prompt still finds it off the air.
    /// </summary>
    private async Task StartNodeAsync(bool chatAnswers = false, bool rmsGateway = false)
    {
        Directory.CreateDirectory(_dir);

        _runtime.ApplyPortConfig([_port]);
        _runtime.Identity.NodeCall = NodeCall;
        _runtime.Identity.NodeAlias = "TSTNOD";

        _config.NodeCall = NodeCall;
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 1, Callsign = BbsCall, Alias = "BBS",
        });
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 2, Callsign = ChatCall, Alias = "CHAT", AnswersOnSsid = chatAnswers,
        });

        // A slot with no service behind it: dialling -10 must say so rather than
        // let the station think it reached a working Winlink gateway.
        _config.Applications.Add(new ApplicationConfig
        {
            ApplNum = 3, Callsign = RmsCall, Alias = "RMS",
        });

        _sessions = new SessionManager(_runtime, null, n => n == _port.PortNum ? _port : null);
        _server = new NodeCommandServer(_runtime, _sessions, () => _config);

        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), BbsCall);
        await store.LoadAsync();
        _server.Bbs = new BbsService(store, BbsCall, "BBS");

        // The gateway has to be set explicitly: with no store behind it there is
        // nothing it could accept, and dialling -10 must say so.
        if (rmsGateway)
        {
            _server.Rms = new RmsService(
                store, RmsCall, () => [$"Winlink RMS gateway for {RmsCall}."]);
        }

        _sessions.ConnectionDecided += (_, e) =>
        {
            if (e.IsAllowed) _server.GreetStation(e.PortNum, e.Callsign, e.Local);
        };

        await _pair.StationB.OpenAsync();
        await _sessions.AttachAsync(_port.PortNum, _pair.StationB, NodeCall);

        // Exactly what the host does for every slot that answers on its own
        // callsign, so a station dialling -1, -4 or -10 is answered.
        foreach (var application in _config.Applications.Where(a => a.AnswersOnSsid))
            Assert.True(_sessions.AddLocalAlias(_port.PortNum, application.Callsign));
    }

    /// <summary>
    /// Connects a station to the given callsign and collects its replies. The
    /// chat room marks the end of a reply with no prompt, so its test asks not
    /// to wait for one.
    /// </summary>
    private async Task ConnectStationAsync(string dialled, bool waitForPrompt = true)
    {
        await _pair.StationA.OpenAsync();

        _station = new Ax25Listener(_pair.StationA.AsAx25Transport(), new Ax25ListenerOptions
        {
            MyCall = Callsign.Parse("W1ABC"),
        });

        _station.FrameTraced += (_, e) =>
        {
            if (e.Frame.FrameType != Ax25FrameType.I) return;
            if (e.Frame.Info.Length == 0) return;

            lock (_received)
                _received.Add(System.Text.Encoding.ASCII.GetString(e.Frame.Info.Span));
        };

        await _station.StartAsync(CancellationToken.None);

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _station.ConnectAsync(Callsign.Parse(dialled), cts.Token);

        if (waitForPrompt) await WaitForPromptAsync();
    }

    private string Received()
    {
        lock (_received) return string.Concat(_received);
    }

    /// <summary>Waits until the node has finished speaking, which it ends with a prompt.</summary>
    private async Task WaitForPromptAsync(TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));

        while (DateTime.UtcNow < deadline)
        {
            if (Received().EndsWith("> ", StringComparison.Ordinal)) return;
            await Task.Delay(25);
        }

        throw new TimeoutException(
            $"The node did not finish its reply. Received: [{Received().Replace("\r", "\\r")}]");
    }

    /// <summary>Waits for a phrase the node sends where no prompt follows it.</summary>
    private async Task WaitForTextAsync(string marker, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(3));

        while (DateTime.UtcNow < deadline)
        {
            if (Received().Contains(marker, StringComparison.Ordinal)) return;
            await Task.Delay(25);
        }

        throw new TimeoutException(
            $"The node never sent '{marker}'. Received: [{Received().Replace("\r", "\\r")}]");
    }

    [Fact]
    public async Task DiallingTheBbsCallsign_ServesTheMailbox()
    {
        await StartNodeAsync();

        await ConnectStationAsync(BbsCall);

        string received = Received();
        Assert.Contains("packet bulletin board", received, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Commands: L list", received);
        Assert.DoesNotContain("welcome. Need something", received);
    }

    /// <summary>
    /// The node answers on its own callsign, which carries the -7 the convention
    /// puts the node on. No alias registration is involved: this is the node's
    /// own call, and the base call without it is not dialled.
    /// </summary>
    [Fact]
    public async Task DiallingTheNodeSsid_ServesTheNode()
    {
        await StartNodeAsync();

        await ConnectStationAsync(NodeCall);

        string received = Received();
        Assert.Contains("welcome. Need something", received);
        Assert.DoesNotContain("packet bulletin board", received);
    }

    [Fact]
    public async Task ConnectionDecision_ReportsTheCallsignTheStationDialled()
    {
        await StartNodeAsync();

        var dialled = new TaskCompletionSource<string>();
        _sessions!.ConnectionDecided += (_, e) => dialled.TrySetResult(e.Local);

        await ConnectStationAsync(BbsCall);

        Assert.Equal(BbsCall, await dialled.Task);
    }

    [Fact]
    public async Task AnApplicationKeptOffTheAir_IsReachedByTypingItsAlias()
    {
        await StartNodeAsync();
        await ConnectStationAsync(NodeCall);

        lock (_received) _received.Clear();

        var session = _station!.ActiveSessions[0];
        _station.SendData(session,
            System.Text.Encoding.ASCII.GetBytes("CHAT\r"),
            Ax25Pid.NoLayer3);

        await WaitForPromptAsync();

        Assert.Contains($"CHAT ({ChatCall}) is configured", Received());
    }

    [Fact]
    public async Task DiallingTheChatCallsign_ServesTheChatRoom()
    {
        await StartNodeAsync(chatAnswers: true);
        _server!.Chat = new ChatService(ChatCall, "CHAT");

        await ConnectStationAsync(ChatCall, waitForPrompt: false);
        await WaitForTextAsync($"{ChatCall} chat room");

        string received = Received();
        Assert.Contains($"{ChatCall} chat room (CHAT)", received);
        Assert.Contains("Type to talk", received);
        Assert.DoesNotContain("welcome. Need something", received);
        Assert.DoesNotContain("packet bulletin board", received);
    }

    /// <summary>
    /// RMS answers on its own callsign even though it cannot pass mail yet: a
    /// station that dials -10 gets the gateway's state and the steps to finish
    /// it, not the node lobby and not a silent link.
    /// </summary>
    [Fact]
    public async Task DiallingTheRmsCallsign_ShowsTheGatewayState()
    {
        await StartNodeAsync();

        await ConnectStationAsync(RmsCall);

        string received = Received();
        Assert.Contains($"*** RMS at {RmsCall} ***", received);
        Assert.Contains($"Winlink RMS gateway for {RmsCall}", received);
        Assert.Contains("Setup > Network > Winlink RMS", received);
        Assert.DoesNotContain("welcome. Need something", received);
        Assert.DoesNotContain($"{ChatCall} chat room", received);
    }

    /// <summary>
    /// A running gateway speaks first with a B2F SID, so Winlink Express and
    /// Pat recognise the station without a human banner confusing them. This
    /// dials for real: it is the only way to prove the connection is handed to
    /// the gateway rather than to the text page.
    /// </summary>
    [Fact]
    public async Task DiallingTheRmsCallsign_StartsWithAB2FSid()
    {
        await StartNodeAsync(rmsGateway: true);

        await ConnectStationAsync(RmsCall, waitForPrompt: false);
        await WaitForTextAsync("[");

        string received = Received();
        Assert.StartsWith("[", received);
        Assert.Contains("$", received);
        Assert.DoesNotContain("*** RMS at", received);
        Assert.DoesNotContain("welcome. Need something", received);
    }

    /// <summary>
    /// A person dialling the same callsign is not left inside a binary protocol:
    /// they get the gateway page and are released.
    /// </summary>
    [Fact]
    public async Task A_Person_DiallingTheRmsCallsign_GetsTheGatewayPage()
    {
        await StartNodeAsync(rmsGateway: true);

        await ConnectStationAsync(RmsCall, waitForPrompt: false);
        await WaitForTextAsync("$");

        lock (_received) _received.Clear();

        var session = _station!.ActiveSessions[0];
        _station.SendData(session, System.Text.Encoding.ASCII.GetBytes("hello\r"), Ax25Pid.NoLayer3);

        await WaitForTextAsync($"Winlink RMS gateway for {RmsCall}");

        Assert.Contains($"73 de {RmsCall}", Received());
    }

    [Fact]
    public async Task RegisteringACallsignOnAPortWithNoListener_Fails()
    {
        await StartNodeAsync();

        // The host reports this rather than pretending an application answers;
        // the slot's callsign is simply never registered on that port.
        Assert.False(_sessions!.AddLocalAlias(_port.PortNum + 1, ChatCall));
    }
}
