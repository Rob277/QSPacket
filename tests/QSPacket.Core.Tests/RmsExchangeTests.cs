using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Forwarding;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The Winlink gateway, exercised as a real B2F peer.
/// <para>
/// Both ends here are Packet.Fbb: the gateway answers as Answerer, and the test
/// drives a genuine Caller session through the same wire format a Winlink
/// Express or Pat client uses. That proves the SID order, the proposal
/// handshake, compression, and that a message and its attachment survive in
/// both directions - none of which a hand-written byte fixture would show.
/// </para>
/// </summary>
public sealed class RmsExchangeTests : IDisposable
{
    private const string Gateway = "GB7TST-10";
    private const string Caller = "N0CALL";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-rms-" + Guid.NewGuid().ToString("N"));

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

    private static FbbSession Client(IEnumerable<FbbOutboundMessage>? offers = null) =>
        new(new FbbSessionConfig
        {
            Role = FbbRole.Caller,
            OwnCallsign = Caller,
            SidVersion = "0.13",
            OfferB2 = true,
        }, offers ?? []);

    /// <summary>Runs the client's state machine and collects everything it wants sent.</summary>
    private static List<byte[]> Pump(
        FbbSession client,
        FbbInput input,
        List<B2Message> delivered,
        List<FsAnswerKind> results)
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

    /// <summary>Runs both sides until neither has anything to say.</summary>
    private static async Task DriveAsync(
        RmsExchange server,
        FbbSession client,
        List<B2Message> delivered,
        List<FsAnswerKind> results)
    {
        var opening = await server.StartAsync();
        List<byte[]> toClient = [.. opening.Chunks];
        List<byte[]> toServer = Pump(client, new FbbStart(), delivered, results);

        for (int round = 0; round < 40; round++)
        {
            if (toServer.Count > 0)
            {
                var reply = await server.ReceiveAsync(Join(toServer));
                toClient = [.. reply.Chunks];
            }

            if (toClient.Count > 0)
            {
                toServer = Pump(
                    client, new FbbPeerData(Join(toClient)), delivered, results);
                toClient = [];
            }

            if (toServer.Count == 0 && toClient.Count == 0) break;
        }
    }

    [Fact]
    public async Task Gateway_Speaks_First_With_A_Sid()
    {
        var store = await NewStoreAsync();
        var server = new RmsExchange(store, Gateway, Caller);

        var opening = await server.StartAsync();

        string text = Encoding.ASCII.GetString(Join(opening.Chunks));
        Assert.StartsWith("[", text);
        Assert.Contains("$", text);
        Assert.False(server.IsHuman);
    }

    [Fact]
    public async Task A_Person_Is_Offered_The_Gateway_Page()
    {
        var store = await NewStoreAsync();
        var server = new RmsExchange(
            store, Gateway, Caller, () => [$"Winlink RMS gateway for {Gateway}."]);

        await server.StartAsync();
        var reply = await server.ReceiveAsync(Encoding.ASCII.GetBytes("hello there\r"));

        Assert.True(reply.IsHuman);
        Assert.True(reply.Complete);

        string text = Encoding.ASCII.GetString(Join(reply.Chunks));
        Assert.Contains($"Winlink RMS gateway for {Gateway}.", text);
        Assert.DoesNotContain("***", text);
    }

    [Fact]
    public async Task A_Sid_On_The_First_Line_Is_Taken_As_B2F()
    {
        var store = await NewStoreAsync();
        var server = new RmsExchange(store, Gateway, Caller);

        await server.StartAsync();
        var reply = await server.ReceiveAsync(Encoding.ASCII.GetBytes("[Pat-0.13-B2FHM$]\r"));

        Assert.False(reply.IsHuman);
        Assert.False(reply.Complete);
    }

    [Fact]
    public async Task A_Client_Can_Upload_A_Message_With_An_Attachment()
    {
        var store = await NewStoreAsync();
        var server = new RmsExchange(store, Gateway, Caller);

        byte[] attachment = Encoding.ASCII.GetBytes("form data\r\n");
        var b2 = new B2Message
        {
            Mid = "Q1_N0CALL",
            Type = B2MessageType.Private,
            From = Caller,
            To = [Gateway],
            Subject = "Test with attachment",
            Body = Encoding.ASCII.GetBytes("Hello from the client\r\n"),
            Date = "2026/12/08 12:00",
            Files = [new B2Attachment("note.txt", attachment)],
        };

        var client = Client([
            new FbbOutboundMessage
            {
                MessageType = 'P',
                From = Caller,
                AtBbs = Gateway,
                To = Gateway,
                Bid = b2.Mid,
                Title = b2.Subject,
                Body = b2.Body.ToArray(),
                B2Object = b2.Encode(),
            },
        ]);

        await DriveAsync(server, client, [], []);

        Assert.Equal(1, server.Received);
        Assert.Null(server.Failure);

        var stored = Assert.Single(store.All);
        Assert.Equal("Test with attachment", stored.Subject);
        Assert.Equal(Caller, stored.From);
        var file = Assert.Single(stored.Attachments);
        Assert.Equal("note.txt", file.Name);
        Assert.Equal(attachment, file.Content);
        Assert.Empty(stored.AtBbs);
    }

    [Fact]
    public async Task A_Client_Collects_Mail_Waiting_For_It()
    {
        var store = await NewStoreAsync();
        await store.StoreAsync(new BbsMessage
        {
            Mid = "0007_M0ABC",
            From = "M0ABC",
            To = [Caller],
            Subject = "Hello from the mailbox",
            Body = "One line.\r",
            Date = "2026/12/08 10:00",
        });

        var server = new RmsExchange(store, Gateway, Caller);
        var delivered = new List<B2Message>();
        var results = new List<FsAnswerKind>();

        await DriveAsync(server, Client(), delivered, results);

        var message = Assert.Single(delivered);
        Assert.Equal("Hello from the mailbox", message.Subject);

        // B2 carries CRLF, so the body ends with CR LF rather than the store's
        // bare CR.
        Assert.Equal("One line.", Encoding.ASCII.GetString(message.Body.Span).TrimEnd('\r', '\n'));

        Assert.Equal(1, server.Sent);
        Assert.True(Assert.Single(store.All).HasBeenForwardedTo(Caller));
    }

    [Fact]
    public async Task Mail_For_Another_Station_Is_Never_Offered()
    {
        var store = await NewStoreAsync();
        await store.StoreAsync(new BbsMessage
        {
            Mid = "0008_M0ABC",
            From = "M0ABC",
            To = ["G4XYZ"],
            Subject = "Private",
            Body = "Not yours.\r",
            Date = "2026/12/08 10:00",
        });

        var server = new RmsExchange(store, Gateway, Caller);
        var delivered = new List<B2Message>();

        await DriveAsync(server, Client(), delivered, []);

        Assert.Empty(delivered);
        Assert.Equal(0, server.Sent);
    }

    [Fact]
    public async Task A_Duplicate_Mid_Is_Not_Stored_Twice()
    {
        var store = await NewStoreAsync();

        var b2 = new B2Message
        {
            Mid = "Q2_N0CALL",
            Type = B2MessageType.Private,
            From = Caller,
            To = [Gateway],
            Subject = "Once",
            Body = Encoding.ASCII.GetBytes("body\r"),
            Date = "2026/12/08 12:00",
        };

        FbbOutboundMessage Offer() => new()
        {
            MessageType = 'P', From = Caller, AtBbs = Gateway, To = Gateway,
            Bid = b2.Mid, Title = b2.Subject, Body = b2.Body.ToArray(), B2Object = b2.Encode(),
        };

        await DriveAsync(new RmsExchange(store, Gateway, Caller), Client([Offer()]), [], []);
        await DriveAsync(new RmsExchange(store, Gateway, Caller), Client([Offer()]), [], []);

        Assert.Single(store.All);
    }

    [Fact]
    public async Task A_Large_Attachment_Is_Refused_Without_Storing()
    {
        var store = await NewStoreAsync();
        var server = new RmsExchange(store, Gateway, Caller);

        byte[] huge = new byte[FbbSessionPump.MaximumMessageBytes + 1024];
        var b2 = new B2Message
        {
            Mid = "Q3_N0CALL",
            Type = B2MessageType.Private,
            From = Caller,
            To = [Gateway],
            Subject = "Too big",
            Body = Encoding.ASCII.GetBytes("body\r"),
            Date = "2026/12/08 12:00",
            Files = [new B2Attachment("huge.bin", huge)],
        };

        var client = Client([
            new FbbOutboundMessage
            {
                MessageType = 'P', From = Caller, AtBbs = Gateway, To = Gateway,
                Bid = b2.Mid, Title = b2.Subject, Body = b2.Body.ToArray(), B2Object = b2.Encode(),
            },
        ]);

        await DriveAsync(server, client, [], []);

        Assert.Empty(store.All);
    }
}
