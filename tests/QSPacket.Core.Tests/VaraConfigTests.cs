using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// A VARA channel is one point-to-point HF link carried by Mercury or Data2G
/// over the modem's control and data sockets. The settings have to survive a
/// save, and a typo has to be an error beside the port rather than a link that
/// fails to open later.
/// </summary>
public sealed class VaraConfigTests
{
    private readonly ConfigParser _parser = new();

    [Fact]
    public void AVaraPort_RoundTripsThroughTheFile()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=3
            ID=Mercury HF
            TYPE=VARA
            IPADDR=127.0.0.1
            TCPPORT=8300
            VARAPROGRAM=mercury
            VARADATAPORT=8301
            VARAROLE=active
            BAND=Hf
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);

        Assert.Equal("MERCURY", port.VaraProgram);
        Assert.Equal(8301, port.VaraDataPort);
        Assert.Equal("ACTIVE", port.VaraRole);
        Assert.DoesNotContain(port.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        string saved = _parser.Serialize(config);

        Assert.Contains("TYPE=VARA", saved);
        Assert.Contains("VARAPROGRAM=MERCURY", saved);
        Assert.Contains("VARADATAPORT=8301", saved);
        Assert.Contains("VARAROLE=ACTIVE", saved);

        var reloaded = _parser.Parse(saved);
        var again = Assert.Single(reloaded.Ports);

        Assert.Equal("MERCURY", again.VaraProgram);
        Assert.Equal(8301, again.VaraDataPort);
        Assert.Equal("ACTIVE", again.VaraRole);
        Assert.Equal(8300, again.TcpPort);
    }

    /// <summary>
    /// STANDBY is what a channel that says nothing about its role is: both
    /// modems listen, and only the chosen one is preferred for outbound calls.
    /// </summary>
    [Fact]
    public void AVaraPortWithNoRole_IsStandbyAndWritesNoRoleLine()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=4
            TYPE=VARA
            TCPPORT=8310
            VARAPROGRAM=DATA2G
            VARADATAPORT=8311
            BAND=Hf
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);

        Assert.Equal("STANDBY", port.VaraRole);
        Assert.DoesNotContain("VARAROLE", _parser.Serialize(config));
    }

    /// <summary>A node with no VARA port must not grow any of these settings.</summary>
    [Fact]
    public void APlainPort_KeepsTheVaraSettingsEmpty()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=1
            TYPE=ASYNC
            COMPORT=COM3
            BAND=VhfUhf
            ENDPORT
            """);

        var port = Assert.Single(config.Ports);

        Assert.Equal("", port.VaraProgram);
        Assert.Null(port.VaraDataPort);
        Assert.Equal("STANDBY", port.VaraRole);
        Assert.DoesNotContain("VARA", _parser.Serialize(config));
    }

    [Theory]
    [InlineData("VARAPROGRAM=HAMLIB", "VARAPROGRAM")]
    [InlineData("VARAPROGRAM=", "VARAPROGRAM")]
    [InlineData("VARADATAPORT=0", "VARADATAPORT")]
    [InlineData("VARADATAPORT=70000", "VARADATAPORT")]
    [InlineData("VARADATAPORT=abc", "VARADATAPORT")]
    [InlineData("VARAROLE=PRIMARY", "VARAROLE")]
    public void ABadVaraValue_IsAnErrorBesideThePort(string line, string directive)
    {
        var config = _parser.Parse($"""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=3
            TYPE=VARA
            TCPPORT=8300
            VARAPROGRAM=MERCURY
            VARADATAPORT=8301
            BAND=Hf
            {line}
            ENDPORT
            """);

        Assert.Contains(Assert.Single(config.Ports).Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error && d.Message.Contains(directive));
    }

    /// <summary>
    /// A VARA channel without its two sockets or its modem name cannot open,
    /// so each missing piece is named.
    /// </summary>
    [Fact]
    public void AVaraPortWithoutItsSocketsOrProgram_ReportsEachOne()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=5
            TYPE=VARA
            BAND=Hf
            ENDPORT
            """);

        var diagnostics = Assert.Single(config.Ports).Diagnostics;

        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error &&
                                          d.Message.Contains("VARAPROGRAM"));
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error &&
                                          d.Message.Contains("TCPPORT"));
        Assert.Contains(diagnostics, d => d.Severity == DiagnosticSeverity.Error &&
                                          d.Message.Contains("VARADATAPORT"));
    }

    /// <summary>
    /// Both modems may listen, but only one may be preferred for outbound
    /// calls: two ACTIVE roles would fight over the transmitter.
    /// </summary>
    [Fact]
    public void TwoActiveVaraPorts_WarnThatOnlyOneCanBePreferred()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=3
            TYPE=VARA
            TCPPORT=8300
            VARAPROGRAM=MERCURY
            VARADATAPORT=8301
            VARAROLE=ACTIVE
            BAND=Hf
            ENDPORT
            PORT
            PORTNUM=4
            TYPE=VARA
            TCPPORT=8310
            VARAPROGRAM=DATA2G
            VARADATAPORT=8311
            VARAROLE=ACTIVE
            BAND=Hf
            ENDPORT
            """);

        Assert.Contains(config.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("VARAROLE") &&
            d.Message.Contains("3") && d.Message.Contains("4"));
    }

    /// <summary>One ACTIVE channel is the intended arrangement and stays quiet.</summary>
    [Fact]
    public void OneActiveVaraPort_IsNotAWarning()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=3
            TYPE=VARA
            TCPPORT=8300
            VARAPROGRAM=MERCURY
            VARADATAPORT=8301
            VARAROLE=ACTIVE
            BAND=Hf
            ENDPORT
            PORT
            PORTNUM=4
            TYPE=VARA
            TCPPORT=8310
            VARAPROGRAM=DATA2G
            VARADATAPORT=8311
            BAND=Hf
            ENDPORT
            """);

        Assert.DoesNotContain(config.Diagnostics, d => d.Message.Contains("VARAROLE"));
    }

    /// <summary>
    /// A quality or a beacon on a VARA channel would put NET/ROM or a timed
    /// transmission on a point-to-point link, which the spec rules out.
    /// </summary>
    [Fact]
    public void AVaraPortWithNetRomOrBeaconSettings_WarnsThatTheyDoNotRunThere()
    {
        var config = _parser.Parse("""
            NODECALL=GB7TST-7
            PORT
            PORTNUM=3
            TYPE=VARA
            TCPPORT=8300
            VARAPROGRAM=MERCURY
            VARADATAPORT=8301
            QUALITY=200
            BEACON=1
            BEACONINTERVAL=30
            BAND=Hf
            ENDPORT
            """);

        Assert.Contains(config.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("point-to-point") &&
            d.Message.Contains("NET/ROM"));
    }
}
