namespace QSPacket.Core.Config;

/// <summary>
/// The hardware tier a suggested model is meant for.
/// <para>
/// The tier exists to answer one question the sysop cannot answer from a model
/// name: will this run here, and will it be quick enough to use? A model that
/// is merely slow wastes a question's worth of their time; one that does not
/// fit in memory takes the node down with it, which is why the tiers are
/// selected from the board and its RAM rather than from taste.
/// </para>
/// </summary>
public enum ModelTier
{
    /// <summary>
    /// Raspberry Pi 4 and comparable boards: 2–4 GB, Cortex-A72, no dot-product
    /// or i8mm extensions. Generation is memory-bandwidth-bound, so weight
    /// size, not parameter count in the abstract, sets the speed.
    /// </summary>
    Pi4,

    /// <summary>Raspberry Pi 5, and an 8 GB Pi 4 where the extra RAM removes the ceiling.</summary>
    Pi5,

    /// <summary>Desktop x86-64 or Apple silicon, with a few GB to spare and full SIMD.</summary>
    Desktop,
}

/// <summary>
/// Whether the inference backend this build pins can open a model file at all.
/// <para>
/// This is not a quality judgement. A GGUF whose architecture the native
/// backend does not know fails to load with an "unknown model architecture"
/// error, so a catalogue entry carrying this value would download successfully
/// and then be useless. Every entry ships on the pinned runtime today; the
/// value stays because a family listed ahead of a runtime bump must still be
/// filtered out rather than offered.
/// </para>
/// </summary>
public enum ModelRuntimeSupport
{
    /// <summary>Loads on the LLamaSharp version this build references.</summary>
    PinnedRuntime,

    /// <summary>Needs a newer LLamaSharp backend than this build pins.</summary>
    NeedsNewerRuntime,
}

/// <summary>
/// How much of the assistant's work a model can be expected to carry.
/// <para>
/// This is the honest half of the hardware-tier suggestion. A model picked to
/// fit a 2 GB board will answer the common requests and miss the oddly worded
/// ones, and a sysop who was not told that will conclude the assistant is
/// broken rather than that they chose the floor tier. The rating exists so the
/// choice can say so before it is made, not after.
/// </para>
/// </summary>
public enum ModelCapability
{
    /// <summary>Handles the common requests; unusual phrasing and longer explanations suffer.</summary>
    Limited,

    /// <summary>Reliable across the assistant's usual range of requests.</summary>
    Standard,

    /// <summary>Enough headroom for free-form explanation and drafting as well as commands.</summary>
    Strong,
}

/// <summary>
/// One suggested model: what it is, which hardware it suits, and what it costs
/// to ship or fetch. Descriptive only — nothing here downloads anything.
/// </summary>
public sealed class ModelCatalogEntry
{
    /// <summary>Stable identifier, used by configuration and, later, downloads.</summary>
    public required string Id { get; init; }

    /// <summary>Name shown to the sysop.</summary>
    public required string DisplayName { get; init; }

    /// <summary>File name inside the <c>models</c> folder.</summary>
    public required string FileName { get; init; }

    public required ModelTier Tier { get; init; }

    /// <summary>Licence the weights are offered under, as the sysop will meet it.</summary>
    public required string Licence { get; init; }

    /// <summary>Approximate on-disk size, for the installer's disk-space check.</summary>
    public required long ApproxBytes { get; init; }

    public required ModelRuntimeSupport RuntimeSupport { get; init; }

    /// <summary>How much of the assistant's work this model is expected to carry.</summary>
    public required ModelCapability Capability { get; init; }

    /// <summary>
    /// One sentence, shown beside the choice, saying what this model will not
    /// do well. Null when there is nothing to warn about: a caution attached to
    /// every option is a caution nobody reads.
    /// </summary>
    public string? Caution { get; init; }

    /// <summary>
    /// Where the file comes from. Null until the URL is pinned to a repository
    /// revision and its hash recorded: a download URL that can change silently
    /// is not something to hand a sysop's node.
    /// </summary>
    public string? DownloadUrl { get; init; }

    /// <summary>
    /// SHA-256 of the exact file at <see cref="DownloadUrl"/>. Null until
    /// recorded. Verification is not optional for downloads: a GGUF is parsed
    /// by native code, so an unverified file is untrusted input.
    /// </summary>
    public string? Sha256 { get; init; }

    /// <summary>One line of practical guidance, shown beside the choice.</summary>
    public string? Notes { get; init; }

    /// <summary>True when a 64-character hexadecimal hash has been recorded.</summary>
    public bool IsHashRecorded =>
        Sha256 is { Length: 64 } hash && hash.All(Uri.IsHexDigit);

    /// <summary>
    /// True only when a pinned URL and its hash are both present. The download
    /// path must refuse anything else rather than fetching an unverifiable file.
    /// </summary>
    public bool IsDownloadable => DownloadUrl is { Length: > 0 } && IsHashRecorded;

    /// <summary>
    /// True when the inference backend this build references can open the file.
    /// A download of anything else would succeed and still be unusable, so the
    /// setup screen must not offer one.
    /// </summary>
    public bool IsLoadable => RuntimeSupport == ModelRuntimeSupport.PinnedRuntime;
}

/// <summary>
/// The suggested models, compiled into the application.
/// <para>
/// The list is embedded rather than fetched: a sysop with no network must
/// still be able to see what the choices are, and a live feed would add a
/// second dependency to the one place that decides what code and weights the
/// node will run. Adding a model is a release, not a remote edit.
/// </para>
/// <para>
/// Every entry pins its download to a repository commit and records the
/// SHA-256 of the file served from it, so an install fetches the bytes this
/// build was tested against rather than whatever a branch holds today. An
/// entry missing either is refused by <see cref="ModelDownloader"/> rather than
/// guessed at: a GGUF is parsed by native code, so an unverified file is
/// untrusted input.
/// </para>
/// <para>
/// Gemma is the one entry whose official repository is gated, so its pinned
/// file is the ggml-org conversion. The Gemma Terms of Use still apply to it.
/// </para>
/// </summary>
public static class ModelCatalog
{
    /// <summary>Folder, beside the configuration or the executable, that a sysop can drop a GGUF into.</summary>
    public const string FolderName = "models";

    /// <summary>
    /// The file a fresh install looks for first. Kept at the name the package
    /// currently carries, so existing installations keep working unchanged
    /// while the model question is still being settled.
    /// </summary>
    public const string DefaultFileName = "qwen2.5-1.5b-instruct-q4_k_m.gguf";

    /// <summary>
    /// Every entry shipped by this build.
    /// <para>
    /// All four are <see cref="ModelRuntimeSupport.PinnedRuntime"/>, so the
    /// Models tab's "Install unavailable" state is not reachable from the
    /// shipped catalogue: it exists for the day a family is listed ahead of the
    /// runtime bump that can open it, and is covered by the view-model and
    /// headless tests with a synthetic entry until then.
    /// </para>
    /// </summary>
    public static IReadOnlyList<ModelCatalogEntry> Entries { get; } =
    [
        new ModelCatalogEntry
        {
            Id = "qwen2.5-0.5b-instruct-q4_k_m",
            DisplayName = "Qwen2.5 0.5B Instruct (Q4_K_M)",
            FileName = "qwen2.5-0.5b-instruct-q4_k_m.gguf",
            Tier = ModelTier.Pi4,
            Licence = "Apache-2.0",
            ApproxBytes = 491_400_032, // 469 MB, the size the pinned file is
            RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
            Capability = ModelCapability.Limited,
            Caution = "The floor tier: it handles the common requests, but unusual phrasing and "
                    + "longer explanations will not land reliably.",
            DownloadUrl = "https://huggingface.co/Qwen/Qwen2.5-0.5B-Instruct-GGUF/resolve/9217f5db79a29953eb74d5343926648285ec7e67/qwen2.5-0.5b-instruct-q4_k_m.gguf",
            Sha256 = "74a4da8c9fdbcd15bd1f6d01d621410d31c6fc00986f5eb687824e7b93d7a9db",
            Notes = "The hardware floor. Roughly 6-12 tokens a second on a Pi 4, so a short answer "
                  + "takes a few seconds. Weakest of the four: the scripted command paths carry the "
                  + "common questions, and the model handles the rest.",
        },
        new ModelCatalogEntry
        {
            Id = "qwen2.5-1.5b-instruct-q4_k_m",
            DisplayName = "Qwen2.5 1.5B Instruct (Q4_K_M)",
            FileName = "qwen2.5-1.5b-instruct-q4_k_m.gguf",
            Tier = ModelTier.Pi5,
            Licence = "Apache-2.0",
            ApproxBytes = 1_117_320_736, // 1.04 GB, the size the pinned file is
            RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
            Capability = ModelCapability.Standard,
            DownloadUrl = "https://huggingface.co/Qwen/Qwen2.5-1.5B-Instruct-GGUF/resolve/91cad51170dc346986eccefdc2dd33a9da36ead9/qwen2.5-1.5b-instruct-q4_k_m.gguf",
            Sha256 = "6a1a2eb6d15622bf3c96857206351ba97e1af16c30d7a74ee38970e434e9407e",
            Notes = "The model the package carries today. Comfortable on a Pi 5 or an 8 GB Pi 4; "
                  + "too slow to feel responsive on a 2 GB board, and it needs about 1.3 GB resident "
                  + "with a 2K context.",
        },
        new ModelCatalogEntry
        {
            Id = "qwen3-1.7b-q4_k_m",
            DisplayName = "Qwen3 1.7B (Q4_K_M)",
            FileName = "qwen3-1.7b-q4_k_m.gguf",
            Tier = ModelTier.Desktop,
            Licence = "Apache-2.0",
            ApproxBytes = 1_107_409_472, // 1.03 GB, the size the pinned file is
            RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
            Capability = ModelCapability.Strong,
            DownloadUrl = "https://huggingface.co/unsloth/Qwen3-1.7B-GGUF/resolve/d7f544eead698dbd1f15126ef60b45a1e1933222/Qwen3-1.7B-Q4_K_M.gguf",
            Sha256 = "b139949c5bd74937ad8ed8c8cf3d9ffb1e99c866c823204dc42c0d91fa181897",
            Notes = "The most reliable of the four at taking a short instruction as written. Its "
                  + "reasoning step is switched off for replies: on this size it spent the whole "
                  + "answer thinking and gave nothing back, so the assistant asks for the answer "
                  + "directly. The pinned file is the unsloth Q4_K_M conversion; Qwen publish only "
                  + "Q8_0 for this size.",
        },
        new ModelCatalogEntry
        {
            Id = "gemma-3-1b-it-q4_k_m",
            DisplayName = "Gemma 3 1B Instruct (Q4_K_M)",
            FileName = "gemma-3-1b-it-q4_k_m.gguf",
            Tier = ModelTier.Pi5,
            Licence = "Gemma Terms of Use",
            ApproxBytes = 806_058_240, // 769 MB, the size the pinned file is
            RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
            Capability = ModelCapability.Limited,
            Caution = "Entry level for an assistant: fine for the common requests, weaker on "
                    + "anything worded unusually.",
            DownloadUrl = "https://huggingface.co/ggml-org/gemma-3-1b-it-GGUF/resolve/f9c28bcd85737ffc5aef028638d3341d49869c27/gemma-3-1b-it-Q4_K_M.gguf",
            Sha256 = "8ccc5cd1f1b3602548715ae25a66ed73fd5dc68a210412eea643eb20eb75a135",
            Notes = "Offered as an option only. The Gemma Terms of Use are not an open-source licence, "
                  + "so the terms are shown at download time and the weights are never bundled. The "
                  + "pinned file is the ggml-org Q4_K_M conversion, because Google's own repository is "
                  + "gated and cannot be fetched without an account.",
        },
    ];

    public static ModelCatalogEntry? ById(string id) =>
        Entries.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));

    public static ModelCatalogEntry? ByFileName(string fileName) =>
        Entries.FirstOrDefault(e => string.Equals(e.FileName, fileName, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The caution to show for a model file, or null when the file is not
    /// catalogued or has nothing to warn about. A file the sysop brought
    /// themselves has no rating, which is not a judgement on it.
    /// </summary>
    public static string? CautionForFileName(string fileName) => ByFileName(fileName)?.Caution;

    /// <summary>Entries suggested for a tier, in catalogue order.</summary>
    public static IEnumerable<ModelCatalogEntry> ForTier(ModelTier tier) =>
        Entries.Where(e => e.Tier == tier);
}
