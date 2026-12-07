using System.Net;
using System.Net.Http.Headers;

namespace QSPacket.Core.Licensing;

/// <summary>
/// Downloads the FCC amateur licence archive.
/// <para>
/// This is the only part of the licence subsystem that touches the network, and
/// it is deliberately a separate class so that fact is impossible to miss. It
/// is never called automatically: the sysop asks for it, by name, from the
/// setup screen.
/// </para>
/// <para>
/// The file is large — about 193 MB — and is written to a temporary path before
/// being moved into place, so an interrupted download cannot leave a truncated
/// archive that would fail confusingly later.
/// </para>
/// </summary>
public sealed class FccDownloader
{
    /// <summary>The weekly complete amateur licence archive.</summary>
    public const string DefaultUrl =
        "https://data.fcc.gov/download/pub/uls/complete/l_amat.zip";

    /// <summary>
    /// What the FCC is expected to serve. Used only to sanity-check the
    /// response; the download is not rejected for a different size, because the
    /// database grows slowly and a hard check would break on every refresh.
    /// </summary>
    private const long ExpectedMinimumBytes = 50L * 1024 * 1024;

    private readonly HttpClient _http;

    public FccDownloader(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.Timeout = Timeout.InfiniteTimeSpan; // large file; progress governs
    }

    /// <summary>
    /// Downloads the archive to <paramref name="destinationPath"/>.
    /// </summary>
    public async Task<DownloadResult> DownloadAsync(
        string destinationPath,
        string url = DefaultUrl,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationPath))
            return DownloadResult.Failed("No destination path was given.");

        string directory = Path.GetDirectoryName(destinationPath) ?? ".";
        Directory.CreateDirectory(directory);

        string tempPath = destinationPath + ".part";

        try
        {
            using var response = await _http.GetAsync(
                url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);

            if (!response.IsSuccessStatusCode)
            {
                return DownloadResult.Failed(
                    $"The FCC server returned {(int)response.StatusCode} {response.ReasonPhrase}. " +
                    "Try again later, or download the file yourself and use Import from file.");
            }

            long? total = response.Content.Headers.ContentLength;

            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using var destination = File.Create(tempPath);

            var buffer = new byte[81920];
            long received = 0;
            long lastReport = 0;
            var lastReportTime = DateTime.UtcNow;

            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
            {
                await destination.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                received += read;

                // Report at most a few times a second: a 193 MB download at
                // 80 KB per read would otherwise raise tens of thousands of
                // progress events for no benefit.
                bool due = (DateTime.UtcNow - lastReportTime).TotalMilliseconds > 250;
                if (due && received - lastReport > 1_000_000)
                {
                    lastReport = received;
                    lastReportTime = DateTime.UtcNow;

                    string message = total is > 0
                        ? $"Downloading… {received / 1024 / 1024:N0} of {total / 1024 / 1024:N0} MB"
                        : $"Downloading… {received / 1024 / 1024:N0} MB";

                    progress?.Report(new ImportProgress(
                        ImportStage.Reading, message, received, total ?? 0));
                }
            }

            await destination.FlushAsync(cancellationToken);
            await destination.DisposeAsync();

            if (received < ExpectedMinimumBytes)
            {
                File.Delete(tempPath);
                return DownloadResult.Failed(
                    $"The download was only {received / 1024 / 1024:N0} MB, which is too small to be " +
                    "the licence archive. It may have been truncated; try again.");
            }

            File.Move(tempPath, destinationPath, overwrite: true);

            progress?.Report(new ImportProgress(
                ImportStage.Done,
                $"Downloaded {received / 1024 / 1024:N0} MB",
                received,
                received));

            return new DownloadResult
            {
                Succeeded = true,
                Bytes = received,
                Path = destinationPath,
            };
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            return DownloadResult.Cancelled();
        }
        catch (HttpRequestException ex)
        {
            TryDelete(tempPath);
            return DownloadResult.Failed(
                $"Could not reach the FCC server: {ex.Message}. " +
                "Check the machine's network connection, or download the file yourself " +
                "and use Import from file.");
        }
        catch (IOException ex)
        {
            TryDelete(tempPath);
            return DownloadResult.Failed($"Could not write the download: {ex.Message}");
        }
    }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best effort */ }
    }

    /// <summary>
    /// When the FCC last published the archive, from the server's
    /// Last-Modified header. Null when the server does not say.
    /// <para>
    /// Used to tell a sysop how stale their copy is before committing to a
    /// 193 MB download.
    /// </para>
    /// </summary>
    public async Task<DateTimeOffset?> GetRemoteTimestampAsync(
        string url = DefaultUrl, CancellationToken cancellationToken = default)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, url);
            using var response = await _http.SendAsync(request, cancellationToken);

            if (!response.IsSuccessStatusCode) return null;

            return response.Content.Headers.LastModified;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }
}

/// <summary>The outcome of a download.</summary>
public sealed class DownloadResult
{
    public bool Succeeded { get; init; }
    public bool WasCancelled { get; init; }
    public long Bytes { get; init; }
    public string? Path { get; init; }
    public string? FailureReason { get; init; }

    public static DownloadResult Failed(string reason) => new() { FailureReason = reason };
    public static DownloadResult Cancelled() => new() { WasCancelled = true };
}
