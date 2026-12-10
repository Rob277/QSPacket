using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The note the Windows installer leaves when the sysop picks a model to fetch
/// after the program is installed. It must be acted on once, never twice, and a
/// note naming something unknown must not leave the program asking forever.
/// </summary>
public sealed class PendingModelInstallTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "qspacket-model-note-" + Guid.NewGuid().ToString("N"));

    public PendingModelInstallTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private string WriteNote(params string[] lines)
    {
        string path = PendingModelInstall.PathIn(_dir);
        File.WriteAllLines(path, lines);
        return path;
    }

    [Fact]
    public void NoNoteMeansNothingWasAsked()
    {
        Assert.Null(PendingModelInstall.Read(_dir));
        Assert.Equal(PendingModelInstall.Outcome.NothingAsked,
            PendingModelInstall.RunAsync(_dir, Path.Combine(_dir, "models"), new ModelDownloader())
                .GetAwaiter().GetResult().Outcome);
    }

    [Fact]
    public void TheIdIsReadPastCommentsAndBlankLines()
    {
        WriteNote("# chosen in the installer", "", "qwen2.5-1.5b-instruct-q4_k_m");

        Assert.Equal("qwen2.5-1.5b-instruct-q4_k_m", PendingModelInstall.Read(_dir));
    }

    [Fact]
    public void AnUnknownIdIsDroppedWithASentence()
    {
        WriteNote("not-a-model");

        var result = PendingModelInstall.RunAsync(_dir, Path.Combine(_dir, "models"), new ModelDownloader())
            .GetAwaiter().GetResult();

        Assert.Equal(PendingModelInstall.Outcome.UnknownModel, result.Outcome);
        Assert.Contains("Setup -> Models", result.Message);
        Assert.Null(PendingModelInstall.Read(_dir));
    }

    [Fact]
    public void AModelAlreadyInPlaceIsNotFetchedAgain()
    {
        WriteNote("qwen2.5-1.5b-instruct-q4_k_m");
        string models = Path.Combine(_dir, "models");
        Directory.CreateDirectory(models);
        File.WriteAllBytes(Path.Combine(models, "qwen2.5-1.5b-instruct-q4_k_m.gguf"), [1, 2, 3]);

        var result = PendingModelInstall.RunAsync(_dir, models, new ModelDownloader())
            .GetAwaiter().GetResult();

        Assert.Equal(PendingModelInstall.Outcome.AlreadyPresent, result.Outcome);
        Assert.Null(PendingModelInstall.Read(_dir));
    }

    [Fact]
    public void AFullPathIsUsedAsItStands()
    {
        // The installer copies a custom file beside the program, not into the
        // settings folder, so the note carries the full path.
        string elsewhere = Path.Combine(_dir, "program", "models");
        Directory.CreateDirectory(elsewhere);
        string file = Path.Combine(elsewhere, "my-model.gguf");
        File.WriteAllBytes(file, [1, 2, 3]);

        WriteNote("file:" + file);

        var result = PendingModelInstall.RunAsync(_dir, Path.Combine(_dir, "models"), new ModelDownloader())
            .GetAwaiter().GetResult();

        Assert.Equal(PendingModelInstall.Outcome.AlreadyPresent, result.Outcome);
        Assert.Equal(file, result.Path);
        Assert.Null(PendingModelInstall.Read(_dir));
    }

    [Fact]
    public void ABareFileNameIsLookedForInTheModelsFolder()
    {
        string models = Path.Combine(_dir, "models");
        Directory.CreateDirectory(models);
        File.WriteAllBytes(Path.Combine(models, "beside.gguf"), [1]);

        WriteNote("file:beside.gguf");

        var result = PendingModelInstall.RunAsync(_dir, models, new ModelDownloader())
            .GetAwaiter().GetResult();

        Assert.Equal(PendingModelInstall.Outcome.AlreadyPresent, result.Outcome);
        Assert.Equal(Path.Combine(models, "beside.gguf"), result.Path);
    }

    [Fact]
    public void ClearingIsSafeWhenThereIsNoNote()
    {
        PendingModelInstall.Clear(_dir);
        PendingModelInstall.Clear(_dir);
        Assert.Null(PendingModelInstall.Read(_dir));
    }
}
