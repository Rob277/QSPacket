using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Forwarding;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The CMS client, against a mock CMS that speaks the documented frames.
/// <para>
/// No Winlink key exists here, so the live CMS is out of reach. What can be
/// proven off line is everything up to acceptance: TLS, the SID/challenge
/// exchange, the exact Paclink-derived response, the forwarder list, and a real
/// B2F handoff in both directions. The mock rejects a wrong response, so the
/// "code done, credential pending" claim is testable rather than asserted.
/// </para>
/// </summary>
public sealed class CmsTests : IDisposable
{
    private const string Gateway = "GB7TST-10";
    private const string Password = "FOOBAR";
    private const string Challenge = "23753528";

    private readonly string _dir =
        Path.Combine(Path.GetTempPath(), "qspacket-cms-" + Guid.NewGuid().ToString("N"));

    public CmsTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    [Theory]
    [InlineData("23753528", "FOOBAR", "72768415")]
    [InlineData("23753528", "FooBar", "95074758")]
    public void TheResponseMatchesWl2kGo(string challenge, string password, string expected)
    {
        Assert.Equal(expected, CmsSecureLogin.Response(challenge, password));
    }

    [Fact]
    public async Task MailCrossesTheCmsLinkBothWays()
    {
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();

        await store.StoreAsync(new BbsMessage
        {
            Mid = "0001_GB7TST",
            From = Gateway,
            To = ["N1CALL"],
            Subject = "Outbound to the CMS",
            Body = "From the gateway.\r",
            Date = "2026/12/08 10:00",
        });

        await using var cms = new MockCms(Password);
        cms.Start();

        var client = new CmsClient(
            new CmsOptions(Gateway, Password, "127.0.0.1", cms.Port,
                CertificateValidation: (_, _, _, _) => true),
            store);

        CmsResult result = await client.ExchangeAsync();

        Assert.Null(result.Failure);
        Assert.True(result.LoggedIn);
        Assert.Equal(1, result.Sent);
        Assert.Equal(1, result.Received);
        Assert.Contains(Gateway, result.Forwarders);

        BbsMessage outbound = store.All.Single(m => m.Mid == "0001_GB7TST");
        Assert.True(outbound.HasBeenForwardedTo("WL2K"));

        BbsMessage inbound = Assert.Single(store.All, m => m.Mid == "CMS0001");
        Assert.Equal("Mail from the CMS", inbound.Subject);
        Assert.Equal("From the network.\r", inbound.Body);
    }

    [Fact]
    public async Task ProbeAcceptsTheLoginWithoutTouchingMail()
    {
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();

        await using var cms = new MockCms(Password);
        cms.Start();

        var client = new CmsClient(
            new CmsOptions(Gateway, Password, "127.0.0.1", cms.Port,
                CertificateValidation: (_, _, _, _) => true),
            store);

        CmsResult result = await client.ProbeAsync();

        Assert.True(result.Success, result.Failure);
        Assert.Equal(0, result.Sent);
        Assert.Equal(0, result.Received);
        Assert.Empty(store.All);
    }

    [Fact]
    public async Task ProbeRejectsAWrongPassword()
    {
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();

        await using var cms = new MockCms(Password);
        cms.Start();

        var client = new CmsClient(
            new CmsOptions(Gateway, "WRONG", "127.0.0.1", cms.Port,
                CertificateValidation: (_, _, _, _) => true),
            store);

        CmsResult result = await client.ProbeAsync();

        Assert.False(result.Success);
        Assert.NotNull(result.Failure);
        Assert.Empty(store.All);
    }

    [Fact]
    public async Task AWrongPasswordIsRejectedAndNothingIsMarkedSent()
    {
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();

        await store.StoreAsync(new BbsMessage
        {
            Mid = "0002_GB7TST",
            From = Gateway,
            To = ["N1CALL"],
            Subject = "Must not be sent",
            Body = "Held.\r",
            Date = "2026/12/08 10:00",
        });

        await using var cms = new MockCms(Password);
        cms.Start();

        var client = new CmsClient(
            new CmsOptions(Gateway, "WRONG", "127.0.0.1", cms.Port,
                CertificateValidation: (_, _, _, _) => true),
            store);

        CmsResult result = await client.ExchangeAsync();

        Assert.False(result.LoggedIn);
        Assert.NotNull(result.Failure);
        Assert.Equal(0, result.Sent);
        Assert.False(store.All.Single().HasBeenForwardedTo("WL2K"));
    }

    /// <summary>
    /// The CMS sends the challenge and then waits. A client that waits for the
    /// prompt before answering would hang here; the real CMS behaves this way.
    /// </summary>
    [Fact]
    public async Task TheChallengeIsAnsweredBeforeThePromptArrives()
    {
        var store = new BbsStore(Path.Combine(_dir, "bbs.json"), Gateway);
        await store.LoadAsync();

        await using var cms = new MockCms(Password);
        cms.Start();

        var client = new CmsClient(
            new CmsOptions(Gateway, Password, "127.0.0.1", cms.Port,
                CertificateValidation: (_, _, _, _) => true),
            store);

        CmsResult result = await client.ExchangeAsync();

        Assert.True(result.LoggedIn, result.Failure);
        Assert.Null(result.Failure);
        Assert.Contains(Gateway, result.Forwarders);
    }

    /// <summary>
    /// A one-session CMS over TLS: greeting, challenge, then the B2F answerer
    /// side, with one message for the gateway waiting.
    /// </summary>
    private sealed class MockCms : IAsyncDisposable
    {
        private readonly string _password;
        private readonly X509Certificate2 _certificate;
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private Task? _serve;

        public MockCms(string password)
        {
            _password = password;

            using RSA rsa = RSA.Create(2048);
            var request = new CertificateRequest(
                "CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(
                new X509BasicConstraintsExtension(false, false, 0, false));

            using X509Certificate2 generated = request.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));

            _certificate = new X509Certificate2(
                generated.Export(X509ContentType.Pfx), "", X509KeyStorageFlags.Exportable);
        }

        public int Port { get; private set; }

        public void Start()
        {
            _listener.Start();
            Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
            _serve = ServeAsync();
        }

        private async Task ServeAsync()
        {
            using TcpClient client = await _listener.AcceptTcpClientAsync();
            using var ssl = new SslStream(client.GetStream(), false);

            await ssl.AuthenticateAsServerAsync(
                new SslServerAuthenticationOptions
                {
                    ServerCertificate = _certificate,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                });

            var reader = new LineReader(ssl);

            // The real CMS sends the challenge and waits. A client that waits
            // for the prompt before answering would hang here.
            await WriteAsync(ssl, $"[WL2K-5.0-B2FWIHJM$]\r;PQ: {Challenge}\r");

            string forward = await reader.ReadLineAsync();
            Assert.StartsWith(";FW:", forward);

            string sid = await reader.ReadLineAsync();
            Assert.StartsWith("[PDN-", sid);
            Assert.Contains("B2F", sid);

            string response = await reader.ReadLineAsync();
            Assert.StartsWith(";PR: ", response);

            string comment = await reader.ReadLineAsync();
            Assert.Contains($"DE {Gateway}", comment);

            // Validate before granting the prompt, as the CMS does: a probe
            // that stops at the prompt must not read acceptance into a refusal.
            if (!string.Equals(response[5..].Trim(),
                    CmsSecureLogin.Response(Challenge, _password), StringComparison.Ordinal))
            {
                await WriteAsync(ssl, "*** Secure login failed\r");
                return;
            }

            await WriteAsync(ssl, $";FW: {Gateway} N0CALL\rCMS via {Gateway} >\r");

            BbsMessage inbound = new()
            {
                Mid = "CMS0001",
                From = "M0XYZ",
                To = [Gateway],
                Subject = "Mail from the CMS",
                Body = "From the network.\r",
                Date = "2026/12/08 10:00",
            };

            var offer = new FbbOutboundMessage
            {
                MessageType = 'P',
                From = inbound.From,
                AtBbs = "WL2K",
                To = Gateway,
                Bid = inbound.Mid,
                Title = inbound.Subject,
                Body = Encoding.ASCII.GetBytes(inbound.Body),
                B2Object = inbound.ToB2().Encode(),
            };

            var protocol = new FbbSession(
                new FbbSessionConfig
                {
                    Role = FbbRole.Answerer,
                    OwnCallsign = "WL2K",
                    SidVersion = "5.0",
                    OfferB2 = true,
                    // The greeting above is this host's handshake.
                    SidAlreadySent = true,
                },
                [offer]);

            var received = new List<B2Message>();
            var pump = new FbbSessionPump(protocol, new Host(received));

            foreach (byte[] chunk in await pump.StartAsync()) await WriteAsync(ssl, chunk);

            // The client's login lines are comments to B2F, except the SID.
            foreach (byte[] chunk in await pump.ReceiveAsync(
                Encoding.ASCII.GetBytes(sid + "\r" + response + "\r" + comment + "\r")))
                await WriteAsync(ssl, chunk);

            var buffer = new byte[8192];

            while (!pump.IsComplete)
            {
                int read = await reader.ReadAsync(buffer);

                if (read == 0) break;

                foreach (byte[] chunk in await pump.ReceiveAsync(buffer.AsMemory(0, read)))
                    await WriteAsync(ssl, chunk);
            }
        }

        private static async Task WriteAsync(Stream stream, string text) =>
            await WriteAsync(stream, Encoding.ASCII.GetBytes(text));

        private static async Task WriteAsync(Stream stream, byte[] bytes)
        {
            if (bytes.Length == 0) return;

            await stream.WriteAsync(bytes);
            await stream.FlushAsync();
        }

        public async ValueTask DisposeAsync()
        {
            _listener.Stop();

            if (_serve is not null)
            {
                try { await _serve.WaitAsync(TimeSpan.FromSeconds(5)); }
                catch (Exception) { /* the session reports its own failure */ }
            }

            _certificate.Dispose();
        }

        private sealed class Host(List<B2Message> received) : IFbbExchangeHost
        {
            public FsAnswer Decide(Proposal proposal) => FsAnswer.Accept;

            public Task<FbbReceiveOutcome> ReceiveAsync(
                FbbMessageDelivered delivered, CancellationToken cancellationToken)
            {
                received.Add(B2Message.Decode(delivered.Body.Span));
                return Task.FromResult(FbbReceiveOutcome.Stored);
            }

            public Task<bool> CommitAsync(string bid, CancellationToken cancellationToken) =>
                Task.FromResult(true);
        }

        private sealed class LineReader(Stream stream)
        {
            private readonly List<byte> _buffer = [];

            public async Task<int> ReadAsync(byte[] buffer)
            {
                if (_buffer.Count > 0)
                {
                    int take = Math.Min(buffer.Length, _buffer.Count);
                    _buffer.CopyTo(0, buffer, 0, take);
                    _buffer.RemoveRange(0, take);
                    return take;
                }

                return await stream.ReadAsync(buffer);
            }

            public async Task<string> ReadLineAsync()
            {
                while (true)
                {
                    int newline = _buffer.IndexOf((byte)'\n');
                    int carriage = _buffer.IndexOf((byte)'\r');
                    int end = newline < 0 ? carriage : carriage < 0 ? newline : Math.Min(newline, carriage);

                    if (end >= 0)
                    {
                        string line = Encoding.ASCII.GetString(_buffer.GetRange(0, end).ToArray());
                        _buffer.RemoveRange(0, end + 1);
                        return line;
                    }

                    var bytes = new byte[512];
                    int read = await stream.ReadAsync(bytes);
                    if (read == 0) return "";
                    _buffer.AddRange(bytes.AsSpan(0, read).ToArray());
                }
            }
        }
    }
}
