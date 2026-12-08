using System.Text;
using Packet.Ax25;
using Packet.Core;
using QSPacket.Core.Aprs;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The APRS bridge decides two things and nothing else: what is worth gating,
/// and whether a packet is one it has just gated. Both are tested here with
/// captured sends, so a mistake shows up as a duplicated or missing
/// transmission rather than as interference on someone's channel.
/// </summary>
public sealed class AprsBridgeTests
{
    private const string OwnCall = "GB7TST";
    private const string FeedPacket = "N0CALL>APRS,WIDE1-1:!4903.50N/07201.75W-Test packet";

    private sealed class Rig
    {
        public int Port = 1;
        public bool Running = true;
        public bool LinkUp = true;

        public List<(int Port, byte[] Bytes)> Transmitted { get; } = [];
        public List<string> GatedUp { get; } = [];

        public AprsBridge Bridge { get; }

        public Rig(string ownCall = OwnCall)
        {
            Bridge = new AprsBridge(
                () => Port,
                _ => Running,
                (port, bytes, _) =>
                {
                    Transmitted.Add((port, bytes));
                    return Task.CompletedTask;
                },
                (line, _) =>
                {
                    if (!LinkUp) return Task.FromResult(false);
                    GatedUp.Add(line);
                    return Task.FromResult(true);
                },
                ownCall);
        }
    }

    private static Ax25Frame FrameFrom(string tnc2)
    {
        Assert.True(AprsPacket.TryParse(tnc2, out var packet));
        return packet.ToAx25();
    }

    [Fact]
    public async Task ARadioPacketAddressedToAprs_IsGatedUp()
    {
        var rig = new Rig();

        await rig.Bridge.OnRadioFrameAsync(rig.Port, FrameFrom(FeedPacket));

        string gated = Assert.Single(rig.GatedUp);

        Assert.Equal("N0CALL>APRS,WIDE1-1:!4903.50N/07201.75W-Test packet", gated);
        Assert.Equal(1, rig.Bridge.GatedUp);
        Assert.Empty(rig.Transmitted);
    }

    /// <summary>NET/ROM, BBS forwarding and person-to-person traffic stay local.</summary>
    [Fact]
    public async Task AFrameForSomebodyElse_IsLeftAlone()
    {
        var rig = new Rig();

        var frame = Ax25Frame.Ui(
            new Callsign("NODES", 0),
            new Callsign(OwnCall, 0),
            Encoding.ASCII.GetBytes("GB7TST>NODES:not for the internet"),
            Ax25Pid.NoLayer3,
            isCommand: true,
            pollFinal: false,
            digipeaters: []);

        await rig.Bridge.OnRadioFrameAsync(rig.Port, frame);

        Assert.Empty(rig.GatedUp);
        Assert.Equal(0, rig.Bridge.GatedUp);
    }

    [Fact]
    public async Task AnotherPort_IsNotGated()
    {
        var rig = new Rig { Port = 1 };

        await rig.Bridge.OnRadioFrameAsync(2, FrameFrom(FeedPacket));

        Assert.Empty(rig.GatedUp);
    }

    /// <summary>Our own beacons come back from the air and must not go up.</summary>
    [Fact]
    public async Task TheNodesOwnPackets_AreNotGatedUp()
    {
        var rig = new Rig();

        string own = "GB7TST-1>APRS:!4903.50N/07201.75W-QSPacket node";

        await rig.Bridge.OnRadioFrameAsync(rig.Port, FrameFrom(own));

        Assert.Empty(rig.GatedUp);
        Assert.Equal(0, rig.Bridge.GatedUp);
    }

    [Fact]
    public async Task AnInternetLine_IsTransmittedOnTheGatewayPort()
    {
        var rig = new Rig();

        await rig.Bridge.OnInternetLineAsync(FeedPacket);

        var (port, bytes) = Assert.Single(rig.Transmitted);

        Assert.Equal(1, port);
        Assert.True(Ax25Frame.TryParse(bytes, Packet.Core.Ax25ParseOptions.Lenient, out var frame));

        var transmitted = AprsPacket.FromAx25(frame);

        Assert.Equal("APRS", transmitted.Destination);
        Assert.Equal("N0CALL", transmitted.Source);
        Assert.Equal(1, rig.Bridge.GatedDown);
    }

    /// <summary>
    /// The packet just gated up comes back down the feed. Sending it again
    /// would double every packet we carry, so it is dropped for a short window.
    /// </summary>
    [Fact]
    public async Task AnEchoOfAGatedPacket_IsNotSentBackToTheRadio()
    {
        var rig = new Rig();

        await rig.Bridge.OnRadioFrameAsync(rig.Port, FrameFrom(FeedPacket));
        await rig.Bridge.OnInternetLineAsync(FeedPacket);

        Assert.Single(rig.GatedUp);
        Assert.Empty(rig.Transmitted);
        Assert.Equal(1, rig.Bridge.DroppedLoops);
    }

    [Fact]
    public async Task WithNoRunningPort_NothingIsTransmitted()
    {
        var rig = new Rig { Running = false };

        await rig.Bridge.OnInternetLineAsync(FeedPacket);

        Assert.Empty(rig.Transmitted);
        Assert.Equal(0, rig.Bridge.GatedDown);
    }

    [Fact]
    public async Task WhenTheLinkIsDown_NothingIsGatedUp()
    {
        var rig = new Rig { LinkUp = false };

        await rig.Bridge.OnRadioFrameAsync(rig.Port, FrameFrom(FeedPacket));

        Assert.Empty(rig.GatedUp);
        Assert.Equal(0, rig.Bridge.GatedUp);
    }

    [Fact]
    public async Task AMalformedFeedLine_IsDropped()
    {
        var rig = new Rig();

        await rig.Bridge.OnInternetLineAsync("not a packet at all");
        await rig.Bridge.OnInternetLineAsync("# a server comment");

        Assert.Empty(rig.Transmitted);
        Assert.Equal(0, rig.Bridge.GatedDown);
    }
}
