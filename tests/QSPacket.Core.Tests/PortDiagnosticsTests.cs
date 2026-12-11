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

    // ------------------------------------------------------------ fault chain

    private static PortStatus Serial(bool up, PortFailureStage stage, string reason = "") => new()
    {
        PortNum = 2,
        Id = "vhf",
        Type = "ASYNC",
        IsActive = up,
        StatusMessage = reason,
        FailedStage = stage,
    };

    private static PortConfig SerialConfig() => new()
    {
        PortNum = 2,
        Id = "vhf",
        Type = "ASYNC",
        ComPort = "COM3",
        BaudRate = 9600,
    };

    [Fact]
    public void A_serial_fault_names_the_COM_port_as_the_link_that_failed()
    {
        var chain = PortFaultChain.Build(
            Serial(up: false, PortFailureStage.Device, "Access to the port 'COM3' is denied."),
            SerialConfig());

        Assert.True(chain.HasFailedLink);
        Assert.Equal("COM3", chain.FailedLink!.Name);
        Assert.Contains("Port vhf down", chain.LinkLine);
        Assert.Contains("Serial link not checked", chain.LinkLine);
        Assert.Contains("COM3 failed", chain.LinkLine);
    }

    [Fact]
    public void A_link_fault_names_the_modem_program_and_leaves_the_device_unchecked()
    {
        var status = new PortStatus
        {
            PortNum = 3,
            Id = "hf",
            IsActive = false,
            StatusMessage = "No connection could be made because the target machine actively refused it.",
            FailedStage = PortFailureStage.Transport,
        };

        var chain = PortFaultChain.Build(
            status,
            new PortConfig { PortNum = 3, Id = "hf", Type = "ASYNC", TcpPort = 8001 });

        Assert.Equal("Modem at 127.0.0.1:8001", chain.FailedLink!.Name);
        Assert.Single(chain.Links, link => link.HasFailed);
    }

    [Fact]
    public void An_up_port_has_no_failed_link()
    {
        var chain = PortFaultChain.Build(
            Serial(up: true, PortFailureStage.Device), SerialConfig());

        Assert.False(chain.HasFailedLink);
        Assert.All(chain.Links, link => Assert.Equal(PortFaultChain.Up, link.State));
    }

    /// <summary>
    /// A port that is down for a reason outside the chain — an AXUDP link the
    /// sysop switched off, or a node that has not started — says so at the port
    /// and never marks a cable as failed.
    /// </summary>
    [Fact]
    public void A_port_down_with_no_recorded_stage_names_no_faulty_link()
    {
        var chain = PortFaultChain.Build(
            Serial(up: false, PortFailureStage.None, "AXIPUDP is off in Setup, so this AXUDP link was not opened."),
            SerialConfig());

        Assert.False(chain.HasFailedLink);
        Assert.Contains("AXIPUDP is off", chain.Links[1].Detail);
        Assert.Contains("not checked", chain.LinkLine);
    }

    [Fact]
    public void A_soundcard_fault_shows_the_Dire_Wolf_link_and_its_audio_device()
    {
        var status = new PortStatus
        {
            PortNum = 1,
            Id = "vhf",
            IsActive = false,
            StatusMessage = "Dire Wolf did not open its KISS port.",
            FailedStage = PortFailureStage.Transport,
        };

        var chain = PortFaultChain.Build(
            status,
            new PortConfig { PortNum = 1, Id = "vhf", Type = "SOUNDCARD", AudioDevice = "0.0.0.0" });

        Assert.Equal("Dire Wolf", chain.FailedLink!.Name);
        Assert.Contains("0.0.0.0", chain.LinkLine);
    }

    [Fact]
    public void A_serial_fault_says_to_check_the_cable_and_the_TNC()
    {
        var chain = PortFaultChain.Build(
            Serial(up: false, PortFailureStage.Device, "Access to the port 'COM3' is denied."),
            SerialConfig());

        Assert.Equal("Check that the cable is seated and the TNC is switched on.", chain.FailedAdvice);
        Assert.Same(chain.FailedLink, chain.Links.First(link => link.HasFailed));
    }

    [Fact]
    public void A_soundcard_fault_says_to_start_Dire_Wolf_and_check_the_audio_name()
    {
        var status = new PortStatus
        {
            PortNum = 1,
            Id = "vhf",
            IsActive = false,
            StatusMessage = "Could not start Dire Wolf.",
            FailedStage = PortFailureStage.Transport,
        };

        var chain = PortFaultChain.Build(
            status,
            new PortConfig { PortNum = 1, Id = "vhf", Type = "SOUNDCARD", AudioDevice = "0.0.0.0" });

        Assert.Equal(PortFaultChain.CheckDireWolf, chain.FailedAdvice);
        Assert.Contains("PATH", chain.FailedAdvice);
    }

    [Fact]
    public void A_soundcard_fault_names_the_Dire_Wolf_path_the_node_will_use()
    {
        var status = new PortStatus
        {
            PortNum = 1,
            Id = "vhf",
            IsActive = false,
            StatusMessage = "Could not start Dire Wolf.",
            FailedStage = PortFailureStage.Transport,
        };

        var chain = PortFaultChain.Build(
            status,
            new PortConfig { PortNum = 1, Id = "vhf", Type = "SOUNDCARD", AudioDevice = "0.0.0.0" },
            @"C:\Ham\direwolf\direwolf.exe");

        Assert.Contains(@"C:\Ham\direwolf\direwolf.exe", chain.FailedAdvice);
    }

    [Fact]
    public void The_audio_level_Dire_Wolf_reported_is_on_the_panel()
    {
        var diagnostics = PortDiagnostics.Build(
            Serial(up: true, PortFailureStage.None), SerialConfig(), [], 0, 0, null, 42);

        Assert.Contains("42", diagnostics.AudioLevelText);
        Assert.Contains("relative", diagnostics.AudioLevelText);
        Assert.Contains(diagnostics.Lines, line => line.Label == "Level" && line.Value.Contains("42"));
    }

    [Fact]
    public void An_up_port_has_no_advice()
    {
        var chain = PortFaultChain.Build(
            Serial(up: true, PortFailureStage.Device), SerialConfig());

        Assert.Equal("", chain.FailedAdvice);
    }

    [Fact]
    public void A_port_down_with_no_recorded_stage_gets_no_advice()
    {
        var chain = PortFaultChain.Build(
            Serial(up: false, PortFailureStage.None, "AXIPUDP is off in Setup, so this AXUDP link was not opened."),
            SerialConfig());

        Assert.Equal("", chain.FailedAdvice);
    }

    [Fact]
    public void Every_advice_is_short_enough_for_the_card()
    {
        string[] hints =
        [
            PortFaultChain.CheckCable,
            PortFaultChain.CheckDireWolf,
            PortFaultChain.CheckAudio,
            PortFaultChain.CheckModem,
            PortFaultChain.CheckPeer,
            PortFaultChain.CheckListener,
            PortFaultChain.CheckLoopback,
        ];

        Assert.All(hints, hint => Assert.True(hint.Length <= 90, $"too long: {hint}"));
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
