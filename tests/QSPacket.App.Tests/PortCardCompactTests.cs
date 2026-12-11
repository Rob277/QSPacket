using QSPacket.App.ViewModels;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The compact port card: Details and Traffic always, Try again only when the
/// port has really failed. A port that is simply off is not a failure, so it
/// offers no retry.
/// </summary>
public class PortCardCompactTests
{
    private static PortRow Row(string state, string status) =>
        new(1, "VHF", "KISS", "AX.25", state, status, 192, 0, 0, 0, 0, 0, []);

    [Fact]
    public void AWorkingPortHasNothingToRetry()
    {
        PortRow row = Row("UP", "");

        Assert.False(row.IsFault);
    }

    [Fact]
    public void APortThatFailedOffersTryAgain()
    {
        PortRow row = Row("DOWN", "audio device not found");

        Assert.True(row.IsFault);
        Assert.Equal(LampState.Fault, row.Lamp);
        Assert.Equal("Fault", row.StateWord);
    }

    [Fact]
    public void APortThatWasNeverStartedIsNotAFailure()
    {
        PortRow row = Row("DOWN", "");

        Assert.False(row.IsFault);
        Assert.Equal(LampState.Off, row.Lamp);
        Assert.Equal("Off", row.StateWord);
    }
}
