using System.IO.Compression;

namespace QSPacket.Core.Licensing;

/// <summary>
/// Builds a local licence database from the FCC's published ULS files.
/// <para>
/// The FCC ships the complete amateur database weekly as <c>l_amat.zip</c>,
/// about 193 MB compressed and 731 MB expanded. This class turns that into the
/// compact JSON database the node queries at runtime.
/// </para>
/// <para>
/// Downloading is deliberately <b>not</b> part of this class. Fetching 193 MB
/// is a network operation and belongs behind an explicit sysop decision, so it
/// lives in <see cref="FccDownloader"/> and is called separately. This class
/// only reads files that are already on disk.
/// </para>
/// </summary>
public sealed class LicenseImporter
{
    /// <summary>The three files that make up a usable import.</summary>
    private static readonly string[] RequiredFiles = ["HD.dat", "AM.dat", "EN.dat"];

    /// <summary>
    /// Imports from a directory containing the extracted ULS files.
    /// </summary>
    public async Task<ImportResult> ImportFromDirectoryAsync(
        string directory,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(directory))
            return ImportResult.Failed($"Directory not found: {directory}");

        var missing = RequiredFiles
            .Where(f => !File.Exists(Path.Combine(directory, f)))
            .ToList();

        if (missing.Count > 0)
        {
            return ImportResult.Failed(
                $"This does not look like an extracted ULS amateur archive: " +
                $"{string.Join(", ", missing)} not found in {directory}.");
        }

        progress?.Report(new ImportProgress(ImportStage.Reading, "Reading ULS files…", 0, 0));

        var parser = new UlsAmateurParser();

        var parseProgress = new Progress<UlsImportProgress>(p =>
            progress?.Report(new ImportProgress(
                ImportStage.Parsing,
                $"Reading {p.File}… {p.LinesRead:N0} lines, {p.RecordsSoFar:N0} records",
                p.LinesRead,
                0)));

        IReadOnlyList<LicenseRecord> records;
        try
        {
            records = await parser.ParseAsync(
                Path.Combine(directory, "HD.dat"),
                Path.Combine(directory, "AM.dat"),
                Path.Combine(directory, "EN.dat"),
                parseProgress,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return ImportResult.Cancelled();
        }

        progress?.Report(new ImportProgress(
            ImportStage.Parsing,
            $"Parsed {records.Count:N0} licence records",
            records.Count,
            records.Count));

        return new ImportResult
        {
            Succeeded = true,
            Records = records,
            Statistics = parser.Statistics,
        };
    }

    /// <summary>
    /// Imports directly from the FCC zip, expanding it to a working directory
    /// first. The expansion is large, so the working directory should have room.
    /// </summary>
    public async Task<ImportResult> ImportFromZipAsync(
        string zipPath,
        string workDirectory,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (!File.Exists(zipPath))
            return ImportResult.Failed($"Archive not found: {zipPath}");

        try
        {
            Directory.CreateDirectory(workDirectory);

            progress?.Report(new ImportProgress(
                ImportStage.Extracting, "Expanding the archive…", 0, 0));

            await Task.Run(() => ExtractRequiredFiles(zipPath, workDirectory, progress, cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return ImportResult.Cancelled();
        }
        catch (InvalidDataException ex)
        {
            return ImportResult.Failed(
                $"The archive could not be read: {ex.Message}. " +
                "It may be incomplete — the FCC file is about 193 MB.");
        }
        catch (IOException ex)
        {
            return ImportResult.Failed($"Could not expand the archive: {ex.Message}");
        }

        return await ImportFromDirectoryAsync(workDirectory, progress, cancellationToken);
    }

    /// <summary>
    /// Extracts only the files an import needs, ignoring the rest.
    /// <para>
    /// The archive also holds history and comment files totalling another
    /// 200 MB that the node has no use for, so extracting everything would
    /// waste both time and disk.
    /// </para>
    /// </summary>
    private static void ExtractRequiredFiles(
        string zipPath,
        string workDirectory,
        IProgress<ImportProgress>? progress,
        CancellationToken cancellationToken)
    {
        using var archive = ZipFile.OpenRead(zipPath);

        foreach (var fileName in RequiredFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Match case-insensitively: the FCC has shipped both cases.
            var entry = archive.Entries.FirstOrDefault(e =>
                string.Equals(e.Name, fileName, StringComparison.OrdinalIgnoreCase));

            if (entry is null)
            {
                throw new InvalidDataException(
                    $"{fileName} is not in the archive. This may not be the amateur licence file " +
                    "(l_amat.zip).");
            }

            progress?.Report(new ImportProgress(
                ImportStage.Extracting,
                $"Expanding {fileName} ({entry.Length / 1024 / 1024} MB)…",
                0, 0));

            string destination = Path.Combine(workDirectory, fileName);
            entry.ExtractToFile(destination, overwrite: true);
        }
    }

    /// <summary>
    /// Runs an import and writes the result to the database's file.
    /// <para>
    /// The database is only replaced once the new one is fully written, so a
    /// failed or cancelled import leaves the existing database intact.
    /// </para>
    /// </summary>
    public async Task<ImportResult> ImportAndSaveAsync(
        Func<IProgress<ImportProgress>?, CancellationToken, Task<ImportResult>> import,
        LicenseDatabase database,
        IProgress<ImportProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = await import(progress, cancellationToken);
        if (!result.Succeeded || result.Records is null) return result;

        progress?.Report(new ImportProgress(
            ImportStage.Saving,
            $"Writing {result.Records.Count:N0} records…",
            result.Records.Count,
            result.Records.Count));

        try
        {
            database.Load(result.Records);

            if (database.Options.DatabasePath.Length > 0)
                await database.SaveAsync(database.Options.DatabasePath, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return ImportResult.Cancelled();
        }
        catch (IOException ex)
        {
            return ImportResult.Failed($"The database could not be written: {ex.Message}");
        }

        progress?.Report(new ImportProgress(
            ImportStage.Done,
            $"Import complete: {database.RecordCount:N0} licences",
            database.RecordCount,
            database.RecordCount));

        return result;
    }
}

/// <summary>What an import is doing right now.</summary>
public enum ImportStage
{
    Extracting,
    Reading,
    Parsing,
    Saving,
    Done,
}

public sealed record ImportProgress(ImportStage Stage, string Message, long Current, long Total)
{
    /// <summary>Fraction complete, or null when the total is not known.</summary>
    public double? Fraction => Total > 0 ? Math.Clamp((double)Current / Total, 0, 1) : null;
}

/// <summary>The outcome of an import.</summary>
public sealed class ImportResult
{
    public bool Succeeded { get; init; }

    /// <summary>True when the sysop cancelled rather than the import failing.</summary>
    public bool WasCancelled { get; init; }

    /// <summary>The parsed records, when the import succeeded.</summary>
    public IReadOnlyList<LicenseRecord>? Records { get; init; }

    public UlsImportStatistics? Statistics { get; init; }

    /// <summary>Why the import failed, phrased for a sysop.</summary>
    public string? FailureReason { get; init; }

    public static ImportResult Failed(string reason) => new() { FailureReason = reason };

    public static ImportResult Cancelled() => new() { WasCancelled = true };

    public override string ToString() =>
        Succeeded ? $"imported {Records?.Count ?? 0:N0} records"
        : WasCancelled ? "cancelled"
        : $"failed: {FailureReason}";
}
