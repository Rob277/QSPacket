using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The model lookup rules: an explicit path wins, the models folder fills in
/// when nothing is configured, and nothing is guessed when the choice is
/// unclear.
/// </summary>
public sealed class ModelResolverTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "qspacket-models", Path.GetRandomFileName());

    public ModelResolverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); }
        catch { /* a leftover temp folder must not fail a test run */ }
    }

    // -------------------------------------------------------------- helpers

    /// <summary>Creates an install root with an empty models folder, and returns its path.</summary>
    private string NewInstall(string name)
    {
        string root = Path.Combine(_root, name);
        Directory.CreateDirectory(Path.Combine(root, ModelCatalog.FolderName));
        return root;
    }

    private static string AddModel(string installRoot, string fileName)
    {
        string path = Path.Combine(installRoot, ModelCatalog.FolderName, fileName);
        File.WriteAllBytes(path, [0x47, 0x47, 0x55, 0x46]);
        return path;
    }

    private static QspacketConfig ConfigWith(string modelPath) =>
        new() { LlmEnabled = true, LlmModelPath = modelPath };

    // ------------------------------------------------------------ resolution

    [Fact]
    public void ConfiguredFile_IsUsed()
    {
        string install = NewInstall("configured");
        string model = AddModel(install, "my-model.gguf");

        var location = ModelResolver.Resolve(ConfigWith(model), install);

        Assert.Equal(ModelSource.ConfiguredFile, location.Source);
        Assert.Equal(model, location.Path);
        Assert.Equal("my-model.gguf", location.DisplayName);
        Assert.True(location.IsAvailable);
    }

    [Fact]
    public void ConfiguredJsonPath_WinsOverAPortableModel()
    {
        // The models folder holds the default, but the sysop named a file, so
        // the file they named is what runs.
        string install = NewInstall("configured-wins");
        AddModel(install, ModelCatalog.DefaultFileName);
        string named = AddModel(install, "chosen.gguf");

        var location = ModelResolver.Resolve(ConfigWith(named), install);

        Assert.Equal(ModelSource.ConfiguredFile, location.Source);
        Assert.Equal(named, location.Path);
    }

    [Fact]
    public void MissingConfiguredPath_DoesNotFallBackToTheModelsFolder()
    {
        string install = NewInstall("configured-missing");
        AddModel(install, ModelCatalog.DefaultFileName);

        var location = ModelResolver.Resolve(ConfigWith(@"C:\models\nope.gguf"), install);

        Assert.Equal(ModelSource.None, location.Source);
        Assert.False(location.IsAvailable);
    }

    [Fact]
    public void RemoteEndpoint_IsReportedAsRemote()
    {
        var location = ModelResolver.Resolve(
            ConfigWith("https://api.example.com/v1/chat/completions|gpt-4o"));

        Assert.Equal(ModelSource.Remote, location.Source);
        Assert.True(location.IsRemote);
        Assert.True(location.IsAvailable);
    }

    [Fact]
    public void PortableDefault_IsFoundWithoutConfiguration()
    {
        string install = NewInstall("portable-default");
        string model = AddModel(install, ModelCatalog.DefaultFileName);

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(ModelSource.PortableFile, location.Source);
        Assert.Equal(model, location.Path);
        Assert.Equal(ModelCatalog.DefaultFileName, location.DisplayName);
    }

    [Fact]
    public void PortableDefault_BeatsOtherFilesInTheSameFolder()
    {
        string install = NewInstall("portable-preference");
        string preferred = AddModel(install, ModelCatalog.DefaultFileName);
        AddModel(install, "anything-else.gguf");

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(preferred, location.Path);
        Assert.False(location.Ambiguous);
    }

    [Fact]
    public void SingleUnknownModel_IsAccepted()
    {
        string install = NewInstall("portable-single");
        string model = AddModel(install, "gemma-3-1b-it-q4_k_m.gguf");

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(ModelSource.PortableFile, location.Source);
        Assert.Equal(model, location.Path);
    }

    [Fact]
    public void SeveralUnknownModels_AreReportedAsAmbiguousRatherThanGuessed()
    {
        string install = NewInstall("portable-ambiguous");
        AddModel(install, "one.gguf");
        AddModel(install, "two.gguf");

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(ModelSource.None, location.Source);
        Assert.True(location.Ambiguous);
        Assert.False(location.IsAvailable);
    }

    [Fact]
    public void ExtensionMatch_IgnoresCase()
    {
        string install = NewInstall("portable-case");
        string model = AddModel(install, "OWEN.GGUF");

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(ModelSource.PortableFile, location.Source);
        Assert.Equal(model, location.Path);
    }

    [Fact]
    public void EmptyModelsFolder_IsUnavailableButNotAmbiguous()
    {
        string install = NewInstall("portable-empty");

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(ModelSource.None, location.Source);
        Assert.False(location.Ambiguous);
    }

    [Fact]
    public void MissingModelsFolder_IsUnavailable()
    {
        string install = Path.Combine(_root, "no-models-folder");
        Directory.CreateDirectory(install);

        var location = ModelResolver.Resolve(ConfigWith(""), install);

        Assert.Equal(ModelSource.None, location.Source);
    }

    [Fact]
    public void DataFolder_IsSearchedWhenTheApplicationFolderHasNothing()
    {
        string install = NewInstall("app-folder");
        string data = NewInstall("data-folder");
        string model = AddModel(data, ModelCatalog.DefaultFileName);

        var location = ModelResolver.Resolve(ConfigWith(""), install, data);

        Assert.Equal(ModelSource.PortableFile, location.Source);
        Assert.Equal(model, location.Path);
    }

    [Fact]
    public void ApplicationFolder_TakesPrecedenceOverTheDataFolder()
    {
        string install = NewInstall("app-first");
        string data = NewInstall("data-second");
        string inApp = AddModel(install, ModelCatalog.DefaultFileName);
        AddModel(data, ModelCatalog.DefaultFileName);

        var location = ModelResolver.Resolve(ConfigWith(""), install, data);

        Assert.Equal(inApp, location.Path);
    }

    [Fact]
    public void SameFolderGivenTwice_IsSearchedOnce()
    {
        string install = NewInstall("dedupe");

        var folders = ModelResolver.CandidateFolders(install, install);

        Assert.Single(folders);
    }

    // ------------------------------------------------------------- catalogue

    [Fact]
    public void DefaultFileName_IsInTheCatalogue()
    {
        Assert.NotNull(ModelCatalog.ByFileName(ModelCatalog.DefaultFileName));
    }

    [Fact]
    public void EveryCatalogueEntry_IsDescribed()
    {
        foreach (var entry in ModelCatalog.Entries)
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Id));
            Assert.False(string.IsNullOrWhiteSpace(entry.DisplayName));
            Assert.EndsWith(".gguf", entry.FileName, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(entry.Licence));
            Assert.True(entry.ApproxBytes > 0);
            Assert.NotNull(ModelCatalog.ByFileName(entry.FileName));
        }
    }

    [Fact]
    public void NoEntry_ClaimsToBeDownloadableWithoutAPinnedUrlAndHash()
    {
        // A download is only allowed for an entry that has both. Nothing sets
        // them yet, so this guards the gate rather than the data.
        foreach (var entry in ModelCatalog.Entries.Where(e => e.IsDownloadable))
        {
            Assert.NotNull(entry.DownloadUrl);
            Assert.True(entry.IsHashRecorded);
        }

        Assert.All(ModelCatalog.Entries.Where(e => e.Sha256 is { Length: > 0 }), e => Assert.True(e.IsHashRecorded));
    }

    [Fact]
    public void HardwareFloorTier_HasACandidateOnThePinnedRuntime()
    {
        // A Pi 4 must have something offered that this build can actually load.
        var pi4 = ModelCatalog.ForTier(ModelTier.Pi4)
            .Where(e => e.RuntimeSupport == ModelRuntimeSupport.PinnedRuntime)
            .ToList();

        Assert.NotEmpty(pi4);
    }

    [Fact]
    public void AModelThatNeedsANewerRuntime_IsNotMarkedLoadable()
    {
        // The catalogue ships only models the pinned runtime opens today, but a
        // family listed ahead of a runtime bump must not offer Install. The
        // pinned runtime itself does open the entries that were waiting on it.
        var newer = new ModelCatalogEntry
        {
            Id = "test-newer-runtime",
            DisplayName = "Test Newer Model",
            FileName = "test-newer-model.gguf",
            Tier = ModelTier.Desktop,
            Licence = "Apache-2.0",
            ApproxBytes = 1024 * 1024,
            RuntimeSupport = ModelRuntimeSupport.NeedsNewerRuntime,
            Capability = ModelCapability.Strong,
            DownloadUrl = "https://example.invalid/test-newer-model.gguf",
            Sha256 = new string('a', 64),
        };

        Assert.False(newer.IsLoadable);
        Assert.True(ModelCatalog.ById("qwen3-1.7b-q4_k_m")!.IsLoadable);
        Assert.True(ModelCatalog.ById("gemma-3-1b-it-q4_k_m")!.IsLoadable);
    }

    [Fact]
    public void LimitedModels_ExplainWhatTheyWillNotDoWell()
    {
        // A model rated Limited must carry the sentence that says so: that is
        // the whole point of the rating.
        foreach (var entry in ModelCatalog.Entries.Where(e => e.Capability == ModelCapability.Limited))
        {
            Assert.False(string.IsNullOrWhiteSpace(entry.Caution));
        }
    }

    [Fact]
    public void HardwareFloorModel_IsRatedLimitedAndSaysSo()
    {
        var floor = Assert.Single(ModelCatalog.Entries, e =>
            e.Tier == ModelTier.Pi4 && e.RuntimeSupport == ModelRuntimeSupport.PinnedRuntime);

        Assert.Equal(ModelCapability.Limited, floor.Capability);
        Assert.NotNull(ModelCatalog.CautionForFileName(floor.FileName));
    }

    [Fact]
    public void CautionIsLookedUpByFileName_AndUnknownFilesHaveNone()
    {
        var limited = ModelCatalog.Entries.First(e => e.Capability == ModelCapability.Limited);

        Assert.Equal(limited.Caution, ModelCatalog.CautionForFileName(limited.FileName));
        Assert.Null(ModelCatalog.CautionForFileName("something-i-downloaded.gguf"));
    }
}
