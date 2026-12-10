using QSPacket.App.ViewModels;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The configuration a run reads: the one on the command line when there is
/// one, and the user's own file otherwise. Two nodes on one computer are the
/// reason the choice exists, so it has to be certain.
/// </summary>
public sealed class ConfigPathTests : IDisposable
{
    public void Dispose() => MainWindowViewModel.ConfigPathOverride = null;

    [Fact]
    public void WithNoCommandLineTheUsersOwnFileIsUsed()
    {
        MainWindowViewModel.ConfigPathOverride = null;

        Assert.Equal(
            MainWindowViewModel.DefaultConfigPath(),
            MainWindowViewModel.ResolveConfigPath());
    }

    [Fact]
    public void APathOnTheCommandLineIsUsed()
    {
        string path = Path.Combine(Path.GetTempPath(), "second-node", "qspacket.cfg");
        MainWindowViewModel.ConfigPathOverride = path;

        Assert.Equal(Path.GetFullPath(path), MainWindowViewModel.ResolveConfigPath());
    }

    [Fact]
    public void TheDefaultFileIsStillWhereItWas()
    {
        // Beside it live the log, the mail store and the settings, so this path
        // is not only one file.
        MainWindowViewModel.ConfigPathOverride = null;

        string expected = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "QSPacket",
            "qspacket.cfg");

        Assert.Equal(expected, MainWindowViewModel.ResolveConfigPath());
    }
}
