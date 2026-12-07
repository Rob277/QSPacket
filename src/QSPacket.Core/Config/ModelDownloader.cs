using System.Security.Cryptography;

namespace QSPacket.Core.Config;

/// <summary>Progress of a model download, for the setup screen.</summary>
public sealed record ModelDownloadProgress(string Message, long BytesReceived, long TotalBytes);

/// <summary>The outcome of one download attempt.</summary>
public sealed class ModelDownloadResult
{
    public bool Succeeded { get; init; }
    public bool WasCancelled { get; init; }
    public long Bytes { get; init; }

    /// <summary>Final path of the installed model, on success.</summary>
    public string? Path { get; init; }

    /// <summary>Why it failed, in words a sysop can act on. Null on success.</summary>
    public string? FailureReason { get; init; }

    public static ModelDownloadResult Failed(string reason) => new() { FailureReason = reason };
    public static ModelDownloadResult Cancelled() => new() { WasCancelled = true };
}

/// <summary>
/// Fetches a catalogued model into the models folder.
/// <para>
/// Like <see cref="Licensing.FccDownloader"/>, this is deliberately a separate
/// class so that the one place which reaches the network is impossible to miss,
/// and it is never called automatically: the sysop asks for a named model from
/// the setup screen. Nothing here runs at startup, on a timer, or in response
/// to a missing file.
/// </para>
/// <para>
/// Two rules are absolute. A download happens only for a catalogue entry that
/// carries both a pinned URL and its SHA-256 — an entry without them is
/// refused before a request is made, because a GGUF is parsed by native code
/// and an unverified file is untrusted input. And the bytes go to a
/// <c>.part</c> file that is renamed only after the hash matches, so a failure
/// or an interruption cannot leave a half-written model in place of a working
/// one.
/// </para>
/// </summary>
public sealed class ModelDownloader
{
    /// <summary>
    /// Extra space insisted on beyond the model itself. During the swap the
    /// partial file and the file it replaces can both exist, and a filesystem
    /// at 100% is a good way to lose the node's configuration as well.
    /// </summary>
    private const long HeadroomBytes = 32L * 1024 * 1024;

    private readonly HttpClient _http;

    public ModelDownloader(HttpClient? http = null)
    {
        _http = http ?? new HttpClient();
        _http.Timeout = Timeout.InfiniteTimeSpan; // large file; progress governs
    }

    /// <summary>
    /// Downloads one catalogue entry into <paramref name="modelsDirectory"/>.
    /// </summary>
    public async Task<ModelDownloadResult> DownloadAsync(
        ModelCatalogEntry entry,
        string modelsDirectory,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);

        if (string.IsNullOrWhiteSpace(modelsDirectory))
            return ModelDownloadResult.Failed("No models folder was given.");

        // Name the missing piece exactly. "No URL and no hash" is unhelpful
        // when the catalogue has one and lacks the other, and it hides which
        // step of publication is still outstanding.
        bool hasUrl = entry.DownloadUrl is { Length: > 0 };
        bool hasHash = entry.IsHashRecorded;

        if (!hasUrl || !hasHash)
        {
            string missing = (hasUrl, hasHash) switch
            {
                (false, false) => "no pinned download URL and no SHA-256",
                (false, true) => "no pinned download URL",
                _ => "no pinned SHA-256",
            };

            return ModelDownloadResult.Failed(
                $"{entry.DisplayName} has {missing} recorded for it in this build, so it will not be " +
                "downloaded. Copy the GGUF into the models folder yourself, or use a build whose " +
                "catalogue pins the file.");
        }

        // A catalogue file name is data, not a path: strip anything resembling
        // a directory so an entry cannot place a file outside the folder.
        string fileName = Path.GetFileName(entry.FileName);
        if (string.IsNullOrWhiteSpace(fileName))
            return ModelDownloadResult.Failed($"Catalogue entry '{entry.Id}' has no usable file name.");

        string destination;
        try
        {
            Directory.CreateDirectory(modelsDirectory);
            destination = Path.Combine(modelsDirectory, fileName);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return ModelDownloadResult.Failed($"The models folder is not usable: {ex.Message}");
        }

        long required = RequiredBytes(entry.ApproxBytes);
        long free = FileSystemSpace.AvailableBytes(modelsDirectory);

        if (free >= 0 && required > free)
        {
            return ModelDownloadResult.Failed(
                $"{entry.DisplayName} needs about {Megabytes(entry.ApproxBytes)} of free space and " +
                $"{modelsDirectory} has {Megabytes(free)}. Free some space, or choose a smaller model.");
        }

        string tempPath = destination + ".part";

        try
        {
            using var response = await _http
                .GetAsync(entry.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return ModelDownloadResult.Failed(
                    $"The model host returned {(int)response.StatusCode} {response.ReasonPhrase}. " +
                    "Try again later, or copy the GGUF into the models folder yourself.");
            }

            long? total = response.Content.Headers.ContentLength;

            await using var source = await response.Content
                .ReadAsStreamAsync(cancellationToken)
                .ConfigureAwait(false);
            await using var file = File.Create(tempPath);

            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

            var buffer = new byte[81920];
            long received = 0;
            long lastReport = 0;
            var lastReportTime = DateTime.UtcNow;

            int read;
            while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
            {
                await file.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                hash.AppendData(buffer, 0, read);
                received += read;

                // Report at most a few times a second. An 80 KB read on a fast
                // link would otherwise raise thousands of progress events.
                bool due = (DateTime.UtcNow - lastReportTime).TotalMilliseconds > 250;
                if (due && received - lastReport > 1_000_000)
                {
                    lastReport = received;
                    lastReportTime = DateTime.UtcNow;

                    string message = total is > 0
                        ? $"Downloading… {received / 1024 / 1024:N0} of {total / 1024 / 1024:N0} MB"
                        : $"Downloading… {received / 1024 / 1024:N0} MB";

                    progress?.Report(new ModelDownloadProgress(message, received, total ?? 0));
                }
            }

            await file.FlushAsync(cancellationToken).ConfigureAwait(false);
            await file.DisposeAsync().ConfigureAwait(false);

            if (received == 0)
            {
                TryDelete(tempPath);
                return ModelDownloadResult.Failed(
                    $"{entry.DisplayName} was served as an empty file, so nothing was installed.");
            }

            string actual = Convert.ToHexString(hash.GetHashAndReset());

            if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                TryDelete(tempPath);
                return ModelDownloadResult.Failed(
                    $"{entry.DisplayName} downloaded, but its SHA-256 does not match the one recorded for it " +
                    $"(expected {ShortHash(entry.Sha256)}, got {ShortHash(actual)}). The file was discarded and " +
                    "any existing model is unchanged.");
            }

            // Renamed only after verification: until this line there is no file
            // in place that the node could load.
            File.Move(tempPath, destination, overwrite: true);

            progress?.Report(new ModelDownloadProgress(
                $"Installed {fileName}", received, received));

            return new ModelDownloadResult
            {
                Succeeded = true,
                Bytes = received,
                Path = destination,
            };
        }
        catch (OperationCanceledException)
        {
            TryDelete(tempPath);
            return ModelDownloadResult.Cancelled();
        }
        catch (HttpRequestException ex)
        {
            TryDelete(tempPath);
            return ModelDownloadResult.Failed(
                $"Could not reach the model host: {ex.Message}. Copy the GGUF into the models folder " +
                "instead if this machine has no internet access.");
        }
        catch (IOException ex)
        {
            TryDelete(tempPath);
            return ModelDownloadResult.Failed($"The download could not be written: {ex.Message}");
        }
    }

    /// <summary>
    /// Space a download needs: the model twice over, because the partial file
    /// and the file it replaces can coexist, plus a little headroom.
    /// </summary>
    private static long RequiredBytes(long approxBytes)
    {
        if (approxBytes <= 0) return HeadroomBytes;
        if (approxBytes > (long.MaxValue - HeadroomBytes) / 2) return long.MaxValue;
        return approxBytes * 2 + HeadroomBytes;
    }

    private static string Megabytes(long bytes) => $"{bytes / 1024 / 1024:N0} MB";

    private static string ShortHash(string? hash) =>
        string.IsNullOrEmpty(hash) ? "(none)" : hash[..Math.Min(12, hash.Length)];

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { /* best effort; the .part name means nothing will load it */ }
    }
}
