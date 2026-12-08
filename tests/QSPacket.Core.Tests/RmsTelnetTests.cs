using System.Net;
using System.Net.Sockets;
using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The telnet P2P listener, exercised over real TCP sockets with real B2F
/// client sessions on the other end.
/// <para>
/// The login prompts are wl2k-go's, so a Pat client recognises them; the tests
/// speak the same sequence Pat does before running the protocol.
/// </para>
/// </summary>
public sealed class RmsTelnetTests : IDisposable
{
    private const string Gateway = "GB7TST-10";
    private const string Caller = "N0CALL";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-rmstelnet-" + Guid.NewGuid().ToString("N"));

    private RmsTelnetListener? _listener;

    public void Dispose()
    {
        _listener?.DisposeAsync().AsTask().GetAwaiter().GetResult();
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<(RmsTelnetListener Listener, BbsStore Store)> StartAsync(
        string password = "",
        int maximumSessions = RmsTelnetListener.DefaultMaximumSessions,
        TimeSpan? idleTimeout = null)
    {
        Directory.CreateDirectory(_dir);

        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();

        var service = new RmsService(
            store, Gateway, () => [$"Winlink RMS gateway for {Gateway}."]);

        _listener = new RmsTelnetListener(
            service, IPAddress.Loopback, 0, password, null, maximumSessions, idleTimeout);
        _listener.Start();

        return (_listener, store);
    }

    /// <summary>Connects and answers Pat's login prompts, as a client would.</summary>
    private static async Task<(TcpClient Client, NetworkStream Stream)> LoginAsync(
        int port, string callsign = Caller, string password = "")
    {
        var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);

        var stream = client.GetStream();

        Assert.Contains("Callsign :", await ReadTextAsync(stream));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(callsign + "\r"));

        Assert.Contains("Password :", await ReadTextAsync(stream));
        await stream.WriteAsync(Encoding.ASCII.GetBytes(password + "\r"));

        return (client, stream);
    }

    /// <summary>Runs a full B2F client session and returns what it collected.</summary>
    private static async Task<List<B2Message>> CollectAsync(
        int port, string callsign = Caller, string password = "")
    {
        var (client, stream) = await LoginAsync(port, callsign, password);
        var delivered = new List<B2Message>();
        var results = new List<FsAnswerKind>();

        using (client)
        {
            var session = new FbbSession(
                new FbbSessionConfig
                {
                    Role = FbbRole.Caller,
                    OwnCallsign = callsign,
                    SidVersion = "0.13",
                    OfferB2 = true,
                }, []);

            var toServer = Pump(session, new FbbStart(), delivered, results);
            if (toServer.Count > 0) await stream.WriteAsync(Join(toServer));

            for (int round = 0; round < 40; round++)
            {
                byte[] fromServer = await ReadBytesAsync(stream, 3000);

                if (fromServer.Length > 0)
                {
                    toServer = Pump(session, new FbbPeerData(fromServer), delivered, results);
                    if (toServer.Count > 0) await stream.WriteAsync(Join(toServer));
                }
                else
                {
                    break;
                }

                if (session.Phase is FbbSessionPhase.Finished or FbbSessionPhase.Failed) break;
            }
        }

        return delivered;
    }

    /// <summary>Reads whatever the server says next, up to a short deadline.</summary>
    private static async Task<string> ReadTextAsync(NetworkStream stream, int timeoutMs = 3000)
    {
        byte[] bytes = await ReadBytesAsync(stream, timeoutMs);
        return Encoding.ASCII.GetString(bytes);
    }

    private static async Task<byte[]> ReadBytesAsync(NetworkStream stream, int timeoutMs)
    {
        var buffer = new byte[8192];

        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            int read = await stream.ReadAsync(buffer, cts.Token);
            return buffer[..read];
        }
        catch (OperationCanceledException)
        {
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static List<byte[]> Pump(
        FbbSession client, FbbInput input, List<B2Message> delivered, List<FsAnswerKind> results)
    {
        var output = new List<byte[]>();

        foreach (var action in client.Advance(input))
        {
            switch (action)
            {
                case FbbSendLine line:
                    output.Add(Encoding.ASCII.GetBytes(line.Line + "\r"));
                    break;
                case FbbSendBytes bytes:
                    output.Add(bytes.Data.ToArray());
                    break;
                case FbbProposalsReceived proposals:
                    output.AddRange(Pump(
                        client,
                        new FbbProposalDecisions(proposals.Proposals.Select(_ => FsAnswer.Accept).ToArray()),
                        delivered,
                        results));
                    break;
                case FbbMessageDelivered message:
                    delivered.Add(B2Message.Decode(message.Body.Span));
                    break;
                case FbbOutboundResult result:
                    results.Add(result.Answer.Kind);
                    break;
            }
        }

        return output;
    }

    private static byte[] Join(IEnumerable<byte[]> chunks) => [.. chunks.SelectMany(c => c)];

    private static BbsMessage Mail(string mid, string to, string subject) => new()
    {
        Mid = mid,
        From = "M0ABC",
        To = [to],
        Subject = subject,
        Body = "One line.\r",
        Date = "2026/12/08 10:00",
    };

    [Fact]
    public async Task A_Telnet_Client_Logs_In_And_Collects_Its_Mail()
    {
        var (listener, store) = await StartAsync();
        await store.StoreAsync(Mail("0007_M0ABC", Caller, "Hello over TCP"));

        var delivered = await CollectAsync(listener.Port);

        var message = Assert.Single(delivered);
        Assert.Equal("Hello over TCP", message.Subject);
        Assert.True(Assert.Single(store.All).HasBeenForwardedTo(Caller));
    }

    /// <summary>
    /// Two stations connected at once must each get their own mail. A shared
    /// exchange object, a single offer queue or a borrowed mailbox would show up
    /// here as one station reading the other's message.
    /// </summary>
    [Fact]
    public async Task Two_Concurrent_Clients_Each_Collect_Only_Their_Own_Mail()
    {
        var (listener, store) = await StartAsync();

        await store.StoreAsync(Mail("0001_M0ABC", "N0CALL", "For zero"));
        await store.StoreAsync(Mail("0002_M0ABC", "N1CALL", "For one"));

        var zero = CollectAsync(listener.Port, "N0CALL");
        var one = CollectAsync(listener.Port, "N1CALL");

        var delivered = await Task.WhenAll(zero, one);

        Assert.Equal("For zero", Assert.Single(delivered[0]).Subject);
        Assert.Equal("For one", Assert.Single(delivered[1]).Subject);

        Assert.All(store.All, message => Assert.True(
            message.ForwardedTo.Count == 1,
            $"Message {message.Number} was handed to {message.ForwardedTo.Count} stations"));
    }

    [Fact]
    public async Task A_Person_On_Telnet_Gets_The_Gateway_Page()
    {
        var (listener, _) = await StartAsync();

        var (client, stream) = await LoginAsync(listener.Port);

        using (client)
        {
            // Consume the SID the gateway sends on connect, then behave as a
            // person would.
            await ReadTextAsync(stream);
            await stream.WriteAsync(Encoding.ASCII.GetBytes("hello\r"));

            string page = "";
            for (int i = 0; i < 6 && !page.Contains("73 de"); i++)
                page += await ReadTextAsync(stream);

            Assert.Contains($"Winlink RMS gateway for {Gateway}", page);
            Assert.Contains($"73 de {Gateway}", page);
        }
    }

    [Fact]
    public async Task A_Wrong_Password_Is_Refused()
    {
        var (listener, _) = await StartAsync(password: "secret");

        var (client, stream) = await LoginAsync(listener.Port, password: "wrong");

        using (client)
        {
            Assert.Contains("Invalid password.", await ReadTextAsync(stream));
        }
    }

    [Fact]
    public async Task A_Connection_Beyond_The_Cap_Is_Refused()
    {
        var (listener, _) = await StartAsync(maximumSessions: 1);

        var (first, firstStream) = await LoginAsync(listener.Port);

        using (first)
        {
            // Keep the first session live in the protocol.
            await ReadTextAsync(firstStream);

            using var second = new TcpClient();
            await second.ConnectAsync(IPAddress.Loopback, listener.Port);

            Assert.Contains("Busy", await ReadTextAsync(second.GetStream()));
        }
    }

    [Fact]
    public async Task A_Silent_Client_Is_Dropped_By_The_Idle_Timeout()
    {
        var (listener, _) = await StartAsync(idleTimeout: TimeSpan.FromMilliseconds(400));

        var (client, stream) = await LoginAsync(listener.Port);

        using (client)
        {
            // The SID and prompt arrive immediately; after that the server is
            // waiting and must time the silence out rather than hold the slot.
            await ReadTextAsync(stream);

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            int read = 1;
            var buffer = new byte[256];

            try
            {
                while (read > 0)
                    read = await stream.ReadAsync(buffer, cts.Token);
            }
            catch (IOException)
            {
                read = 0;
            }

            Assert.Equal(0, read);
        }
    }
}
