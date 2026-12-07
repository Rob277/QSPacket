using System.Net;
using System.Security.Cryptography;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The model download path. Every test here runs against a stubbed handler:
/// nothing in this suite may reach a real network, and one test asserts that
/// resolution never starts a download at all.
/// </summary>
public sealed class ModelDownloaderTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "qspacket-download", Path.GetRandomFileName());

    private readonly string _models;

    public ModelDownloaderTests()
    {
        _models = Path.Combine(_root, ModelCatalog.FolderName);
        Directory.CreateDirectory(_models);
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { /* a leftover temp folder must not fail a test run */ }
    }

    private static readonly byte[] Payload =
        Enumerable.Range(0, 4096).Select(i => (byte)i).ToArray();

    private string Destination => Path.Combine(_models, "test-model.gguf");
    private string Partial => Destination + ".part";

    private static string HashOf(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));

    private static ModelCatalogEntry Entry(
        string? url = "https://models.example/test-model.gguf",
        string? hash = null,
        long approxBytes = 4096) =>
        new()
        {
            Id = "test-model",
            DisplayName = "Test model",
            FileName = "test-model.gguf",
            Tier = ModelTier.Pi4,
            Licence = "Apache-2.0",
            ApproxBytes = approxBytes,
            RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
            Capability = ModelCapability.Standard,
            DownloadUrl = url,
            Sha256 = hash ?? HashOf(Payload),
        };

    private static (ModelDownloader Downloader, StubHandler Handler) Serving(byte[] payload)
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(new MemoryStream(payload, writable: false));
            content.Headers.ContentLength = payload.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        return (new ModelDownloader(new HttpClient(handler)), handler);
    }

    // ------------------------------------------------------- refusal before any request

    [Fact]
    public async Task EntryWithoutAPinnedUrl_IsRefusedBeforeAnyRequest()
    {
        var (downloader, handler) = Serving(Payload);

        var result = await downloader.DownloadAsync(Entry(url: null), _models);

        Assert.False(result.Succeeded);
        Assert.Contains("no pinned download URL", result.FailureReason);
        Assert.DoesNotContain("SHA-256", result.FailureReason);
        Assert.Equal(0, handler.Calls);
        Assert.False(File.Exists(Destination));
    }

    [Fact]
    public async Task EntryWithoutAPinnedHash_IsRefusedBeforeAnyRequest()
    {
        var (downloader, handler) = Serving(Payload);

        var result = await downloader.DownloadAsync(Entry(hash: ""), _models);

        Assert.False(result.Succeeded);
        Assert.Contains("no pinned SHA-256", result.FailureReason);
        Assert.DoesNotContain("download URL", result.FailureReason);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task NotEnoughFreeSpace_IsRefusedBeforeAnyRequest()
    {
        var (downloader, handler) = Serving(Payload);

        // Saturates the requirement far above any real disk.
        var result = await downloader.DownloadAsync(Entry(approxBytes: long.MaxValue / 4), _models);

        Assert.False(result.Succeeded);
        Assert.Contains("free space", result.FailureReason);
        Assert.Equal(0, handler.Calls);
        Assert.False(File.Exists(Destination));
    }

    // --------------------------------------------------------------- verification

    [Fact]
    public async Task HashMismatch_IsRefusedAndLeavesNothingBehind()
    {
        var (downloader, _) = Serving(Payload);
        string wrongHash = HashOf([1, 2, 3, 4]);

        var result = await downloader.DownloadAsync(Entry(hash: wrongHash), _models);

        Assert.False(result.Succeeded);
        Assert.Contains("SHA-256", result.FailureReason);
        Assert.False(File.Exists(Destination), "a file that failed verification must not be installed");
        Assert.False(File.Exists(Partial), "the .part file must be cleaned up");
    }

    [Fact]
    public async Task HashMismatch_LeavesAnExistingModelUntouched()
    {
        byte[] existing = [9, 9, 9];
        await File.WriteAllBytesAsync(Destination, existing);

        var (downloader, _) = Serving(Payload);
        var result = await downloader.DownloadAsync(Entry(hash: HashOf([7, 7, 7])), _models);

        Assert.False(result.Succeeded);
        Assert.Equal(existing, await File.ReadAllBytesAsync(Destination));
    }

    [Fact]
    public async Task SuccessfulDownload_InstallsTheVerifiedFile()
    {
        var (downloader, handler) = Serving(Payload);

        var result = await downloader.DownloadAsync(Entry(), _models);

        Assert.True(result.Succeeded);
        Assert.Equal(1, handler.Calls);
        Assert.Equal(Payload.Length, result.Bytes);
        Assert.Equal(Destination, result.Path);
        Assert.Equal(Payload, await File.ReadAllBytesAsync(Destination));
        Assert.False(File.Exists(Partial), "the .part file must not survive a successful install");
    }

    // ------------------------------------------------------------- interruptions

    [Fact]
    public async Task InterruptedDownload_LeavesNoUsableFile()
    {
        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(new PartialThenFailStream(Payload, failAfter: 1024));
            content.Headers.ContentLength = Payload.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await new ModelDownloader(new HttpClient(handler))
            .DownloadAsync(Entry(), _models);

        Assert.False(result.Succeeded);
        Assert.Contains("could not be written", result.FailureReason);
        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists(Partial), "an interrupted download must not leave a .part file");
    }

    [Fact]
    public async Task CancelledDownload_LeavesNoPartialFile()
    {
        using var cts = new CancellationTokenSource();

        var handler = new StubHandler(_ =>
        {
            var content = new StreamContent(
                new PartialThenFailStream(Payload, failAfter: 1024, cancel: true, beforeFail: cts.Cancel));
            content.Headers.ContentLength = Payload.Length;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = content };
        });

        var result = await new ModelDownloader(new HttpClient(handler))
            .DownloadAsync(Entry(), _models, cancellationToken: cts.Token);

        Assert.True(result.WasCancelled);
        Assert.False(File.Exists(Destination));
        Assert.False(File.Exists(Partial));
    }

    // ------------------------------------------------------------------- offline

    [Fact]
    public void OfflineRun_FindsThePortableModelWithoutTouchingTheNetwork()
    {
        // A model already beside the application is used with no download, no
        // request and no prompt: this is the air-gapped install path.
        File.WriteAllBytes(Path.Combine(_models, ModelCatalog.DefaultFileName), Payload);

        var handler = new StubHandler(_ => throw new InvalidOperationException("no request expected"));
        _ = new ModelDownloader(new HttpClient(handler));

        var location = ModelResolver.Resolve("", Path.GetDirectoryName(_models));

        Assert.Equal(ModelSource.PortableFile, location.Source);
        Assert.Equal(0, handler.Calls);
    }

    // -------------------------------------------------------------------- stubs

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _respond;

        public StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) => _respond = respond;

        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(_respond(request));
        }
    }

    /// <summary>
    /// Serves some of the payload, then fails — the shape of a dropped
    /// connection or a cancelled read in the middle of a large file.
    /// </summary>
    private sealed class PartialThenFailStream : Stream
    {
        private readonly byte[] _data;
        private readonly int _failAfter;
        private readonly bool _cancel;
        private readonly Action? _beforeFail;
        private int _position;

        public PartialThenFailStream(byte[] data, int failAfter, bool cancel = false, Action? beforeFail = null)
        {
            _data = data;
            _failAfter = failAfter;
            _cancel = cancel;
            _beforeFail = beforeFail;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => _position; set => throw new NotSupportedException(); }

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException("async only");

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (_position >= _failAfter || _position >= _data.Length)
            {
                _beforeFail?.Invoke();

                return _cancel
                    ? ValueTask.FromException<int>(new OperationCanceledException(cancellationToken))
                    : ValueTask.FromException<int>(new IOException("The connection was reset."));
            }

            int count = Math.Min(Math.Min(buffer.Length, _failAfter - _position), _data.Length - _position);
            _data.AsSpan(_position, count).CopyTo(buffer.Span);
            _position += count;

            return ValueTask.FromResult(count);
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(new Memory<byte>(buffer, offset, count), cancellationToken).AsTask();

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
