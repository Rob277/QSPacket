using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Where the soundcard modem's program comes from. A packaged build carries a
/// copy, so an offline install needs no setting; a path the sysop typed is never
/// overruled, because a node may deliberately run its own build.
/// </summary>
public sealed class DireWolfLocatorTests
{
    private static Func<string, bool> Has(params string[] files) =>
        path => files.Contains(path, StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void AConfiguredPathIsUsedAsGiven()
    {
        string resolved = DireWolfLocator.Resolve(
            @"C:\tools\direwolf.exe", @"C:\Program Files\QSPacket", Has(@"C:\Program Files\QSPacket\direwolf.exe"));

        Assert.Equal(@"C:\tools\direwolf.exe", resolved);
    }

    [Fact]
    public void ABundledCopyBesideTheApplicationIsFound()
    {
        string app = Path.Combine("C:", "Apps", "QSPacket");

        Assert.Equal(
            Path.Combine(app, DireWolfLocator.FileName),
            DireWolfLocator.Resolve("", app, Has(Path.Combine(app, DireWolfLocator.FileName))));
    }

    [Fact]
    public void ABundledCopyInItsOwnFolderIsFound()
    {
        string app = Path.Combine("C:", "Apps", "QSPacket");
        string inside = Path.Combine(app, DireWolfLocator.FolderName, DireWolfLocator.FileName);

        Assert.Equal(inside, DireWolfLocator.Resolve("direwolf", app, Has(inside)));
    }

    [Fact]
    public void WithNoCopyTheBareNameIsLeftToPath()
    {
        // The default name and an empty value both mean "find it yourself".
        Assert.Equal("direwolf", DireWolfLocator.Resolve("direwolf", @"C:\Apps\QSPacket", _ => false));
        Assert.Equal("direwolf", DireWolfLocator.Resolve("", @"C:\Apps\QSPacket", _ => false));
        Assert.Equal("direwolf", DireWolfLocator.Resolve(null, @"C:\Apps\QSPacket", _ => false));
    }
}
