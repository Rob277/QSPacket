using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Free space has to be measured on the filesystem that holds the models
/// folder. On a Pi that is often a USB mount, and reporting the SD card's free
/// space instead is how a download fills the wrong device.
/// </summary>
public sealed class FileSystemSpaceTests
{
    [Fact]
    public void AUsbMountIsChosenOverTheRootFilesystem()
    {
        string? mount = FileSystemSpace.PickMount(
            "/mnt/usb/models", ["/", "/mnt/usb"]);

        Assert.Equal("/mnt/usb", mount);
    }

    [Fact]
    public void APathOnTheRootFilesystemUsesTheRoot()
    {
        string? mount = FileSystemSpace.PickMount(
            "/var/lib/qspacket/models", ["/", "/mnt/usb"]);

        Assert.Equal("/", mount);
    }

    [Fact]
    public void ASimilarlyNamedMountIsNotAConfusion()
    {
        // /mnt/usb2 starts with /mnt/usb but is a different filesystem.
        string? mount = FileSystemSpace.PickMount(
            "/mnt/usb2/models", ["/", "/mnt/usb"]);

        Assert.Equal("/", mount);
    }

    [Fact]
    public void AMountPointItselfIsWithinIt()
    {
        Assert.True(FileSystemSpace.IsWithinMount("/mnt/usb", "/mnt/usb"));
    }

    [Theory]
    [InlineData("/mnt/usb/models", "/mnt/usb", true)]
    [InlineData("/mnt/usb2/models", "/mnt/usb", false)]
    [InlineData("/mnt/usb", "/", true)]
    [InlineData("/", "/", true)]
    [InlineData(@"C:\QSPacket\models", @"C:\", true)]
    [InlineData(@"D:\QSPacket\models", @"C:\", false)]
    [InlineData(@"C:\QSPacket\models", @"C:", true)]
    [InlineData("C:/QSPacket/models", @"C:\", true)]
    public void BoundaryChecksAreExact(string path, string mount, bool expected)
    {
        Assert.Equal(expected, FileSystemSpace.IsWithinMount(path, mount));
    }

    [Fact]
    public void NestedMountsResolveToTheLongestMatch()
    {
        string? mount = FileSystemSpace.PickMount(
            "/mnt/usb/weights/qspacket/models", ["/", "/mnt", "/mnt/usb", "/mnt/usb/weights"]);

        Assert.Equal("/mnt/usb/weights", mount);
    }

    [Fact]
    public void AvailableBytesOnARealFolder_IsPositive()
    {
        string folder = Path.Combine(Path.GetTempPath(), "qspacket-space-tests");
        Directory.CreateDirectory(folder);

        Assert.True(FileSystemSpace.AvailableBytes(folder) > 0);
    }

    [Fact]
    public void AvailableBytesForANonsensePath_IsUnknownRatherThanZero()
    {
        Assert.Equal(-1, FileSystemSpace.AvailableBytes(""));
        Assert.Equal(-1, FileSystemSpace.AvailableBytes("\0bad"));
    }
}
