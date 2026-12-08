using QSPacket.Core.Internet;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A locator has to become coordinates the weather service understands. Getting
/// this wrong puts a station's forecast in the wrong country, which is worse
/// than refusing to answer, so each form is checked against known values.
/// </summary>
public sealed class MaidenheadTests
{
    [Theory]
    [InlineData("FN20", 40.5, -75.0)]
    [InlineData("IO91", 51.5, -1.0)]
    [InlineData("JO01", 51.5, 1.0)]
    public void FourCharacterSquare_ReturnsItsCentre(string grid, double latitude, double longitude)
    {
        Assert.True(Maidenhead.TryParse(grid, out double lat, out double lon));

        Assert.Equal(latitude, lat, 3);
        Assert.Equal(longitude, lon, 3);
    }

    [Fact]
    public void SixCharacterSquare_NarrowsThePosition()
    {
        Assert.True(Maidenhead.TryParse("IO91WM", out double lat, out double lon));

        // The subsquare centre, not the centre of IO91.
        Assert.Equal(51.52, lat, 2);
        Assert.Equal(-0.13, lon, 2);
    }

    [Fact]
    public void EightCharacterSquare_IsReadToTheLastDigit()
    {
        Assert.True(Maidenhead.TryParse("IO91WM12", out double lat, out double lon));

        Assert.Equal(51.51, lat, 2);
        Assert.Equal(-0.15, lon, 2);
    }

    [Theory]
    [InlineData("")]
    [InlineData("AB")]
    [InlineData("ZZ99")]
    [InlineData("IO91WM1")]
    [InlineData("IO9X")]
    public void AnythingElse_IsRefused(string grid)
    {
        Assert.False(Maidenhead.TryParse(grid, out _, out _));
    }

    [Fact]
    public void ANodePosition_CanBeLabelledWithASquare()
    {
        Assert.Equal("IO91", Maidenhead.FromPosition(51.5, -1.0));
    }
}
