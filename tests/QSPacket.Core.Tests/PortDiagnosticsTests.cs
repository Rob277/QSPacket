using QSPacket.Core.Config;
using QSPacket.Core.Node;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// What the port details panel says. The rule under test is the one that keeps
/// the panel honest: a value that is not known reads as words, never as a
/// guessed device, rate or fault.
/// </summary>
public class PortDiagnosticsTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 9, 10, 0, 0, TimeSpan.Zero);

    private static PortStatus Status(bool up = true, string? reason = null) => new()
    {
        PortNum = 2,
        Id = "VHF",
        IsActive = up,
        StatusMessage = reason,
        FramesTx = 12,
        FramesRx = 30,
        FramesBad = 0,
        LastTx = Start,
        LastRx = Start.AddSeconds(5),
    };

    private static PortConfig Config() => new()
    {
        PortNum = 2,
        Id = "VHF",
        Type = "KISS",
        TcpPort = 8001,
        IpAddr = "192.0.2.10",
    };

    [Fact]
    public void ADownPortCarriesItsReason()
    {
        var diagnostics = PortDiagnostics.Build(
            Status(up: false, reason: "KISS host did not answer"), Config(), [], 0, 0);

        Assert.False(diagnostics.IsActive);
        Assert.Equal("KISS host did not answer", diagnostics.DownReason);
        Assert.Contains(diagnostics.Lines, l => l.Label == "Why" && l.Value == "KISS host did not answer");
        Assert.Contains("KISS host did not answer", diagnostics.Summary);
    }

    [Fact]
    public void ADownPortWithNoReasonSaysSoInsteadOfNothing()
    {
        var diagnostics = PortDiagnostics.Build(Status(up: false), Config(), [], 0, 0);

        Assert.Equal("down, no reason given", diagnostics.DownReason);
    }

    [Fact]
    public void LastTxAndLastRxReadAsClockTimes()
    {
        var diagnostics = PortDiagnostics.Build(Status(), Config(), [], 0, 0);

        Assert.Equal(Start.LocalDateTime.ToString("HH:mm:ss"), diagnostics.LastTx);
        Assert.Equal(Start.AddSeconds(5).LocalDateTime.ToString("HH:mm:ss"), diagnostics.LastRx);
    }

    [Fact]
    public void APortThatNeverCarriedAFrameSaysNever()
    {
        var status = Status();
        status.LastTx = null;
        status.LastRx = null;

        var diagnostics = PortDiagnostics.Build(status, Config(), [], 0, 0);

        Assert.Equal("never", diagnostics.LastTx);
        Assert.Equal("never", diagnostics.LastRx);
    }

    [Fact]
    public void ASilentPortReadsAsIdleNotAsZero()
    {
        var diagnostics = PortDiagnostics.Build(Status(), Config(), [], 0.0, 0.01);

        Assert.Equal("idle", diagnostics.TxRate);
        Assert.Equal("idle", diagnostics.RxRate);
        Assert.Contains("idle", string.Join(" ", diagnostics.Lines.Select(l => l.Value)));
    }

    [Fact]
    public void ARateOverAWindowReadsPerMinute()
    {
        var diagnostics = PortDiagnostics.Build(Status(), Config(), [], 6.5, 12.25);

        Assert.Equal("6.5/min", diagnostics.TxRate);
        Assert.Equal("12.3/min", diagnostics.RxRate);
    }

    [Fact]
    public void ASoundcardPortNamesItsDeviceAndItsModem()
    {
        var config = Config();
        config.Type = "SOUNDCARD";
        config.AudioDevice = "Speakers (USB Audio)";
        config.PttMethod = "RTS";
        config.PttPort = "COM3";

        var diagnostics = PortDiagnostics.Build(Status(), config, [], 0, 0);

        Assert.Equal("Dire Wolf on KISS TCP", diagnostics.Transport);
        Assert.Equal("Speakers (USB Audio)", diagnostics.AudioDevice);
        Assert.Equal("RTS on COM3", diagnostics.Ptt);
    }

    [Fact]
    public void ASoundcardPortWithNoDeviceNamesTheModemDefault()
    {
        var config = Config();
        config.Type = "SOUNDCARD";

        var diagnostics = PortDiagnostics.Build(Status(), config, [], 0, 0);

        Assert.Equal("Dire Wolf default device", diagnostics.AudioDevice);
        Assert.Equal("not set, so the modem decides", diagnostics.Ptt);
    }

    [Fact]
    public void AnOrdinaryPortDoesNotUseAudio()
    {
        var diagnostics = PortDiagnostics.Build(Status(), Config(), [], 0, 0);

        Assert.Equal("not used", diagnostics.AudioDevice);
    }

    [Fact]
    public void ASerialPortNamesTheLineAndTheSpeed()
    {
        var config = Config();
        config.TcpPort = null;
        config.ComPort = "COM7";
        config.BaudRate = 9600;

        var diagnostics = PortDiagnostics.Build(Status(), config, [], 0, 0);

        Assert.Equal("KISS serial COM7 at 9600", diagnostics.Transport);
    }

    [Fact]
    public void APortWithNoConfigSaysNotConfigured()
    {
        var diagnostics = PortDiagnostics.Build(Status(), null, [], 0, 0);

        Assert.Equal("not configured", diagnostics.Transport);
        Assert.Equal("not known", diagnostics.AudioDevice);
    }

    [Fact]
    public void TheNewestErrorThatNamesThePortIsShown()
    {
        RuntimeEvent[] events =
        [
            new(Start, DiagnosticSeverity.Error, "Port", "Port 2: KISS host refused the connection"),
            new(Start.AddMinutes(1), DiagnosticSeverity.Error, "Port", "Port 2: KISS host still refused"),
            new(Start.AddMinutes(2), DiagnosticSeverity.Warning, "Port", "Port 2: warning only"),
            new(Start.AddMinutes(3), DiagnosticSeverity.Error, "Port", "Port 3: a different port failed"),
        ];

        var diagnostics = PortDiagnostics.Build(Status(up: false), Config(), events, 0, 0);

        Assert.StartsWith(Start.AddMinutes(1).LocalDateTime.ToString("HH:mm:ss"), diagnostics.LastError);
        Assert.Contains("still refused", diagnostics.LastError);
    }

    [Fact]
    public void APortWithNoErrorSaysNone()
    {
        RuntimeEvent[] events =
        [
            new(Start, DiagnosticSeverity.Error, "Port", "Port 3: a different port failed"),
            new(Start, DiagnosticSeverity.Warning, "Port", "Port 2: warning only"),
        ];

        var diagnostics = PortDiagnostics.Build(Status(), Config(), events, 0, 0);

        Assert.Equal("none", diagnostics.LastError);
    }

    [Fact]
    public void BadFramesAreCountedInWords()
    {
        var status = Status();
        status.FramesBad = 3;

        Assert.Equal("3 bad frames", PortDiagnostics.Build(status, Config(), [], 0, 0).BadFrames);

        status.FramesBad = 0;
        Assert.Equal("none", PortDiagnostics.Build(status, Config(), [], 0, 0).BadFrames);
    }
}
