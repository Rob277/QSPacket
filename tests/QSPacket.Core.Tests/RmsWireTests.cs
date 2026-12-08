using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The gateway against hand-written protocol lines rather than a Packet.Fbb
/// client.
/// <para>
/// The end-to-end tests drive Packet.Fbb on both sides, which proves the host
/// but not the wire. These feed literal lines in the order a client sends them,
/// so the SID, the <c>FF</c>/<c>FQ</c> end of an empty check-in, and the exact
/// <c>FS</c> answer are checked against the format, and parsed back with the
/// library's own parser.
/// </para>
/// </summary>
public sealed class RmsWireTests : IDisposable
{
    private const string Gateway = "GB7TST-10";
    private const string Caller = "N0CALL";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-rmswire-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { /* best effort */ }
    }

    private async Task<BbsStore> NewStoreAsync()
    {
        Directory.CreateDirectory(_dir);
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();
        return store;
    }

    /// <summary>Drives the gateway with lines, keeping both directions for assertions.</summary>
    private sealed class Wire
    {
        private readonly RmsExchange _exchange;

        public Wire(RmsExchange exchange) => _exchange = exchange;

        public List<string> Received { get; } = [];
        public bool IsComplete => _exchange.IsComplete;
        public bool IsHuman => _exchange.IsHuman;

        public string Transcript =>
            string.Join("", Received.Select(chunk => chunk.Replace("\r", "\\r\n")));

        public IEnumerable<string> Lines =>
            Received.SelectMany(chunk => chunk.Split('\r', StringSplitOptions.RemoveEmptyEntries))
                .Select(line => line.Trim());

        public async Task StartAsync()
        {
            var update = await _exchange.StartAsync();
            Collect(update.Chunks);
        }

        public async Task SendAsync(string line)
        {
            var update = await _exchange.ReceiveAsync(Encoding.ASCII.GetBytes(line + "\r"));
            Collect(update.Chunks);
        }

        private void Collect(IEnumerable<byte[]> chunks) =>
            Received.AddRange(chunks.Select(chunk => Encoding.ASCII.GetString(chunk)));
    }

    /// <summary>
    /// A station with nothing to send and nothing waiting gets FQ, not a hung
    /// link. Packet.Fbb treats FF as the end of the peer's turn and only sends
    /// proposals before it; this pins that reading, so a future change to
    /// accept a poll-style leading FF is a deliberate one, made against a real
    /// client rather than by accident.
    /// </summary>
    [Fact]
    public async Task An_Empty_CheckIn_Ends_With_Fq()
    {
        var store = await NewStoreAsync();
        var wire = new Wire(new RmsExchange(store, Gateway, Caller));

        await wire.StartAsync();
        await wire.SendAsync("[Pat-0.13-B2FHM$]");
        await wire.SendAsync("FF");

        Assert.False(wire.IsHuman);
        Assert.Contains("FQ", wire.Lines);
        Assert.True(wire.IsComplete, wire.Transcript);
        Assert.Empty(store.All);
    }

    [Fact]
    public async Task A_Proposal_Gets_An_Fs_Answer_A_Client_Parser_Accepts()
    {
        var store = await NewStoreAsync();
        var wire = new Wire(new RmsExchange(store, Gateway, Caller));

        await wire.StartAsync();
        await wire.SendAsync("[Pat-0.13-B2FHM$]");

        // A client with mail proposes straight away, without a leading FF.
        string proposal = new FcProposal(FcType.Em, "Q1_N0CALL", 100, 90).ToWireLine();
        string terminator = ProposalBlock.BuildTerminator(
            ProposalBlock.ComputeChecksum([proposal]));

        await wire.SendAsync(proposal);
        await wire.SendAsync(terminator);

        string? fs = wire.Lines.FirstOrDefault(line => line.StartsWith("FS"));

        Assert.NotNull(fs);
        Assert.Equal("FS +", fs!.Trim());

        var answers = FsResponse.Parse(fs!, 1);
        Assert.Equal(FsAnswerKind.Accept, answers[0].Kind);

        // Accepting is permission to send, not a message: nothing is stored yet.
        Assert.Equal(0, store.Count);
    }

    [Fact]
    public async Task An_Lf_Only_Sid_Is_Still_Taken_As_A_Client()
    {
        var store = await NewStoreAsync();
        var exchange = new RmsExchange(store, Gateway, Caller);

        await exchange.StartAsync();
        var update = await exchange.ReceiveAsync(Encoding.ASCII.GetBytes("[Pat-0.13-B2FHM$]\n"));

        Assert.False(update.IsHuman);
        Assert.False(update.Complete);
    }

    [Fact]
    public async Task A_Control_Line_Before_The_Sid_Is_Still_A_Client()
    {
        var store = await NewStoreAsync();
        var exchange = new RmsExchange(store, Gateway, Caller);

        await exchange.StartAsync();
        var update = await exchange.ReceiveAsync(Encoding.ASCII.GetBytes(";FW: N0CALL\r"));

        Assert.False(update.IsHuman);
    }

    [Fact]
    public async Task Mail_For_The_Base_Call_Reaches_An_Ssid_Session()
    {
        // Winlink addresses people by their plain callsign; a station that
        // dials in as CALL-7 must still collect it.
        var store = await NewStoreAsync();
        await store.StoreAsync(new BbsMessage
        {
            Mid = "0009_M0ABC",
            From = "M0ABC",
            To = [Caller],
            Subject = "Base call mail",
            Body = "For you.\r",
            Date = "2026/12/08 10:00",
        });

        const string SsidCaller = Caller + "-7";
        var exchange = new RmsExchange(store, Gateway, SsidCaller);

        var client = new FbbSession(
            new FbbSessionConfig
            {
                Role = FbbRole.Caller,
                OwnCallsign = SsidCaller,
                SidVersion = "0.13",
                OfferB2 = true,
            }, []);

        var delivered = new List<B2Message>();
        var toServer = Pump(client, new FbbStart(), delivered);

        var opening = await exchange.StartAsync();
        var toClient = opening.Chunks;

        for (int round = 0; round < 40; round++)
        {
            if (toServer.Count > 0)
                toClient = (await exchange.ReceiveAsync(Join(toServer))).Chunks;

            if (toClient.Count > 0)
                toServer = Pump(client, new FbbPeerData(Join(toClient)), delivered);

            if (toServer.Count == 0 && toClient.Count == 0) break;
        }

        Assert.Equal("Base call mail", Assert.Single(delivered).Subject);
        Assert.Equal(1, exchange.Sent);
    }

    private static List<byte[]> Pump(FbbSession client, FbbInput input, List<B2Message> delivered)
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
                        delivered));
                    break;
                case FbbMessageDelivered message:
                    delivered.Add(B2Message.Decode(message.Body.Span));
                    break;
            }
        }

        return output;
    }

    private static byte[] Join(IEnumerable<byte[]> chunks) => [.. chunks.SelectMany(c => c)];
}
