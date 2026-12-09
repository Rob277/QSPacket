using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Forwarding;

namespace QSPacket.Core.Rms;

/// <summary>How to reach the CMS and which account signs in.</summary>
public sealed record CmsOptions(
    string Callsign,
    string Password,
    string Host = "cms.winlink.org",
    int Port = 8772,
    bool UseTls = true,
    TimeSpan? ConnectTimeout = null,
    RemoteCertificateValidationCallback? CertificateValidation = null)
{
    public string PeerCallsign { get; init; } = "WL2K";

    /// <summary>Maidenhead locator sent in the login comment line. Optional.</summary>
    public string Locator { get; init; } = "";

    public TimeSpan Timeout => ConnectTimeout ?? TimeSpan.FromSeconds(30);
}

/// <summary>What one CMS exchange did.</summary>
public sealed record CmsResult(
    bool LoggedIn,
    IReadOnlyList<string> Forwarders,
    int Sent,
    int Received,
    string? Failure)
{
    public bool Success => LoggedIn && Failure is null;
}

/// <summary>
/// The gateway's side of the Winlink CMS link: TLS to the CMS, the secure-login
/// exchange, and a normal B2F session in the calling role.
/// <para>
/// The CMS is reached at <c>cms.winlink.org:8772</c> with the gateway's account
/// password. Login happens before B2F: the CMS sends its SID and a
/// <c>;PQ:</c> challenge, the gateway answers with its own SID and the
/// <c>;PR:</c> response, and only then do proposals flow. Packet.Fbb has no
/// password phase of its own, so this class performs the login on the raw
/// stream and then seeds the B2F session with the transcript it already read.
/// </para>
/// <para>
/// The credential is deliberately not logged, and a CMS that rejects the login
/// leaves the mailbox untouched.
/// </para>
/// </summary>
public sealed class CmsClient
{
    private const string CmsPeer = "WL2K";

    private readonly CmsOptions _options;

    /// <summary>
    /// Null for a login probe, which exchanges no mail and so needs no mailbox.
    /// </summary>
    private readonly BbsStore? _store;
    private readonly Action<string>? _log;
    private readonly Dictionary<string, int> _offerNumbers = new(StringComparer.OrdinalIgnoreCase);

    public CmsClient(CmsOptions options, BbsStore store, Action<string>? log = null)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _store = store;
        _log = log;

        if (string.IsNullOrWhiteSpace(options.Callsign))
            throw new ArgumentException("A CMS callsign is required.", nameof(options));

        if (string.IsNullOrWhiteSpace(options.Host))
            throw new ArgumentException("A CMS host is required.", nameof(options));
    }

    /// <summary>
    /// Proves a login without a mailbox: the same TLS connection and secure
    /// login as a relay run, then a disconnect. Nothing is offered or changed.
    /// <para>
    /// This is what the Setup window's "Test login" button calls, so a sysop can
    /// check a password on the spot rather than waiting for the relay.
    /// </para>
    /// </summary>
    public static Task<CmsResult> ProbeLoginAsync(
        CmsOptions options, CancellationToken cancellationToken = default)
    {
        var client = new CmsClient(options, store: null);

        return client.ProbeAsync(cancellationToken);
    }

    /// <summary>The mailbox, when one was given. A probe never asks for it.</summary>
    private BbsStore Store =>
        _store ?? throw new InvalidOperationException(
            "A mailbox is required to exchange mail with the CMS.");

    /// <summary>
    /// Signs in and stops. Nothing is offered, stored or marked sent, so a
    /// sysop can prove the account password and gateway authorisation without
    /// touching mail. The CMS may still refuse at the first proposal; this
    /// answers the login question only.
    /// </summary>
    public async Task<CmsResult> ProbeAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);

        TcpClient client = new();

        try
        {
            await client.ConnectAsync(_options.Host, _options.Port, timeout.Token)
                .ConfigureAwait(false);

            await using Stream stream = await OpenStreamAsync(client, timeout.Token)
                .ConfigureAwait(false);

            var login = await LoginAsync(stream, timeout.Token).ConfigureAwait(false);

            return login.Failure is null
                ? new CmsResult(true, login.Forwarders, 0, 0, null)
                : new CmsResult(false, login.Forwarders, 0, 0, login.Failure);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CmsResult(
                false, [], 0, 0,
                $"CMS connection to {_options.Host}:{_options.Port} timed out after " +
                $"{_options.Timeout.TotalSeconds:0}s.");
        }
        catch (Exception ex) when (ex is SocketException or IOException or AuthenticationException)
        {
            return new CmsResult(false, [], 0, 0, $"CMS connection failed: {ex.Message}");
        }
        finally
        {
            client.Dispose();
        }
    }

    public async Task<CmsResult> ExchangeAsync(CancellationToken cancellationToken = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_options.Timeout);

        TcpClient client = new();

        try
        {
            await client.ConnectAsync(_options.Host, _options.Port, timeout.Token)
                .ConfigureAwait(false);

            await using Stream stream = await OpenStreamAsync(client, timeout.Token)
                .ConfigureAwait(false);

            var login = await LoginAsync(stream, timeout.Token).ConfigureAwait(false);

            if (login.Failure is not null)
                return new CmsResult(false, login.Forwarders, 0, 0, login.Failure);

            return await RunSessionAsync(stream, login, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new CmsResult(
                false, [], 0, 0,
                $"CMS connection to {_options.Host}:{_options.Port} timed out after " +
                $"{_options.Timeout.TotalSeconds:0}s.");
        }
        catch (Exception ex) when (ex is SocketException or IOException or AuthenticationException)
        {
            return new CmsResult(false, [], 0, 0, $"CMS connection failed: {ex.Message}");
        }
    }

    private async Task<Stream> OpenStreamAsync(TcpClient client, CancellationToken cancellationToken)
    {
        NetworkStream network = client.GetStream();

        if (!_options.UseTls) return network;

        var ssl = new SslStream(network, leaveInnerStreamOpen: false, _options.CertificateValidation);

        await ssl.AuthenticateAsClientAsync(
            new SslClientAuthenticationOptions
            {
                TargetHost = _options.Host,
                EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
            },
            cancellationToken).ConfigureAwait(false);

        return ssl;
    }

    private async Task<LoginResult> LoginAsync(Stream stream, CancellationToken cancellationToken)
    {
        var reader = new CmsLineReader(stream);
        string? peerSid = null;
        string? challenge = null;
        string prompt = "";
        var forwarders = new List<string>();

        // Read the CMS's opening until the password challenge (which must be
        // answered now) or the prompt (no password was requested). The CMS
        // waits for the response, so waiting for its prompt first would
        // deadlock both ends until the timeout.
        while (true)
        {
            string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

            if (line is null)
                return new LoginResult(false, peerSid, prompt, forwarders,
                    "The CMS closed the connection before the login finished.", []);

            if (line.Length == 0) continue;

            if (line.StartsWith("***", StringComparison.Ordinal))
                return new LoginResult(false, peerSid, prompt, forwarders,
                    line.TrimStart('*').Trim(), []);

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                peerSid = line;
                continue;
            }

            if (line.StartsWith(";PQ:", StringComparison.OrdinalIgnoreCase))
            {
                challenge = line[4..].Trim();
                break;
            }

            if (line.StartsWith(";FW:", StringComparison.OrdinalIgnoreCase))
            {
                forwarders.AddRange(line[4..]
                    .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                continue;
            }

            if (IsPrompt(line))
            {
                prompt = line;
                break;
            }
        }

        if (peerSid is null)
            return new LoginResult(false, null, prompt, forwarders,
                "The CMS did not identify itself with a SID.", []);

        if (challenge is not null && _options.Password.Length == 0)
            return new LoginResult(false, peerSid, prompt, forwarders,
                "The CMS requested a secure login but no Winlink password is configured.", []);

        // wl2k-go's client handshake, in order: the addresses it wants mail
        // for, its SID, the secure-login response, then an informational
        // comment. The CMS accepts proposals only after all of it.
        await WriteLineAsync(stream, $";FW: {_options.Callsign}", cancellationToken)
            .ConfigureAwait(false);

        await WriteLineAsync(stream, B2fSid.Line($"[PDN-1.0-{B2fSid.Flags}]"), cancellationToken)
            .ConfigureAwait(false);

        if (challenge is not null)
        {
            string response = CmsSecureLogin.Response(challenge, _options.Password);

            await WriteLineAsync(stream, $";PR: {response}", cancellationToken)
                .ConfigureAwait(false);
        }

        string locator = _options.Locator.Trim();
        string comment = $"; {_options.PeerCallsign} DE {_options.Callsign}" +
            (locator.Length > 0 ? $" ({locator})" : "");

        await WriteLineAsync(stream, comment, cancellationToken).ConfigureAwait(false);

        // The rest of the handshake (forwarder list, prompt) follows the
        // response, and may already be in the reader's buffer.
        if (prompt.Length == 0)
        {
            while (true)
            {
                string? line = await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false);

                if (line is null)
                    return new LoginResult(false, peerSid, prompt, forwarders,
                        "The CMS closed the connection before accepting the login.", []);

                if (line.StartsWith("***", StringComparison.Ordinal))
                    return new LoginResult(false, peerSid, prompt, forwarders,
                        line.TrimStart('*').Trim(), []);

                if (line.StartsWith(";FW:", StringComparison.OrdinalIgnoreCase))
                {
                    forwarders.AddRange(line[4..]
                        .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                    continue;
                }

                if (IsPrompt(line))
                {
                    prompt = line;
                    break;
                }
            }
        }

        return new LoginResult(
            true, peerSid, prompt, forwarders, null, reader.TakeRemainder());
    }

    private static bool IsPrompt(string line) => line.TrimEnd().EndsWith('>');

    private async Task<CmsResult> RunSessionAsync(
        Stream stream, LoginResult login, CancellationToken cancellationToken)
    {
        var protocol = new FbbSession(
            new FbbSessionConfig
            {
                Role = FbbRole.Caller,
                OwnCallsign = _options.Callsign,
                SidVersion = "1.0",
                OfferB2 = true,
            },
            Offers());

        var session = new FbbSessionPump(protocol, new CmsMailbox(this));

        IReadOnlyList<byte[]> opening = await session.StartAsync(cancellationToken)
            .ConfigureAwait(false);

        // The session has not seen the CMS's SID or prompt, because login read
        // them. Feeding them back puts it at the proposal phase; the CMS is
        // already past its own handshake, so only proposals are transmitted.
        var replay = new List<byte[]>
        {
            Encoding.ASCII.GetBytes(login.PeerSid + "\r"),
            Encoding.ASCII.GetBytes(login.Prompt + "\r"),
        };

        foreach (byte[] chunk in replay)
            opening = opening.Concat(
                await session.ReceiveAsync(chunk, cancellationToken).ConfigureAwait(false)).ToArray();

        if (login.Leftover.Length > 0)
        {
            opening = opening.Concat(
                await session.ReceiveAsync(login.Leftover, cancellationToken)
                    .ConfigureAwait(false)).ToArray();
        }

        await WriteAsync(stream, WithoutSid(opening), cancellationToken).ConfigureAwait(false);

        var buffer = new byte[8192];

        while (!session.IsComplete)
        {
            int read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0) break;

            var output = await session.ReceiveAsync(buffer.AsMemory(0, read), cancellationToken)
                .ConfigureAwait(false);

            await WriteAsync(stream, output, cancellationToken).ConfigureAwait(false);
        }

        string? failure = session.Failure;

        if (failure is null && !session.IsComplete)
            failure = "The CMS closed the connection before the exchange finished.";

        // A rejected login arrives as a "***" line; it is a login failure even
        // though the connection itself worked.
        bool loginFailed = failure is not null &&
            (failure.Contains("login", StringComparison.OrdinalIgnoreCase) ||
             failure.Contains("password", StringComparison.OrdinalIgnoreCase));

        _log?.Invoke(
            $"CMS {_options.Host} with {CmsPeer}: " +
            $"{session.Sent} sent, {session.Received} received" +
            (failure is null ? "" : $" ({failure})"));

        return new CmsResult(
            !loginFailed, login.Forwarders, session.Sent, session.Received, failure);
    }

    /// <summary>
    /// Mail this gateway hands to the CMS: private messages not yet offered
    /// there. Every destination goes through the CMS, including other Winlink
    /// calls, because the CMS owns delivery beyond this station.
    /// </summary>
    private List<FbbOutboundMessage> Offers()
    {
        var offers = new List<FbbOutboundMessage>();

        foreach (BbsMessage message in Store.All.OrderBy(m => m.Number))
        {
            if (message.Killed || message.Type != B2MessageType.Private) continue;
            if (message.HasBeenForwardedTo(CmsPeer)) continue;

            byte[] encoded = message.ToB2().Encode();
            if (encoded.Length > FbbSessionPump.MaximumMessageBytes) continue;

            offers.Add(new FbbOutboundMessage
            {
                MessageType = 'P',
                From = message.From,
                AtBbs = CmsPeer,
                To = message.ToSummary,
                Bid = message.Mid,
                Title = message.Subject,
                Body = Encoding.ASCII.GetBytes(message.Body),
                B2Object = encoded,
            });

            _offerNumbers[message.Mid] = message.Number;
        }

        return offers;
    }

    /// <summary>The gateway's answers while exchanging with the CMS.</summary>
    private sealed class CmsMailbox : IFbbExchangeHost
    {
        private readonly CmsClient _owner;

        public CmsMailbox(CmsClient owner) => _owner = owner;

        public FsAnswer Decide(Proposal proposal)
        {
            if (!FbbProposals.TryIdentity(proposal, out string? mid, out _)) return FsAnswer.Defer;

            if (string.IsNullOrWhiteSpace(mid) || mid.Length > 80 || mid.Any(char.IsControl))
                return FsAnswer.Defer;

            if (FbbProposals.Size(proposal) > FbbSessionPump.MaximumMessageBytes)
                return FsAnswer.Defer;

            return _owner.Store.ContainsMid(mid) ? FsAnswer.AlreadyHave : FsAnswer.Accept;
        }

        public async Task<FbbReceiveOutcome> ReceiveAsync(
            FbbMessageDelivered delivered, CancellationToken cancellationToken)
        {
            if (!FbbProposals.TryIdentity(delivered.Proposal, out string? mid, out string? sender))
                return FbbReceiveOutcome.Rejected;

            if (mid is null || delivered.Body.Length > FbbSessionPump.MaximumMessageBytes)
                return FbbReceiveOutcome.Rejected;

            try
            {
                var b2 = B2Message.Decode(delivered.Body.Span);

                if (!string.Equals(b2.Mid, mid, StringComparison.OrdinalIgnoreCase))
                    return FbbReceiveOutcome.Rejected;

                if (!string.IsNullOrWhiteSpace(sender) &&
                    !string.Equals(b2.From, sender, StringComparison.OrdinalIgnoreCase))
                    return FbbReceiveOutcome.Rejected;

                if (_owner.Store.ContainsMid(mid)) return FbbReceiveOutcome.AlreadyHeld;

                BbsMessage message = BbsMessage.FromB2(b2, 0);
                var stored = await _owner.Store.StoreForwardedAsync(
                    message, CmsPeer, cancellationToken).ConfigureAwait(false);

                return stored is null ? FbbReceiveOutcome.AlreadyHeld : FbbReceiveOutcome.Stored;
            }
            catch (Exception ex) when (
                ex is ArgumentException or FormatException or InvalidDataException or OverflowException)
            {
                return FbbReceiveOutcome.Rejected;
            }
        }

        public async Task<bool> CommitAsync(string bid, CancellationToken cancellationToken)
        {
            if (!_owner._offerNumbers.TryGetValue(bid, out int number)) return false;

            return await _owner.Store.MarkForwardedAsync(number, CmsPeer, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Drops the session's SID: login already sent one, and a second would be a
    /// protocol surprise for the CMS.
    /// </summary>
    private static IReadOnlyList<byte[]> WithoutSid(IReadOnlyList<byte[]> chunks)
    {
        var kept = new List<byte[]>();

        foreach (byte[] chunk in chunks)
        {
            ReadOnlySpan<byte> body = chunk;

            if (body.Length > 0 && body[^1] == (byte)'\r') body = body[..^1];

            if (body.Length >= 2 && body[0] == (byte)'[' && body[^1] == (byte)']') continue;

            kept.Add(chunk);
        }

        return kept;
    }

    private static async Task WriteAsync(
        Stream stream, IReadOnlyList<byte[]> chunks, CancellationToken cancellationToken)
    {
        foreach (byte[] chunk in chunks)
            if (chunk.Length > 0)
                await stream.WriteAsync(chunk, cancellationToken).ConfigureAwait(false);

        await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
    }

    private static Task WriteLineAsync(
        Stream stream, string line, CancellationToken cancellationToken) =>
        WriteAsync(stream, [Encoding.ASCII.GetBytes(line + "\r")], cancellationToken);

    private sealed record LoginResult(
        bool LoggedIn,
        string? PeerSid,
        string Prompt,
        IReadOnlyList<string> Forwarders,
        string? Failure,
        byte[] Leftover);

    /// <summary>
    /// Reads CR- or LF-terminated lines without taking more from the socket than
    /// the login needs; binary B2F follows immediately afterwards.
    /// </summary>
    private sealed class CmsLineReader
    {
        private const int MaximumLineBytes = 512;

        private readonly Stream _stream;
        private readonly List<byte> _buffer = [];

        public CmsLineReader(Stream stream) => _stream = stream;

        public async Task<string?> ReadLineAsync(CancellationToken cancellationToken)
        {
            while (true)
            {
                int newline = _buffer.IndexOf((byte)'\n');
                int carriage = _buffer.IndexOf((byte)'\r');
                int end = newline < 0 ? carriage : carriage < 0 ? newline : Math.Min(newline, carriage);

                if (end >= 0)
                {
                    string line = Encoding.ASCII.GetString(_buffer.GetRange(0, end).ToArray());
                    int remove = end + 1;

                    if (_buffer[end] == (byte)'\r' && remove < _buffer.Count &&
                        _buffer[remove] == (byte)'\n')
                        remove++;

                    _buffer.RemoveRange(0, remove);
                    return line;
                }

                if (_buffer.Count > MaximumLineBytes)
                {
                    // Not a login line. Treat it as a protocol failure rather
                    // than growing without bound.
                    string line = Encoding.ASCII.GetString(_buffer.ToArray());
                    _buffer.Clear();
                    return line;
                }

                var one = new byte[256];
                int read = await _stream.ReadAsync(one, cancellationToken).ConfigureAwait(false);
                if (read == 0) return null;
                _buffer.AddRange(one.AsSpan(0, read).ToArray());
            }
        }

        /// <summary>
        /// Bytes read from the socket after the last login line. They belong to
        /// the B2F session that starts immediately afterwards, so throwing them
        /// away would lose proposals the CMS sent in the same TCP segment.
        /// </summary>
        public byte[] TakeRemainder()
        {
            byte[] remainder = _buffer.ToArray();
            _buffer.Clear();
            return remainder;
        }
    }
}
