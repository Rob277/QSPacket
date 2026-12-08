using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The Applications tab's answer mode: whether a slot answers on its own
/// callsign or stays a node command, and the SSIDs stations expect.
/// </summary>
public class ApplicationAnswerModeTests
{
    [Theory]
    [InlineData("BBS", 1)]
    [InlineData("chat", 4)]
    [InlineData("NODE", 7)]
    [InlineData("RMS", 10)]
    [InlineData("WX", null)]
    public void ConventionalSsids_AreTheOnesOperatorsExpect(string alias, int? ssid) =>
        Assert.Equal(ssid, ApplicationEditRow.ConventionalSsid(alias));

    [Fact]
    public void TypingAKnownAlias_MovesAnUntouchedCallsignToItsConventionalSsid()
    {
        var row = ApplicationEditRow.New(2, "GB7TST");
        Assert.Equal("GB7TST-2", row.Callsign);

        row.Alias = "RMS";

        Assert.Equal("GB7TST-10", row.Callsign);
    }

    [Fact]
    public void ACallsignTheSysopTyped_IsNeverRewritten()
    {
        var row = ApplicationEditRow.New(2, "GB7TST");
        row.Callsign = "GB7ABC-3";

        row.Alias = "CHAT";

        Assert.Equal("GB7ABC-3", row.Callsign);
    }

    [Fact]
    public void AnswerMode_SurvivesAConfigRoundTrip()
    {
        var row = ApplicationEditRow.From(new ApplicationConfig
        {
            ApplNum = 2,
            Callsign = "GB7TST-4",
            Alias = "CHAT",
            AnswersOnSsid = false,
        });

        Assert.False(row.AnswerOnSsid);
        Assert.False(row.ToConfig().AnswersOnSsid);
    }

    [Fact]
    public void ANewApplication_AnswersOnItsCallsign()
    {
        Assert.True(ApplicationEditRow.New(3, "GB7TST").ToConfig().AnswersOnSsid);
    }
}
