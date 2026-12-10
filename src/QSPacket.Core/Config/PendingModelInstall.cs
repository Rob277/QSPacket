namespace QSPacket.Core.Config;

/// <summary>
/// A model the Windows installer asked for, picked up on the next start.
/// <para>
/// The installer is not the place to fetch a gigabyte through Pascal script:
/// it hands the choice to the program, which already has a tested downloader
/// that checks the pinned SHA-256, writes a <c>.part</c> file and renames only
/// on a match. The note is one line in the settings folder naming a catalogue
/// id, and it is deleted once the choice has been dealt with — whether the
/// model arrived, was already there, or could not be fetched.
/// </para>
/// </summary>
public static class PendingModelInstall
{
    /// <summary>The file the installer writes, in the settings folder.</summary>
    public const string FileName = "model-to-install.txt";

    public static string PathIn(string settingsDirectory) =>
        Path.Combine(settingsDirectory, FileName);

    /// <summary>
    /// The catalogue id the installer named, or null when there is nothing to
    /// do. A blank file counts as nothing to do.
    /// </summary>
    public static string? Read(string settingsDirectory)
    {
        try
        {
            string path = PathIn(settingsDirectory);
            if (!File.Exists(path)) return null;

            foreach (string line in File.ReadLines(path))
            {
                string trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith('#')) continue;
                return trimmed;
            }
        }
        catch (IOException)
        {
            // A note that cannot be read is treated as absent; the sysop can
            // still choose a model in Setup -> Models.
        }
        catch (UnauthorizedAccessException)
        {
        }

        return null;
    }

    /// <summary>Removes the note, so the choice is not repeated.</summary>
    public static void Clear(string settingsDirectory)
    {
        try
        {
            string path = PathIn(settingsDirectory);
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>What was decided, so the caller can say it in the log.</summary>
    public enum Outcome
    {
        /// <summary>No note, so nothing was asked for.</summary>
        NothingAsked,
        /// <summary>The file was already in the models folder.</summary>
        AlreadyPresent,
        /// <summary>The download finished and the file is in place.</summary>
        Downloaded,
        /// <summary>The note named something the catalogue does not have.</summary>
        UnknownModel,
        /// <summary>The download failed; the note is left for a later try.</summary>
        Failed,
    }

    /// <param name="Path">
    /// The model file the choice ended at, so the caller can name it in the
    /// configuration. Null when nothing was chosen.
    /// </param>
    public sealed record Result(
        Outcome Outcome, string? ModelId = null, string? Message = null, string? Path = null);

    /// <summary>
    /// The prefix for a file the installer already copied into the models
    /// folder: <c>file:my-model.gguf</c>. It needs no download, only naming.
    /// </summary>
    public const string FilePrefix = "file:";

    /// <summary>
    /// Carries out the installer's choice. The note is removed unless the
    /// download failed, which is the one case worth retrying on the next start.
    /// </summary>
    public static async Task<Result> RunAsync(
        string settingsDirectory,
        string modelsDirectory,
        ModelDownloader downloader,
        IProgress<ModelDownloadProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        string? id = Read(settingsDirectory);
        if (id is null) return new Result(Outcome.NothingAsked);

        // A file the installer copied in. Name it, so the assistant uses this
        // one even when the folder holds more than one model.
        if (id.StartsWith(FilePrefix, StringComparison.OrdinalIgnoreCase))
        {
            string name = id[FilePrefix.Length..].Trim();

            // A full path is taken as it stands: the installer names the copy it
            // made beside the program, which is not the folder the downloader
            // writes to. A bare file name is looked for in the models folder.
            string named = Path.IsPathRooted(name)
                ? name
                : Path.Combine(modelsDirectory, Path.GetFileName(name));
            Clear(settingsDirectory);

            return File.Exists(named)
                ? new Result(Outcome.AlreadyPresent, null, $"{Path.GetFileName(named)} is installed.", named)
                : new Result(Outcome.UnknownModel, null,
                    $"{Path.GetFileName(named)} is not in the models folder. Choose a model in Setup -> Models.");
        }

        ModelCatalogEntry? entry = ModelCatalog.ById(id);
        if (entry is null)
        {
            Clear(settingsDirectory);
            return new Result(Outcome.UnknownModel, id,
                $"The installer asked for '{id}', which is not in the model list. Choose one in Setup -> Models.");
        }

        string target = Path.Combine(modelsDirectory, entry.FileName);
        if (File.Exists(target))
        {
            Clear(settingsDirectory);
            return new Result(Outcome.AlreadyPresent, entry.Id, $"{entry.DisplayName} is already installed.", target);
        }

        try
        {
            Directory.CreateDirectory(modelsDirectory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new Result(Outcome.Failed, entry.Id, $"The models folder cannot be made: {ex.Message}");
        }

        ModelDownloadResult result = await downloader
            .DownloadAsync(entry, modelsDirectory, progress, cancellationToken)
            .ConfigureAwait(false);

        if (result.Succeeded)
        {
            Clear(settingsDirectory);
            return new Result(Outcome.Downloaded, entry.Id, $"{entry.DisplayName} is installed.",
                result.Path ?? target);
        }

        if (result.WasCancelled)
            return new Result(Outcome.Failed, entry.Id, "The model download was stopped.");

        return new Result(Outcome.Failed, entry.Id,
            $"The model could not be fetched: {result.FailureReason} Choose a model in Setup -> Models, " +
            "or point the assistant at a file already on this computer.");
    }
}
