using System.Net;
using System.Net.Sockets;
using System.Text;
using Packet.Ax25;
using QSPacket.Core.Aprs;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The APRS-IS side of a gateway: the callsign hash, the TNC2 text that server
/// and radio share, and a real socket login against a fake server on loopback.
/// Nothing here touches the internet, so the tests run offline and cannot make
/// the project depend on a live APRS-IS server being up.
/// </summary>
public sealed class AprsIsTests
{
    // ------------------------------------------------------------- passcode

    /// <summary>
    /// N0CALL is the example the APRS-IS passcode documentation uses, and the
    /// published code for it is 13023. A hash that disagrees with the server
    /// would be refused at login, so this is the one value that must match.
    /// </summary>
    [Fact]
    public void The_Documented_Example_Produces_The_Published_Code()
    {
        Assert.Equal(13023, AprsPasscode.Of("N0CALL"));
    }

    /// <summary>
    /// A second vector, computed by hand from the published algorithm rather
    /// than copied from a server: G8BPQ hashes to 10122. Hand calculation is
    /// stated rather than implied so nobody later mistakes it for an official
    /// test vector.
    /// </summary>
    [Fact]
    public void A_Hand_Computed_Vector_Matches()
    {
        Assert.Equal(10122, AprsPasscode.Of("G8BPQ"));
    }

    /// <summary>
    /// APRS-IS checks the base callsign, so the SSID must not change the code.
    /// A gateway that hashed its SSID would fail every login.
    /// </summary>
    [Fact]
    public void The_Ssid_Is_Not_Part_Of_The_Code()
    {
        Assert.Equal(AprsPasscode.Of("G8BPQ"), AprsPasscode.Of("G8BPQ-7"));
        Assert.Equal(AprsPasscode.Of("g8bpq"), AprsPasscode.Of("G8BPQ"));
    }

    [Fact]
    public void The_Code_Is_A_15_Bit_Value()
    {
        foreach (string call in new[] { "N0CALL", "G8BPQ", "M0LTE", "GB7RDG", "2E0XYZ" })
        {
            int code = AprsPasscode.Of(call);
            Assert.InRange(code, 0, 0x7fff);
        }
    }

    [Fact]
    public void An_Empty_Callsign_Hashes_To_Zero()
    {
        Assert.Equal(0, AprsPasscode.Of(""));
        Assert.Equal(0, AprsPasscode.Of(null));
    }

    // ---------------------------------------------------------------- TNC2

    [Fact]
    public void A_Tnc2_Line_Keeps_Its_Path_And_Payload()
    {
        const string line = "M0LTE-9>APRS,WIDE1-1,WIDE2-2:!5300.00N/00100.00W-Test payload";

        Assert.True(AprsPacket.TryParse(line, out AprsPacket packet));

        Assert.Equal("M0LTE-9", packet.Source);
        Assert.Equal("APRS", packet.Destination);
        Assert.Equal(new[] { "WIDE1-1", "WIDE2-2" }, packet.Digipeaters);
        Assert.Equal("!5300.00N/00100.00W-Test payload", packet.Payload);

        Assert.Equal(line, packet.ToTnc2());
    }

    /// <summary>
    /// A hop that has already been repeated keeps its marker: a monitor needs
    /// to see where the packet has been, and the marker is not part of the
    /// address when the frame is rebuilt.
    /// </summary>
    [Fact]
    public void A_Repeated_Digipeater_Keeps_Its_Marker()
    {
        Assert.True(AprsPacket.TryParse(
            "M0LTE>APRS,WIDE1-1*,WIDE2-1:>status", out AprsPacket packet));

        Assert.Equal(new[] { "WIDE1-1*", "WIDE2-1" }, packet.Digipeaters);
        Assert.Equal("M0LTE>APRS,WIDE1-1*,WIDE2-1:>status", packet.ToTnc2());
    }

    [Fact]
    public void Callsigns_Are_Uppercased_But_The_Payload_Is_Not()
    {
        Assert.True(AprsPacket.TryParse("m0lte-1>aprs:hello World", out AprsPacket packet));

        Assert.Equal("M0LTE-1", packet.Source);
        Assert.Equal("APRS", packet.Destination);
        Assert.Equal("hello World", packet.Payload);
        Assert.Equal("M0LTE-1>APRS:hello World", packet.ToTnc2());
    }

    /// <summary>
    /// Each of these would be rejected or rewritten by the radio or the server,
    /// so none may be treated as a packet.
    /// </summary>
    [Theory]
    [InlineData("# aprsc 2.1.4 keepalive")]
    [InlineData("M0LTE>APRS")]                  // no payload separator
    [InlineData("M0LTE>APRS:")]                 // empty payload
    [InlineData("M0LTE:payload")]               // no destination
    [InlineData(">APRS:payload")]               // no source
    [InlineData("M0LTE>APRS-16:payload")]       // SSID out of range
    [InlineData("M0LTE>APRS,WIDE1-99:payload")] // bad digipeater SSID
    [InlineData("M0 LTE>APRS:payload")]         // space in a callsign
    [InlineData("M0LTE>APRS:bad\u0001payload")] // control character
    [InlineData("")]
    public void Malformed_Lines_Are_Refused(string line)
    {
        Assert.False(AprsPacket.TryParse(line, out _));
    }

    // ---------------------------------------------------------------- AX.25

    /// <summary>
    /// The radio side must carry exactly the packet the internet side held:
    /// same addresses, same path, same payload.
    /// </summary>
    [Fact]
    public void A_Packet_Round_Trips_Through_An_Ax25_Ui_Frame()
    {
        var original = new AprsPacket
        {
            Source = "M0LTE-9",
            Destination = "APRS",
            Digipeaters = ["WIDE1-1", "WIDE2-2"],
            Payload = "!5300.00N/00100.00W-Test",
        };

        Ax25Frame frame = original.ToAx25();

        Assert.True(frame.IsUi);
        Assert.Equal(Ax25Pid.NoLayer3, frame.Pid);

        Assert.True(Ax25Frame.TryParse(frame.ToBytes(), out Ax25Frame? parsed));
        Assert.NotNull(parsed);

        AprsPacket restored = AprsPacket.FromAx25(parsed);

        Assert.Equal(original.Source, restored.Source);
        Assert.Equal(original.Destination, restored.Destination);
        Assert.Equal(original.Digipeaters, restored.Digipeaters);
        Assert.Equal(original.Payload, restored.Payload);
        Assert.Equal(original.ToTnc2(), restored.ToTnc2());
    }

    /// <summary>
    /// A repeated marker is history, not addressing: the frame is built without
    /// it, or the digipeater would repeat the packet for ever.
    /// </summary>
    [Fact]
    public void A_Repeated_Marker_Is_Not_Put_Into_The_Frame()
    {
        var packet = new AprsPacket
        {
            Source = "M0LTE",
            Destination = "APRS",
            Digipeaters = ["WIDE1-1*"],
            Payload = ">test",
        };

        string rendered = AprsPacket.FromAx25(packet.ToAx25()).ToTnc2();

        Assert.Equal("M0LTE>APRS,WIDE1-1:>test", rendered);
    }

    // ----------------------------------------------------------------- socket

    /// <summary>
    /// A real login against a local listener: the exact bytes the server would
    /// see, and a feed line arriving as an event. The server here is this test,
    /// not APRS-IS; nothing leaves the machine.
    /// </summary>
    [Fact]
    public async Task The_Login_And_Feed_Work_Over_A_Real_Socket()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        var received = new List<string>();

        await using var client = new AprsIsClient("127.0.0.1", port, "N0CALL-7", 13023);

        client.PacketReceived += line =>
        {
            lock (received) received.Add(line);
        };

        client.Start();

        using TcpClient server = await listener.AcceptTcpClientAsync()
            .WaitAsync(TimeSpan.FromSeconds(10));

        using NetworkStream stream = server.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        using var writer = new StreamWriter(stream, Encoding.ASCII)
        {
            AutoFlush = true,
            NewLine = "\r\n",
        };

        string? login = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));

        // The SSID is not in the login: APRS-IS validates the base call.
        Assert.Equal("user N0CALL pass 13023 vers QSPacket 0.1", login);

        await writer.WriteLineAsync("# aprsc 2.1.4 server comment");
        await writer.WriteLineAsync("N0CALL-7>APRS,WIDE1-1:!4903.50N/07201.75W-Test");

        await WaitForAsync(
            () => { lock (received) return received.Count > 0; },
            "the feed line to be raised");

        lock (received)
        {
            Assert.Equal("N0CALL-7>APRS,WIDE1-1:!4903.50N/07201.75W-Test", Assert.Single(received));
        }

        await client.StopAsync();
        Assert.False(client.IsConnected);
    }

    /// <summary>
    /// A filter goes on the login line in the documented form, and an outbound
    /// packet reaches the server as the same TNC2 text it was given.
    /// </summary>
    [Fact]
    public async Task A_Filter_Is_Sent_And_An_Outbound_Packet_Is_Written()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var client = new AprsIsClient(
            "127.0.0.1", port, "G8BPQ", AprsPasscode.Of("G8BPQ"), filter: "r/52/0/1000");

        client.Start();

        using TcpClient server = await listener.AcceptTcpClientAsync()
            .WaitAsync(TimeSpan.FromSeconds(10));

        using NetworkStream stream = server.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);
        using var writer = new StreamWriter(stream, Encoding.ASCII)
        {
            AutoFlush = true,
            NewLine = "\r\n",
        };

        string? login = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(
            "user G8BPQ pass 10122 vers QSPacket 0.1 filter r/52/0/1000", login);

        await WaitForAsync(() => client.IsConnected, "the client to report a live link");

        Assert.True(await client.SendAsync("G8BPQ>APRS:!5400.00N/00200.00W-Test"));

        string? forwarded = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal("G8BPQ>APRS:!5400.00N/00200.00W-Test", forwarded);

        await client.StopAsync();
    }

    /// <summary>
    /// Nothing may be queued for a link that is down: a position sent minutes
    /// late is worse than one never sent, and the caller has to know it failed.
    /// </summary>
    [Fact]
    public async Task Sending_With_No_Link_Reports_Failure()
    {
        await using var client = new AprsIsClient("127.0.0.1", 1, "N0CALL", 13023);

        Assert.False(await client.SendAsync("N0CALL>APRS:>test"));
        Assert.False(client.IsConnected);
    }

    /// <summary>
    /// Stopping closes the socket, which the server sees as end of stream. A
    /// link left half-open would keep a slot on the server and a task here.
    /// </summary>
    [Fact]
    public async Task Stopping_Closes_The_Connection()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();

        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        await using var client = new AprsIsClient("127.0.0.1", port, "N0CALL", 13023);

        client.Start();

        using TcpClient server = await listener.AcceptTcpClientAsync()
            .WaitAsync(TimeSpan.FromSeconds(10));

        using NetworkStream stream = server.GetStream();
        using var reader = new StreamReader(stream, Encoding.ASCII);

        await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));

        await client.StopAsync();

        Assert.Equal("stopped", client.Status);

        string? after = await reader.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Null(after);
    }

    /// <summary>
    /// Polls until a condition holds, so a fast machine does not need sleeps and
    /// a slow one is not given a fixed guess.
    /// </summary>
    private static async Task WaitForAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);

        while (DateTime.UtcNow < deadline)
        {
            if (condition()) return;
            await Task.Delay(25);
        }

        Assert.Fail($"{what} did not happen within 10 s");
    }
}
