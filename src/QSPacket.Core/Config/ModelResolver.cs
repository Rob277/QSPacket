namespace QSPacket.Core.Config;

/// <summary>Where the assistant's model is coming from, if anywhere.</summary>
public enum ModelSource
{
    /// <summary>Nothing usable was found. A normal state, not a fault.</summary>
    None,

    /// <summary>A GGUF named explicitly by <c>LLMMODEL</c>.</summary>
    ConfiguredFile,

    /// <summary>A GGUF dropped into a <c>models</c> folder without any configuration.</summary>
    PortableFile,

    /// <summary>An OpenAI-compatible endpoint. This leaves the machine.</summary>
    Remote,
}

/// <summary>
/// The outcome of resolving which model the assistant would use, if started now.
/// </summary>
public sealed record ModelLocation
{
    public required ModelSource Source { get; init; }

    /// <summary>Absolute file path, or the endpoint string when <see cref="IsRemote"/>.</summary>
    public string? Path { get; init; }

    /// <summary>File name for a local model, or the endpoint for a remote one.</summary>
    public string? DisplayName { get; init; }

    /// <summary>
    /// True when a <c>models</c> folder held more than one candidate and none of
    /// them was the default. Choosing one silently would load a model the sysop
    /// did not pick, so the resolver declines and asks for <c>LLMMODEL</c>.
    /// </summary>
    public bool Ambiguous { get; init; }

    public bool IsAvailable => Source is not ModelSource.None;

    public bool IsRemote => Source == ModelSource.Remote;

    public static ModelLocation Unavailable(bool ambiguous = false) =>
        new() { Source = ModelSource.None, Ambiguous = ambiguous };
}

/// <summary>
/// Decides which model the assistant would load, without touching the network
/// and without the UI having to reimplement the rules.
/// <para>
/// The order is deliberate. An explicit <c>LLMMODEL</c> always wins, even when
/// it is wrong: if the sysop named a file, silently running a different one
/// from the models folder would be the sort of helpfulness that wastes an hour.
/// Only when nothing is configured does the portable folder apply, first beside
/// the executable (where a portable or zipped install puts it) and then beside
/// the configuration file (where a packaged install can write).
/// </para>
/// </summary>
public static class ModelResolver
{
    private const string Extension = ".gguf";

    /// <summary>Resolves the model described by a configuration.</summary>
    public static ModelLocation Resolve(
        QspacketConfig config,
        string? applicationDirectory = null,
        string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(config);
        return Resolve(config.LlmModelPath, applicationDirectory, dataDirectory);
    }

    /// <summary>
    /// Resolves a model from a raw <c>LLMMODEL</c> value, which may be a path, a
    /// URL, or empty to mean "look in the models folder".
    /// </summary>
    public static ModelLocation Resolve(
        string? configuredModelPath,
        string? applicationDirectory = null,
        string? dataDirectory = null)
    {
        string configured = (configuredModelPath ?? "").Trim();

        if (configured.Length > 0)
        {
            if (IsRemoteEndpoint(configured))
            {
                return new ModelLocation
                {
                    Source = ModelSource.Remote,
                    Path = configured,
                    DisplayName = configured,
                };
            }

            // An explicit path that does not exist is reported as unavailable
            // rather than papered over with a model from the models folder.
            return File.Exists(configured)
                ? new ModelLocation
                {
                    Source = ModelSource.ConfiguredFile,
                    Path = configured,
                    DisplayName = Path.GetFileName(configured),
                }
                : ModelLocation.Unavailable();
        }

        bool ambiguous = false;

        foreach (string folder in CandidateFolders(applicationDirectory, dataDirectory))
        {
            ModelLocation found = ScanFolder(folder);

            if (found.IsAvailable) return found;

            ambiguous |= found.Ambiguous;
        }

        return ModelLocation.Unavailable(ambiguous);
    }

    /// <summary>True for a configured value that names an HTTP endpoint rather than a file.</summary>
    public static bool IsRemoteEndpoint(string value) =>
        value.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
        value.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The <c>models</c> folders to search, nearest first, with duplicates and
    /// empty entries removed so a portable install that has both set searches
    /// one place, not two.
    /// </summary>
    public static IReadOnlyList<string> CandidateFolders(
        string? applicationDirectory = null,
        string? dataDirectory = null)
    {
        var folders = new List<string>(2);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (string? root in new[] { applicationDirectory, dataDirectory })
        {
            if (string.IsNullOrWhiteSpace(root)) continue;

            string folder;
            try
            {
                folder = Path.GetFullPath(Path.Combine(root, ModelCatalog.FolderName));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                continue;
            }

            if (seen.Add(folder)) folders.Add(folder);
        }

        return folders;
    }

    /// <summary>
    /// Finds a model in one folder. The default file name wins when present;
    /// otherwise a single GGUF is accepted and several are reported as
    /// ambiguous. The extension match ignores case, because a model copied from
    /// Windows to a Linux box keeps its name.
    /// </summary>
    private static ModelLocation ScanFolder(string folder)
    {
        if (!Directory.Exists(folder)) return ModelLocation.Unavailable();

        string preferred = Path.Combine(folder, ModelCatalog.DefaultFileName);
        if (File.Exists(preferred))
        {
            return new ModelLocation
            {
                Source = ModelSource.PortableFile,
                Path = preferred,
                DisplayName = ModelCatalog.DefaultFileName,
            };
        }

        List<string> models;
        try
        {
            models = Directory
                .EnumerateFiles(folder, "*", SearchOption.TopDirectoryOnly)
                .Where(f => string.Equals(Path.GetExtension(f), Extension, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // An unreadable folder is the same as an empty one from here: no
            // model is found, and the caller explains the state.
            return ModelLocation.Unavailable();
        }

        return models.Count switch
        {
            0 => ModelLocation.Unavailable(),
            1 => new ModelLocation
            {
                Source = ModelSource.PortableFile,
                Path = models[0],
                DisplayName = Path.GetFileName(models[0]),
            },
            _ => ModelLocation.Unavailable(ambiguous: true),
        };
    }
}
