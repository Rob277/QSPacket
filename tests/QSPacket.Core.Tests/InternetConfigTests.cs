using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The DX feed and the RMS key are configured from Setup, so they have to
/// survive a save. A directive the node reads but drops on the next save would
/// quietly take the feed down the first time the sysop changed anything else.
/// </summary>
public sealed class InternetConfigTests
{
    private readonly ConfigParser _parser = new();

    [Fact]
    public void TheDxClusterAndRmsKey_AreReadAndWritten()
    {
        var config = _parser.Parse(
            "DXCLUSTERHOST=dx.example.net\nDXCLUSTERPORT=7300\nRMSACCESSKEY=ABC123");

        Assert.Equal("dx.example.net", config.DxClusterHost);
        Assert.Equal(7300, config.DxClusterPort);
        Assert.Equal("ABC123", config.RmsAccessKey);

        string saved = _parser.Serialize(config);

        Assert.Contains("DXCLUSTERHOST=dx.example.net", saved);
        Assert.Contains("DXCLUSTERPORT=7300", saved);
        Assert.Contains("RMSACCESSKEY=ABC123", saved);
    }

    [Fact]
    public void NothingSet_StillNamesAWorkingCluster()
    {
        var config = _parser.Parse("NODECALL=GB7TST-7");

        Assert.Equal("dxc.nc7j.com", config.DxClusterHost);
        Assert.Equal(7373, config.DxClusterPort);
        Assert.Equal("", config.RmsAccessKey);
    }

    [Fact]
    public void AnImpossiblePort_IsReportedAndIgnored()
    {
        var config = _parser.Parse("DXCLUSTERPORT=99999");

        Assert.Equal(7373, config.DxClusterPort);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("DXCLUSTERPORT"));
    }

    [Fact]
    public void TheTelnetP2PPort_IsReadAndWritten()
    {
        var config = _parser.Parse(
            "RMSTELNETPORT=8773\nRMSTELNETBIND=0.0.0.0\nRMSTELNETPASSWORD=s3cret");

        Assert.Equal(8773, config.RmsTelnetPort);
        Assert.Equal("0.0.0.0", config.RmsTelnetBind);
        Assert.Equal("s3cret", config.RmsTelnetPassword);

        string saved = _parser.Serialize(config);

        Assert.Contains("RMSTELNETPORT=8773", saved);
        Assert.Contains("RMSTELNETBIND=0.0.0.0", saved);
        Assert.Contains("RMSTELNETPASSWORD=s3cret", saved);
    }

    [Fact]
    public void TheTelnetP2PListener_IsOffAndLoopbackUntilAsked()
    {
        var config = _parser.Parse("NODECALL=GB7TST-7");

        Assert.Equal(0, config.RmsTelnetPort);
        Assert.Equal("127.0.0.1", config.RmsTelnetBind);
        Assert.Equal("", config.RmsTelnetPassword);
    }

    [Fact]
    public void AnImpossibleTelnetPort_IsReportedAndIgnored()
    {
        var config = _parser.Parse("RMSTELNETPORT=70000");

        Assert.Equal(0, config.RmsTelnetPort);
        Assert.Contains(config.Diagnostics, d => d.Message.Contains("RMSTELNETPORT"));
    }
}
