using Packet.Core;
using QSPacket.Core.Config;
using QSPacket.Core.Licensing;
using QSPacket.Core.Node;
using QSPacket.Core.Ports;
using QSPacket.Core.Sessions;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The access gate, exercised over a real AX.25 handshake.
/// <para>
/// These tests use a crossed pair of transports, so two genuinely separate
/// stations complete a real connect: SABM, UA, and then either a working link
/// or a disconnect. Nothing here is simulated at the protocol level, which is
/// the point — the question is whether the gate actually stops a station on the
/// air, and only a real session can answer it.
/// </para>
/// </summary>
public class SessionAccessTests
{
    private const string NodeCall = "GB7TST";

    private static PortConfig HfPort() => new()
    {
        PortNum = 1,
        Id = "HF 40m",
        Type = "INTERNAL",
        Band = PortBand.Hf,
        Quality = 200,
    };

    private static PortConfig VhfPort() => new()
    {
        PortNum = 2,
        Id = "2m",
        Type = "INTERNAL",
        Band = PortBand.VhfUhf,
        Quality = 200,
    };

    private static LicenseRecord Licensed(
        string call, LicenseClass licenseClass, LicenseStatus status = LicenseStatus.Active) => new()
        {
            Callsign = call,
            Class = licenseClass,
            Status = status,
            ExpiryDate = DateOnly.FromDateTime(DateTime.UtcNow.AddYears(5)),
        };

    private static AccessPolicy PolicyWith(params LicenseRecord[] records)
    {
        var db = new LicenseDatabase();
        db.Load(records);
        return new AccessPolicy(db);
    }

    /// <summary>
    /// Starts a node on one side of a crossed pair and returns everything
    /// needed to drive the other side.
    /// </summary>
    private static async Task<(CrossedPairTransport Pair, SessionManager Manager, NodeRuntime Runtime)>
        StartNodeAsync(PortConfig port, AccessPolicy? policy)
    {
        var pair = new CrossedPairTransport();
        var runtime = new NodeRuntime();
        runtime.ApplyPortConfig([port]);

        var manager = new SessionManager(runtime, policy, num => num == port.PortNum ? port : null);

        await pair.StationB.OpenAsync();
        await manager.AttachAsync(port.PortNum, pair.StationB, NodeCall);

        return (pair, manager, runtime);
    }

    /// <summary>
    /// Attempts to connect from the far side and reports whether the link
    /// actually stayed up.
    /// </summary>
    private static async Task<(bool Connected, string? RefusalReason)> TryConnectAsync(
        CrossedPairTransport pair,
        SessionManager manager,
        string callerCall,
        TimeSpan? timeout = null)
    {
        var refusal = new TaskCompletionSource<string?>();

        void OnDecision(object? sender, ConnectionDecisionEventArgs e)
        {
            if (!e.IsAllowed) refusal.TrySetResult(e.Reason);
        }

        manager.ConnectionDecided += OnDecision;

        try
        {
            await pair.StationA.OpenAsync();

            var callerOptions = new Packet.Ax25.Session.Ax25ListenerOptions
            {
                MyCall = Callsign.Parse(callerCall),
                PortName = "caller",
            };

            var caller = new Packet.Ax25.Session.Ax25Listener(
                pair.StationA.AsAx25Transport(), callerOptions);

            await caller.StartAsync(CancellationToken.None);

            try
            {
                using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(5));
                var session = await caller.ConnectAsync(Callsign.Parse(NodeCall), cts.Token);

                // The handshake completed. Whether the node keeps us is a
                // separate question, answered by whether it disconnects.
                bool refused = await Task.WhenAny(
                    refusal.Task,
                    Task.Delay(TimeSpan.FromMilliseconds(400), cts.Token)) == refusal.Task;

                if (refused)
                {
                    await caller.DisposeAsync();
                    return (false, refusal.Task.Result);
                }

                await caller.DisposeAsync();
                return (true, null);
            }
            catch (OperationCanceledException)
            {
                // No connection at all, which is a refusal by another route.
                await caller.DisposeAsync();
                return (false, "the node did not answer");
            }
        }
        finally
        {
            manager.ConnectionDecided -= OnDecision;
        }
    }

    // ------------------------------------------------------------- the gate

    /// <summary>
    /// The test this whole layer exists for: a Technician must not get onto an
    /// HF port, even though AX.25 completes the handshake before the node can
    /// check anything.
    /// </summary>
    [Fact]
    public async Task Technician_IsRefusedOnAnHfPort()
    {
        var port = HfPort();
        var (pair, manager, _) = await StartNodeAsync(port, PolicyWith(Licensed("W1TEC", LicenseClass.Technician)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, reason) = await TryConnectAsync(pair, manager, "W1TEC");

        Assert.False(connected);
        Assert.NotNull(reason);
        Assert.Contains("Technician", reason);
        Assert.Contains("General class or higher", reason);
    }

    [Fact]
    public async Task General_IsAdmittedToAnHfPort()
    {
        var port = HfPort();
        var (pair, manager, runtime) = await StartNodeAsync(port, PolicyWith(Licensed("W1GEN", LicenseClass.General)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, _) = await TryConnectAsync(pair, manager, "W1GEN");

        Assert.True(connected);

        // And the node knows who is connected.
        Assert.Contains(runtime.Users, u => u.Call == "W1GEN");
        Assert.Contains(runtime.Links, l => l.RemoteCall == "W1GEN");
    }

    /// <summary>
    /// An unverified callsign gets nothing on an RF port. This is the rule the
    /// licence database and the policy exist to enforce, and it is the one most
    /// likely to be quietly relaxed by a future change.
    /// </summary>
    [Fact]
    public async Task UnknownCallsign_IsRefusedOnAnHfPort()
    {
        var port = HfPort();
        var (pair, manager, _) = await StartNodeAsync(port, PolicyWith());

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, reason) = await TryConnectAsync(pair, manager, "ZZ9ZZZ");

        Assert.False(connected);
        Assert.Contains("No licence record found", reason);
    }

    [Fact]
    public async Task Technician_IsAdmittedToAVhfPort()
    {
        var port = VhfPort();
        var (pair, manager, _) = await StartNodeAsync(port, PolicyWith(Licensed("W1TEC", LicenseClass.Technician)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, _) = await TryConnectAsync(pair, manager, "W1TEC");

        Assert.True(connected);
    }

    [Fact]
    public async Task DenyList_RefusesEvenALicensedExtra()
    {
        var port = HfPort();
        port.DenyCallsigns = ["W1BAD"];

        var (pair, manager, _) = await StartNodeAsync(port, PolicyWith(Licensed("W1BAD", LicenseClass.Extra)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, reason) = await TryConnectAsync(pair, manager, "W1BAD");

        Assert.False(connected);
        Assert.Contains("deny list", reason);
    }

    /// <summary>
    /// A cancelled licence must not get in, even though the record exists and
    /// the class would otherwise qualify.
    /// </summary>
    [Fact]
    public async Task CancelledLicence_IsRefused()
    {
        var port = HfPort();
        var (pair, manager, _) = await StartNodeAsync(
            port, PolicyWith(Licensed("W1OLD", LicenseClass.Extra, LicenseStatus.Cancelled)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, reason) = await TryConnectAsync(pair, manager, "W1OLD");

        Assert.False(connected);
        Assert.Contains("cancelled", reason);
    }

    /// <summary>
    /// A node with no licence database configured admits everyone. That is a
    /// deliberate choice — the node still works — but it must be reported so
    /// the sysop knows nobody is being checked.
    /// </summary>
    [Fact]
    public async Task NoPolicy_AdmitsButSaysSo()
    {
        var port = HfPort();
        var (pair, manager, _) = await StartNodeAsync(port, policy: null);

        await using var _pair = pair;
        await using var _manager = manager;

        Assert.False(manager.IsEnforcing);

        string? admittedReason = null;
        manager.ConnectionDecided += (_, e) =>
        {
            if (e.IsAllowed) admittedReason = e.Reason;
        };

        var (connected, _) = await TryConnectAsync(pair, manager, "ZZ9ZZZ");

        Assert.True(connected);
        Assert.NotNull(admittedReason);
        Assert.Contains("no licence check", admittedReason, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// A port with no stated band is treated as HF, so a Technician is refused
    /// there too. This is the safe default being enforced, not just documented.
    /// </summary>
    [Fact]
    public async Task UnstatedBand_IsGatedAsHf()
    {
        var port = new PortConfig { PortNum = 3, Id = "Unstated", Type = "INTERNAL" };

        var (pair, manager, _) = await StartNodeAsync(port, PolicyWith(Licensed("W1TEC", LicenseClass.Technician)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, _) = await TryConnectAsync(pair, manager, "W1TEC");

        Assert.False(connected);
    }

    /// <summary>
    /// The 10 m override admits a Technician to an HF port when the sysop has
    /// said so, and it must still refuse a Novice.
    /// </summary>
    [Fact]
    public async Task RestrictedClassOverride_AdmitsTechnicianButNotNovice()
    {
        var port = HfPort();
        port.AllowRestrictedClasses = true;

        var policy = PolicyWith(
            Licensed("W1TEC", LicenseClass.Technician),
            Licensed("W1NOV", LicenseClass.Novice));

        var (pair, manager, _) = await StartNodeAsync(port, policy);
        await using var _pair = pair;
        await using var _manager = manager;

        var (techConnected, _) = await TryConnectAsync(pair, manager, "W1TEC");
        Assert.True(techConnected);

        var (noviceConnected, _) = await TryConnectAsync(pair, manager, "W1NOV");
        Assert.False(noviceConnected);
    }

    // ------------------------------------------------------ refused means gone

    /// <summary>
    /// A refused station must not be left in the node's tables. A phantom user
    /// in USERS would be worse than no check at all.
    /// </summary>
    [Fact]
    public async Task RefusedStation_LeavesNoTrace()
    {
        var port = HfPort();
        var (pair, manager, runtime) = await StartNodeAsync(
            port, PolicyWith(Licensed("W1TEC", LicenseClass.Technician)));

        await using var _pair = pair;
        await using var _manager = manager;

        await TryConnectAsync(pair, manager, "W1TEC");

        Assert.Empty(runtime.Users);
        Assert.Empty(runtime.Links);
        Assert.Equal(0, manager.ActiveSessionCount);
    }

    [Fact]
    public async Task AdmittedStation_CanBeDisconnectedFromTheNode()
    {
        var port = HfPort();
        var (pair, manager, runtime) = await StartNodeAsync(
            port, PolicyWith(Licensed("W1GEN", LicenseClass.General)));

        await using var _pair = pair;
        await using var _manager = manager;

        var (connected, _) = await TryConnectAsync(pair, manager, "W1GEN");
        Assert.True(connected);
        Assert.Contains(runtime.Users, u => u.Call == "W1GEN");

        manager.Disconnect(port.PortNum, "W1GEN");

        Assert.DoesNotContain(runtime.Users, u => u.Call == "W1GEN");
    }

    // ------------------------------------------------------------ the decision log

    [Fact]
    public async Task EveryDecision_IsReportedWithItsReason()
    {
        var port = HfPort();
        var (pair, manager, _) = await StartNodeAsync(
            port, PolicyWith(Licensed("W1TEC", LicenseClass.Technician)));

        await using var _pair = pair;
        await using var _manager = manager;

        var decisions = new List<ConnectionDecisionEventArgs>();
        manager.ConnectionDecided += (_, e) => decisions.Add(e);

        await TryConnectAsync(pair, manager, "W1TEC");

        var decision = Assert.Single(decisions);
        Assert.False(decision.IsAllowed);
        Assert.Equal("W1TEC", decision.Callsign);
        Assert.Equal("HF 40m", decision.PortId);
        Assert.False(string.IsNullOrWhiteSpace(decision.Reason));
    }

    /// <summary>
    /// A policy that throws must fail closed. An exception in a lookup is not
    /// permission to connect.
    /// </summary>
    [Fact]
    public async Task PolicyFailure_RefusesRatherThanAdmits()
    {
        // A database whose lookup will throw: the provider is asked and throws.
        var database = new LicenseDatabase(new LicenseDatabaseOptions
        {
            Mode = CallsignDbMode.CacheWithLookup,
            OnDemandLookupEnabled = true,
        })
        {
            NetworkProvider = new ThrowingProvider(),
        };

        var port = VhfPort();
        var (pair, manager, runtime) = await StartNodeAsync(port, new AccessPolicy(database));

        await using var _pair = pair;
        await using var _manager = manager;

        // No record locally, so the provider is consulted and throws.
        var (connected, _) = await TryConnectAsync(pair, manager, "W1ABC");

        Assert.False(connected);
        Assert.Empty(runtime.Users);
    }

    private sealed class ThrowingProvider : ILicenseLookupProvider
    {
        public Task<LicenseRecord?> LookupAsync(string callsign, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("the lookup service is unreachable");
    }
}
