using System.Net;
using System.Net.Sockets;
using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;

namespace QSPacket.Core.Rms;

/// <summary>What a self-test found, and the session it found it in.</summary>
/// <param name="Callsign">The gateway callsign that was dialled.</param>
/// <param name="Peer">The callsign the test dialled in as.</param>
/// <param name="Failures">What went wrong, in the order the checks run. Empty on success.</param>
/// <param name="Transcript">The session as a transcript file body.</param>
public sealed record RmsSelfTestReport(
    string Callsign, string Peer, IReadOnlyList<string> Failures, string Transcript)
{
    /// <summary>True when every check passed.</summary>
    public bool Passed => Failures.Count == 0;

    /// <summary>The one word a sysop reads first.</summary>
    public string Result => Passed ? "PASS" : "FAIL";
}

/// <summary>
/// Dials this node's own Winlink gateway over loopback and runs a real B2F
/// session against it, checking both directions.
/// <para>
/// This exists because the gateway cannot otherwise be tried without a Winlink
/// key, a radiosonde and a second station: the machinery - the telnet login,
/// the SID, the proposals, the FBB blocks, the FQ - either works or it does not,
/// and until now nothing proved it on a machine with no radio attached. The
/// session is driven by Packet.Fbb as the calling side, so it is the same client
/// code a Winlink client uses, not a hand-written imitation of one.
/// </para>
/// <para>
/// The gateway, the listener and the mailbox are the real classes, wired
/// exactly as the node wires them, but against a mailbox made in a temporary
/// directory. That is deliberate: a self-test must not hand a sysop's queued
/// mail to a fake station, and marking a message forwarded would mean it never
/// reached the real one. The message collected and the message accepted here
/// are made for the test, and both are thrown away with the directory.
/// </para>
/// </summary>
public static class RmsSelfTest
{
    /// <summary>The message left waiting for the test station, and its fixed MID.</summary>
    public const string WaitingMid = "9001_TEST";

    /// <summary>The message the test station offers the gateway, and its fixed MID.</summary>
    public const string OfferedMid = "9002_TEST";

    /// <summary>Fixed so a transcript of the test is the same every time it is run.</summary>
    public const string FixtureDate = "2026/01/01 00:00";

    /// <summary>What the test station should collect.</summary>
    public const string WaitingSubject = "RMS self-test: collect me";

    /// <summary>What the test station sends.</summary>
    public const string OfferedSubject = "RMS self-test: take this";

    private static readonly TimeSpan SessionTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(10);

    /// <summary>
    /// Runs one session and returns the transcript with what passed and what did
    /// not. Never throws for a protocol failure: an unreachable gateway is a
    /// failed test with a reason, which is what the sysop needs to see.
    /// </summary>
    /// <param name="callsign">The gateway's callsign, from the RMS application slot.</param>
    /// <param name="peer">The callsign to dial in as, normally the asking station's.</param>
    /// <param name="cancellationToken">Stops the test.</param>
    public static async Task<RmsSelfTestReport> RunAsync(
        string callsign, string peer, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(callsign))
            throw new ArgumentException("A gateway callsign is needed to run the test.", nameof(callsign));

        if (string.IsNullOrWhiteSpace(peer))
            throw new ArgumentException("A station callsign is needed to dial in.", nameof(peer));

        callsign = callsign.Trim().ToUpperInvariant();
        peer = peer.Trim().ToUpperInvariant();

        var transcript = new RmsTranscript();
        var failures = new List<string>();

        string directory = Path.Combine(
            Path.GetTempPath(), "qspacket-rmsselftest-" + Guid.NewGuid().ToString("N"));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(SessionTimeout);

        try
        {
            Directory.CreateDirectory(directory);

            var store = new BbsStore(Path.Combine(directory, "bbs.json"), callsign);
            await store.LoadAsync(timeout.Token).ConfigureAwait(false);

            await store.StoreAsync(WaitingMail(peer).ToMessage(), timeout.Token).ConfigureAwait(false);

            var gateway = new RmsService(
                store, callsign, () => [$"Winlink RMS gateway for {callsign}."]);

            await using var listener = new RmsTelnetListener(
                gateway, IPAddress.Loopback, 0, password: "",
                idleTimeout: TimeSpan.FromSeconds(30));

            listener.Start();

            var delivered = await DialAsync(
                listener.Port, callsign, peer, transcript, failures, timeout.Token)
                .ConfigureAwait(false);

            Check(callsign, peer, store, delivered, transcript, failures);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            failures.Add($"The session did not finish within {SessionTimeout.TotalSeconds:0} seconds.");
        }
        catch (Exception ex) when (ex is SocketException or IOException or FormatException)
        {
            failures.Add($"The session could not run: {ex.Message}");
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch (IOException) { }
        }

        return new RmsSelfTestReport(
            callsign, peer, failures,
            new RmsTranscriptFile(
                "RMS self-test", callsign, peer,
                [WaitingMail(peer)], Page: [], transcript).Render());
    }

    /// <summary>The message waiting for the test station, with everything fixed.</summary>
    private static TranscriptMail WaitingMail(string peer) => new(
        WaitingMid, "M0XYZ", peer, FixtureDate, WaitingSubject,
        "Held for the station that dials in.");

    /// <summary>The message the test station offers, as the caller's own outbound mail.</summary>
    private static FbbOutboundMessage OfferedMail(string callsign, string peer)
    {
        var message = new BbsMessage
        {
            Mid = OfferedMid,
            From = peer,
            To = [callsign],
            Subject = OfferedSubject,
            Body = "Sent to the gateway by its own self-test.\r",
            Date = FixtureDate,
        };

        return new FbbOutboundMessage
        {
            MessageType = 'P',
            From = peer,
            AtBbs = callsign,
            To = callsign,
            Bid = OfferedMid,
            Title = OfferedSubject,
            Body = Encoding.ASCII.GetBytes(message.Body),
            B2Object = message.ToB2().Encode(),
        };
    }

    /// <summary>Logs in over loopback and runs the protocol, recording both sides.</summary>
    private static async Task<List<B2Message>> DialAsync(
        int port, string callsign, string peer, RmsTranscript transcript,
        List<string> failures, CancellationToken cancellationToken)
    {
        var delivered = new List<B2Message>();
        var answers = new List<FsAnswerKind>();

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken).ConfigureAwait(false);

        using NetworkStream stream = client.GetStream();

        // The login is transport, like the AX.25 link: it is checked here but
        // not recorded, because a transcript is the B2F session itself and must
        // replay through the gateway without a listener in front of it.
        string prompt = Encoding.ASCII.GetString(
            await ReadAsync(stream, transcript, cancellationToken, record: false).ConfigureAwait(false));

        if (!prompt.Contains("Callsign", StringComparison.OrdinalIgnoreCase))
            failures.Add("The listener did not ask for a callsign; Pat and Winlink Express would give up here.");

        await SendAsync(stream, transcript, Encoding.ASCII.GetBytes(peer + "\r"), cancellationToken,
            record: false).ConfigureAwait(false);

        prompt = Encoding.ASCII.GetString(
            await ReadAsync(stream, transcript, cancellationToken, record: false).ConfigureAwait(false));

        if (!prompt.Contains("Password", StringComparison.OrdinalIgnoreCase))
            failures.Add("The listener did not ask for a password after the callsign.");

        await SendAsync(stream, transcript, Encoding.ASCII.GetBytes("\r"), cancellationToken,
            record: false).ConfigureAwait(false);

        var session = new FbbSession(
            new FbbSessionConfig
            {
                Role = FbbRole.Caller,
                OwnCallsign = peer,
                SidVersion = "0.13",
                OfferB2 = true,
            },
            [OfferedMail(callsign, peer)]);

        await SendAsync(stream, transcript, Join(Pump(session, new FbbStart(), delivered, answers)),
            cancellationToken).ConfigureAwait(false);

        for (int round = 0; round < 40 && !Ended(session); round++)
        {
            byte[] fromGateway = await ReadAsync(stream, transcript, cancellationToken)
                .ConfigureAwait(false);

            // Nothing came back and the link is still open: the gateway is
            // waiting for us as much as we are for it.
            if (fromGateway.Length == 0) break;

            byte[] toGateway = Join(Pump(session, new FbbPeerData(fromGateway), delivered, answers));

            if (toGateway.Length > 0)
                await SendAsync(stream, transcript, toGateway, cancellationToken).ConfigureAwait(false);
        }

        return delivered;
    }

    private static bool Ended(FbbSession session) =>
        session.Phase is FbbSessionPhase.Finished or FbbSessionPhase.Failed;

    private static void Check(
        string callsign, string peer, BbsStore store, List<B2Message> delivered,
        RmsTranscript transcript, List<string> failures)
    {
        if (!HasGatewaySid(transcript.Chunks
                .Where(chunk => !chunk.FromPeer)
                .Select(chunk => chunk.Text)))
            failures.Add("The gateway never sent a SID, so a B2F client would not know who answered.");

        if (!delivered.Any(message => message.Subject == WaitingSubject))
            failures.Add($"The station did not collect '{WaitingSubject}'.");

        if (!store.All.Any(message =>
                string.Equals(message.Mid, OfferedMid, StringComparison.OrdinalIgnoreCase)))
            failures.Add($"The gateway did not store '{OfferedSubject}' from {peer}.");

        if (!transcript.EndedWithFq)
            failures.Add("The session did not end with FQ, so the station was left waiting on the link.");

        if (failures.Count == 0 &&
            !transcript.GatewayText.Contains(callsign, StringComparison.Ordinal))
            failures.Add($"The gateway never named {callsign} on the link.");
    }

    /// <summary>
    /// Whether the gateway sent a SID. A read is not a message: the SID and the
    /// greeting can arrive in one read, so every line is checked rather than
    /// every read. Checking whole reads failed on a loaded machine and told the
    /// sysop the gateway had not identified itself when it had.
    /// </summary>
    internal static bool HasGatewaySid(IEnumerable<string> gatewayChunks) =>
        gatewayChunks
            .SelectMany(text => text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
            .Any(LooksLikeSid);

    /// <summary>
    /// Whether a line is a B2F SID. Parsed with the library rather than by eye,
    /// so the check is against the format and not against a remembered shape.
    /// </summary>
    private static bool LooksLikeSid(string chunk)
    {
        string line = chunk.Trim();

        if (line.Length == 0 || !line.StartsWith('[')) return false;

        try
        {
            return Sid.TryParse(line, out _);
        }
        catch (Exception ex) when (ex is ArgumentException or FormatException)
        {
            return false;
        }
    }

    private static async Task<byte[]> ReadAsync(
        NetworkStream stream, RmsTranscript transcript, CancellationToken cancellationToken,
        bool record = true)
    {
        var buffer = new byte[8192];

        using var read = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        read.CancelAfter(ReadTimeout);

        try
        {
            int count = await stream.ReadAsync(buffer, read.Token).ConfigureAwait(false);
            byte[] bytes = buffer[..count];

            if (record) transcript.FromGateway(bytes);

            return bytes;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // A gateway that says nothing for ten seconds has stopped
            // answering; the checks report that rather than hanging the node.
            return [];
        }
        catch (IOException)
        {
            return [];
        }
    }

    private static async Task SendAsync(
        NetworkStream stream, RmsTranscript transcript, byte[] bytes, CancellationToken cancellationToken,
        bool record = true)
    {
        if (bytes.Length == 0) return;

        await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);

        if (record) transcript.FromPeer(bytes);
    }

    /// <summary>Drives the caller side and returns what it wants to send.</summary>
    private static List<byte[]> Pump(
        FbbSession session, FbbInput input, List<B2Message> delivered, List<FsAnswerKind> answers)
    {
        var output = new List<byte[]>();

        foreach (var action in session.Advance(input))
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
                        session,
                        new FbbProposalDecisions(proposals.Proposals.Select(_ => FsAnswer.Accept).ToArray()),
                        delivered, answers));
                    break;

                case FbbMessageDelivered message:
                    delivered.Add(B2Message.Decode(message.Body.Span));
                    break;

                case FbbOutboundResult result:
                    answers.Add(result.Answer.Kind);
                    break;
            }
        }

        return output;
    }

    private static byte[] Join(IEnumerable<byte[]> chunks) => [.. chunks.SelectMany(chunk => chunk)];
}
