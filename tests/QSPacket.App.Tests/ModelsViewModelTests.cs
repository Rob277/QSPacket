using System.Net;
using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The models tab must never fetch anything by itself, must not offer a model
/// this build cannot load, must refuse an entry that has not been pinned rather
/// than fetching it unverified, and must show a model already on disk as
/// installed.
/// </summary>
public sealed class ModelsViewModelTests
{
    /// <summary>A handler that records any request, so "no request was made" is testable.</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), "qspacket-models-" + Guid.NewGuid().ToString("N"));

    private static ModelCatalogEntry Unpinned() => new()
    {
        Id = "test-unpinned",
        DisplayName = "Test Model",
        FileName = "test-model.gguf",
        Tier = ModelTier.Pi4,
        Licence = "Apache-2.0",
        ApproxBytes = 1024 * 1024,
        RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
        Capability = ModelCapability.Limited,
    };

    [Fact]
    public void BuildingTheTab_DownloadsNothing()
    {
        string root = NewRoot();

        try
        {
            var handler = new CountingHandler();
            var models = new AssistantModelsViewModel(
                Path.Combine(root, "qspacket.cfg"), new ModelDownloader(new HttpClient(handler)));

            Assert.Equal(0, handler.Calls);
            Assert.False(Directory.Exists(Path.Combine(root, ModelCatalog.FolderName)));
            Assert.All(models.Groups.SelectMany(group => group.Entries), card => Assert.False(card.IsInstalled));
            Assert.NotEmpty(models.Groups.SelectMany(group => group.Entries));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InstallOnAModelThisBuildCannotLoad_IsDisabledAndFetchesNothing()
    {
        string root = NewRoot();

        try
        {
            var handler = new CountingHandler();
            var entry = new ModelCatalogEntry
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

            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);

            var card = new ModelEntryViewModel(
                entry,
                modelsFolder,
                new ModelDownloader(new HttpClient(handler)),
                _ => Task.FromResult(true));

            // The button is there, disabled, with the reason on the card.
            Assert.True(card.ShowInstall);
            Assert.False(card.CanInstall);
            Assert.Equal("Install unavailable", card.State);
            Assert.True(card.HasRuntimeNote);

            await card.InstallCommand.ExecuteAsync(null);

            Assert.Equal(0, handler.Calls);
            Assert.False(File.Exists(Path.Combine(modelsFolder, entry.FileName)));
            Assert.Equal("Install unavailable", card.State);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InstallOnAnUnpinnedEntry_LeavesTheRefusalOnTheCard()
    {
        string root = NewRoot();

        try
        {
            Directory.CreateDirectory(root);

            var handler = new CountingHandler();
            var entry = Unpinned();
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);

            var card = new ModelEntryViewModel(
                entry,
                modelsFolder,
                new ModelDownloader(new HttpClient(handler)),
                _ => Task.FromResult(true));

            Assert.True(card.ShowInstall);
            Assert.True(card.CanInstall);

            await card.InstallCommand.ExecuteAsync(null);

            // No request, no file, and the reason is on the card where the
            // sysop pressed the button.
            Assert.Equal(0, handler.Calls);
            Assert.Equal("Not installed", card.State);
            Assert.Contains("no pinned download URL and no SHA-256", card.Message);
            Assert.False(File.Exists(Path.Combine(modelsFolder, entry.FileName)));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Answers with bytes that are not the pinned file, to exercise the hash check.</summary>
    private sealed class WrongBytesHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new ByteArrayContent("this is not the model"u8.ToArray()),
            };

            return Task.FromResult(response);
        }
    }

    [Fact]
    public async Task ADownloadWhoseHashDoesNotMatch_InstallsNothingAndSaysSo()
    {
        string root = NewRoot();

        try
        {
            Directory.CreateDirectory(root);

            var handler = new WrongBytesHandler();
            var entry = new ModelCatalogEntry
            {
                Id = "test-pinned",
                DisplayName = "Test Pinned Model",
                FileName = "test-pinned.gguf",
                Tier = ModelTier.Pi4,
                Licence = "Apache-2.0",
                ApproxBytes = 1024 * 1024,
                RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
                Capability = ModelCapability.Limited,
                DownloadUrl = "https://example.invalid/test-pinned.gguf",
                Sha256 = new string('a', 64),
            };

            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);

            var card = new ModelEntryViewModel(
                entry,
                modelsFolder,
                new ModelDownloader(new HttpClient(handler)),
                _ => Task.FromResult(true));

            Assert.True(card.CanInstall);

            await card.InstallCommand.ExecuteAsync(null);

            // The bytes were fetched, rejected, and thrown away: no model file,
            // no leftover .part, the card back to "Not installed" with the
            // reason the sysop can act on.
            Assert.Equal(1, handler.Calls);
            Assert.False(File.Exists(Path.Combine(modelsFolder, entry.FileName)));
            Assert.False(File.Exists(Path.Combine(modelsFolder, entry.FileName + ".part")));
            Assert.Equal("Not installed", card.State);
            Assert.Contains("does not match", card.Message);
            Assert.True(card.ShowInstall);
            Assert.False(card.IsInstalled);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void AnExistingGguf_ShowsAsInstalled()
    {
        string root = NewRoot();

        try
        {
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            Directory.CreateDirectory(modelsFolder);

            var entry = ModelCatalog.Entries[0];
            File.WriteAllBytes(Path.Combine(modelsFolder, entry.FileName), [1, 2, 3]);

            var models = new AssistantModelsViewModel(
                Path.Combine(root, "qspacket.cfg"),
                new ModelDownloader(new HttpClient(new CountingHandler())));

            var card = models.Groups
                .SelectMany(group => group.Entries)
                .Single(c => c.Title == entry.DisplayName);

            Assert.True(card.IsInstalled);
            Assert.Equal("Installed", card.State);
            Assert.False(card.ShowInstall);
            Assert.False(card.CanInstall);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>Serves a body that never arrives, so a download can be cancelled mid-flight.</summary>
    private sealed class HangingHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StreamContent(new HangingStream()),
            };

            return Task.FromResult(response);
        }
    }

    private sealed class HangingStream : Stream
    {
        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task CancellingADownload_LeavesNoFileAndSaysCancelled()
    {
        string root = NewRoot();

        try
        {
            Directory.CreateDirectory(root);

            var handler = new HangingHandler();
            var entry = new ModelCatalogEntry
            {
                Id = "test-pinned",
                DisplayName = "Test Pinned Model",
                FileName = "test-pinned.gguf",
                Tier = ModelTier.Pi4,
                Licence = "Apache-2.0",
                ApproxBytes = 1024 * 1024,
                RuntimeSupport = ModelRuntimeSupport.PinnedRuntime,
                Capability = ModelCapability.Limited,
                DownloadUrl = "https://example.invalid/test-pinned.gguf",
                Sha256 = new string('a', 64),
            };

            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);

            var card = new ModelEntryViewModel(
                entry,
                modelsFolder,
                new ModelDownloader(new HttpClient(handler)),
                _ => Task.FromResult(true));

            var install = card.InstallCommand.ExecuteAsync(null);

            // Wait for the button press to become a download in flight, then
            // use the Cancel button the card puts beside it while busy.
            for (int i = 0; i < 500 && !card.IsBusy; i++) await Task.Delay(10);
            Assert.True(card.IsBusy);

            card.CancelCommand.Execute(null);
            await install;

            Assert.Equal(1, handler.Calls);
            Assert.Equal("Cancelled", card.State);
            Assert.False(File.Exists(Path.Combine(modelsFolder, entry.FileName)));
            Assert.False(File.Exists(Path.Combine(modelsFolder, entry.FileName + ".part")));
            Assert.True(card.ShowInstall);
            Assert.False(card.IsInstalled);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task RemovingAnInstalledModel_DeletesTheFileAndAnnouncesIt()
    {
        string root = NewRoot();

        try
        {
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            Directory.CreateDirectory(modelsFolder);

            var entry = ModelCatalog.Entries[0];
            string path = Path.Combine(modelsFolder, entry.FileName);
            File.WriteAllBytes(path, [1, 2, 3]);

            var models = new AssistantModelsViewModel(Path.Combine(root, "qspacket.cfg"))
            {
                ConfirmAsync = _ => Task.FromResult(true),
            };

            string? removed = null;
            models.ModelsChanged += announcement => removed = announcement;

            var card = models.Groups
                .SelectMany(group => group.Entries)
                .Single(e => e.Title == entry.DisplayName);

            Assert.True(card.ShowRemove);

            await card.RemoveCommand.ExecuteAsync(null);

            Assert.False(File.Exists(path));
            Assert.False(card.IsInstalled);
            Assert.False(card.ShowRemove);
            Assert.Equal(path, removed);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void Removing_WithoutConfirmation_LeavesTheFileAlone()
    {
        string root = NewRoot();

        try
        {
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            Directory.CreateDirectory(modelsFolder);

            var entry = ModelCatalog.Entries[0];
            string path = Path.Combine(modelsFolder, entry.FileName);
            File.WriteAllBytes(path, [1, 2, 3]);

            var models = new AssistantModelsViewModel(Path.Combine(root, "qspacket.cfg"))
            {
                ConfirmAsync = _ => Task.FromResult(false),
            };

            var card = models.Groups
                .SelectMany(group => group.Entries)
                .Single(e => e.Title == entry.DisplayName);

            card.RemoveCommand.Execute(null);

            Assert.True(File.Exists(path));
            Assert.True(card.IsInstalled);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void UseThisModel_MarksTheCardAsInUse()
    {
        string root = NewRoot();

        try
        {
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            Directory.CreateDirectory(modelsFolder);

            var entry = ModelCatalog.Entries[0];
            string path = Path.Combine(modelsFolder, entry.FileName);
            File.WriteAllBytes(path, [1, 2, 3]);

            var models = new AssistantModelsViewModel(Path.Combine(root, "qspacket.cfg"));
            string? used = null;
            models.UseModelRequested += chosen => used = chosen;

            var card = models.Groups
                .SelectMany(group => group.Entries)
                .Single(e => e.Title == entry.DisplayName);

            Assert.Equal("Use this model", card.UseLabel);
            Assert.True(card.CanUse);

            card.UseCommand.Execute(null);

            Assert.Equal(path, used);
            Assert.True(card.IsSelected);
            Assert.Equal("In use", card.UseLabel);
            Assert.False(card.CanUse);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void TwoModelsInTheFolder_RaisesTheOverrideNote()
    {
        string root = NewRoot();

        try
        {
            string configPath = Path.Combine(root, "qspacket.cfg");
            string modelsFolder = Path.Combine(root, ModelCatalog.FolderName);
            Directory.CreateDirectory(modelsFolder);

            var downloader = new ModelDownloader(new HttpClient(new CountingHandler()));

            // One model, or none: the note would be advice about a state the
            // folder is not in, so it stays away.
            var none = new AssistantModelsViewModel(configPath, downloader);
            Assert.Equal("", none.AmbiguityNote);
            Assert.False(none.HasAmbiguityNote);

            File.WriteAllBytes(
                Path.Combine(modelsFolder, ModelCatalog.Entries[0].FileName), [1, 2, 3]);

            var one = new AssistantModelsViewModel(configPath, downloader);
            Assert.Equal("", one.AmbiguityNote);
            Assert.False(one.HasAmbiguityNote);

            File.WriteAllBytes(
                Path.Combine(modelsFolder, ModelCatalog.Entries[1].FileName), [4, 5, 6]);

            var two = new AssistantModelsViewModel(configPath, downloader);
            Assert.True(two.HasAmbiguityNote);
            Assert.Contains("Model to use", two.AmbiguityNote);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }
}
