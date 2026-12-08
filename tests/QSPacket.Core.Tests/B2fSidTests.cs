using System.Text;
using Packet.Fbb;
using QSPacket.Core.Bbs;
using QSPacket.Core.Forwarding;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// Winlink clients require the literal B2 flag in a SID. Packet.Fbb's
/// OfferB2 writes "B12", which Pat rejects as "not B2F", so the gateway must
/// never put that on the wire.
/// </summary>
public sealed class B2fSidTests
{
    [Theory]
    [InlineData("[PDN-1.0-B12FHM$]", "[PDN-1.0-B2FHM$]")]
    [InlineData("[PDN-0.1-B12FHM$]", "[PDN-0.1-B2FHM$]")]
    public void GeneratedSidFlagsBecomeTheB2Form(string generated, string expected)
    {
        Assert.Equal(expected, B2fSid.Line(generated));
    }

    [Theory]
    [InlineData("FF")]
    [InlineData("*** Connected")]
    [InlineData("[not a sid")]
    public void AnythingThatIsNotASidIsLeftAlone(string line)
    {
        Assert.Equal(line, B2fSid.Line(line));
    }

    [Fact]
    public void TheSohOffsetLosesItsLeadingSpaces()
    {
        byte[] frame = BlockFraming.EncodeMessage("A subject", 0, [1, 2, 3, 4]);

        // Packet.Fbb's own frame carries the six-character field.
        Assert.Contains((byte)' ', frame.AsSpan(0, frame[1] + 2).ToArray());

        byte[] compact = B2fBlocks.CompactOffset(frame);

        int length = compact[1];
        int end = 2 + length;
        int offsetNul = Array.LastIndexOf(compact, (byte)0, end - 2, end - 2);
        string offset = Encoding.ASCII.GetString(compact, offsetNul + 1, end - 1 - offsetNul - 1);

        Assert.Equal("0", offset);
        Assert.Equal(frame.Length - 5, compact.Length);
        Assert.Equal(frame[^2..], compact[^2..]);
    }

    [Fact]
    public async Task TheGatewayOpeningSidAdvertisesB2()
    {
        string dir = Path.Combine(
            Path.GetTempPath(), "qspacket-sid-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);

        try
        {
            var store = new BbsStore(Path.Combine(dir, "bbs.json"), "GB7TST-10");
            await store.LoadAsync();

            var exchange = new RmsExchange(store, "GB7TST-10", "N0CALL");
            RmsUpdate opening = await exchange.StartAsync();

            string text = Encoding.ASCII.GetString(opening.Chunks.SelectMany(c => c).ToArray());

            Assert.Contains("B2F", text);
            Assert.DoesNotContain("B12", text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
        }
    }
}
