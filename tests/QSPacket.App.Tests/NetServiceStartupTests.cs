using System.Net;
using System.Net.Sockets;
using System.Text;
using QSPacket.App.ViewModels;
using QSPacket.Core.Config;
using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The optional network services, started from a real configuration file.
/// <para>
/// A switch that is on has to produce a listening service, not just a line in
/// the log: the telnet test connects to the console it configured, and the
/// others check that a service which cannot run says exactly why. APRS-IS is
/// not started here because it would dial a real server.
/// </para>
/// </summary>
public class NetServiceStartupTests
{
    private static string WriteConfig(Action<QspacketConfig> configure)
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-netstart-" + Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(dir);

        var config = new QspacketConfig { NodeCall = "GB7TST-7", NodeAlias = "TSTNODE" };
        configure(config);

        string path = Path.Combine(dir, "qspacket.cfg");
        File.WriteAllText(path, new ConfigParser().Serialize(config));
        return path;
    }

    /// <summary>A port nothing is listening on right now.</summary>
    private static int FreeTcpPort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static int FreeUdpPort()
    {
        using var probe = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.Client.LocalEndPoint!).Port;
    }

    [Fact]
    public async Task TheTelnetConsoleStarts_AndAnswersOnItsPort()
    {
        int port = FreeTcpPort();

        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(config =>
            {
                config.TelnetEnabled = true;
                config.TelnetPort = port;
                config.TelnetBind = "127.0.0.1";
            }),
        };

        await main.StartAsync();

        Assert.Contains($"Telnet console open on 127.0.0.1:{port}", main.OutputText);
        Assert.DoesNotContain("Telnet console could not start", main.OutputText);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port);

        using var stream = client.GetStream();
        string greeting = await ReadUntilAsync(stream, "Callsign :");

        Assert.Contains("QSPacket node console", greeting);
    }

    /// <summary>
    /// A console has no AX.25 port to check a licence against, so exposing it
    /// beyond loopback has to be said out loud rather than left to be found.
    /// </summary>
    [Fact]
    public async Task AConsoleReachableFromTheNetwork_WarnsThatCallersAreNotChecked()
    {
        int port = FreeTcpPort();

        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(config =>
            {
                config.TelnetEnabled = true;
                config.TelnetPort = port;
                config.TelnetBind = "0.0.0.0";
            }),
        };

        await main.StartAsync();

        Assert.Contains("reachable from the network", main.OutputText);
        Assert.Contains("not licence-checked", main.OutputText);
    }

    [Fact]
    public async Task ASwitchedOnTelnetConsoleWithNoPort_SaysWhyItDidNotStart()
    {
        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(config =>
            {
                config.TelnetEnabled = true;
                config.TelnetPort = 0;
            }),
        };

        await main.StartAsync();

        Assert.Contains("TELNETPORT is 0", main.OutputText);
    }

    [Fact]
    public async Task TheSnmpAgentStarts_OnTheConfiguredPort()
    {
        int port = FreeUdpPort();

        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(config =>
            {
                config.SnmpEnabled = true;
                config.SnmpPort = port;
                config.SnmpBind = "127.0.0.1";
            }),
        };

        await main.StartAsync();

        Assert.Contains($"SNMP agent on 127.0.0.1:{port}", main.OutputText);
        Assert.DoesNotContain("SNMP agent could not start", main.OutputText);
    }

    /// <summary>
    /// BPQ does not report a node without a locator, and neither does this:
    /// publishing a node at no position would put a wrong marker on the map.
    /// </summary>
    [Fact]
    public async Task NodeMapWithoutALocator_IsRefusedHonestly()
    {
        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(config =>
            {
                config.NodeMapEnabled = true;
                config.Locator = "";
            }),
        };

        await main.StartAsync();

        Assert.Contains("needs NODECALL and LOCATOR", main.OutputText);
    }

    [Fact]
    public async Task NodeMapWithALocator_StartsReporting()
    {
        await using var main = new MainWindowViewModel
        {
            ConfigPath = WriteConfig(config =>
            {
                config.NodeMapEnabled = true;
                config.Locator = "IO91WM";
                config.MapComment = "Test node";
            }),
        };

        await main.StartAsync();

        Assert.Contains("Node map: reporting GB7TST-7 at IO91WM", main.OutputText);
    }

    private static async Task<string> ReadUntilAsync(
        NetworkStream stream, string marker, int timeoutMs = 5000)
    {
        var text = new StringBuilder();
        var one = new byte[1];

        using var timeout = new CancellationTokenSource(timeoutMs);

        while (!text.ToString().Contains(marker, StringComparison.Ordinal))
        {
            int read;
            try { read = await stream.ReadAsync(one, timeout.Token); }
            catch (OperationCanceledException) { break; }

            if (read == 0) break;
            text.Append((char)one[0]);
        }

        return text.ToString();
    }
}
