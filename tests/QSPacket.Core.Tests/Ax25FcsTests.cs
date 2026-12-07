using System.Text;
using Packet.Ax25;
using Packet.Core;
using QSPacket.Core.Ports;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// FCS handling is where a frame can look fine and still be wrong, so these
/// tests pin the exact convention down.
/// </summary>
public class Ax25FcsTests
{
    private static byte[] MakeHostFrame(out byte[] payload)
    {
        payload = Encoding.ASCII.GetBytes("fcs test payload");
        var frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            payload, Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);

        return frame.ToBytes();
    }

    /// <summary>
    /// The FCS octets go on the wire low byte first. Getting this wrong yields
    /// a frame that looks structurally valid but fails on air.
    /// </summary>
    [Fact]
    public void Append_WritesLowByteFirst()
    {
        byte[] host = MakeHostFrame(out _);

        byte[] wire = Ax25Fcs.Append(host);

        Assert.Equal(host.Length + 2, wire.Length);

        ushort expected = Ax25Fcs.Compute(host);
        Assert.Equal((byte)(expected & 0xFF), wire[^2]);
        Assert.Equal((byte)(expected >> 8), wire[^1]);
    }

    /// <summary>
    /// The appended FCS must match what the AX.25 library itself produces.
    /// This is the check that ties our implementation to the real one.
    /// </summary>
    [Fact]
    public void Append_MatchesTheAx25LibraryOutput()
    {
        var frame = Ax25Frame.Ui(
            new Callsign("QST", 0), new Callsign("N0CALL", 0),
            Encoding.ASCII.GetBytes("fcs test payload"),
            Ax25Pid.NoLayer3, isCommand: true, pollFinal: false, digipeaters: []);

        byte[] ours = Ax25Fcs.Append(frame.ToBytes());
        byte[] theirs = frame.ToBytesWithFcs();

        Assert.Equal(theirs, ours);
    }

    [Fact]
    public void Verify_AcceptsAValidFrame()
    {
        byte[] wire = Ax25Fcs.Append(MakeHostFrame(out _));
        Assert.True(Ax25Fcs.Verify(wire));
    }

    [Fact]
    public void Verify_RejectsASingleBitFlip()
    {
        byte[] wire = Ax25Fcs.Append(MakeHostFrame(out _));
        wire[8] ^= 0x01;

        Assert.False(Ax25Fcs.Verify(wire));
    }

    [Fact]
    public void Verify_RejectsEverySingleBitFlip()
    {
        byte[] original = Ax25Fcs.Append(MakeHostFrame(out _));

        // Every bit position in the content must be covered by the check.
        for (int i = 0; i < original.Length - 2; i++)
        {
            for (int bit = 0; bit < 8; bit++)
            {
                byte[] damaged = (byte[])original.Clone();
                damaged[i] ^= (byte)(1 << bit);

                Assert.False(Ax25Fcs.Verify(damaged));
            }
        }
    }

    [Fact]
    public void Strip_RemovesExactlyTheFcs()
    {
        byte[] host = MakeHostFrame(out _);
        byte[] wire = Ax25Fcs.Append(host);

        Assert.Equal(host, Ax25Fcs.Strip(wire));
    }

    [Fact]
    public void Read_ReturnsTheFcs()
    {
        byte[] host = MakeHostFrame(out _);
        byte[] wire = Ax25Fcs.Append(host);

        Assert.Equal(Ax25Fcs.Compute(host), Ax25Fcs.Read(wire));
    }

    /// <summary>
    /// A frame that still carries its FCS must be stripped before parsing, or
    /// the two FCS bytes leak into the information field. This is the silent
    /// corruption the spike uncovered.
    /// </summary>
    [Fact]
    public void ParsingAFrameWithFcsAttached_LeaksBytesIntoTheInfoField()
    {
        byte[] host = MakeHostFrame(out byte[] payload);
        byte[] wire = Ax25Fcs.Append(host);

        Assert.True(Ax25Frame.TryParse(wire, Ax25ParseOptions.Strict, out var wrong));
        Assert.Equal(payload.Length + 2, wrong.Info.Length);
        Assert.False(wrong.Info.Span.SequenceEqual(payload));

        Assert.True(Ax25Frame.TryParse(Ax25Fcs.Strip(wire), Ax25ParseOptions.Strict, out var right));
        Assert.True(right.Info.Span.SequenceEqual(payload));
    }

    // --------------------------------------------------------------- normalise

    [Fact]
    public void Normalise_StripsAValidFcs()
    {
        byte[] host = MakeHostFrame(out _);
        byte[] wire = Ax25Fcs.Append(host);

        var result = Ax25Fcs.Normalise(wire);

        Assert.Equal(FcsState.ValidAndStripped, result.State);
        Assert.True(result.IsUsable);
        Assert.False(result.IsCorrupt);
        Assert.Equal(host, result.Frame);
    }

    [Fact]
    public void Normalise_RejectsACorruptFrame()
    {
        byte[] wire = Ax25Fcs.Append(MakeHostFrame(out _));
        wire[8] ^= 0x01;

        var result = Ax25Fcs.Normalise(wire);

        Assert.Equal(FcsState.Invalid, result.State);
        Assert.False(result.IsUsable);
        Assert.True(result.IsCorrupt);
    }

    [Fact]
    public void Normalise_RejectsSomethingTooShort()
    {
        var result = Ax25Fcs.Normalise([0x01]);

        Assert.Equal(FcsState.TooShort, result.State);
        Assert.True(result.IsCorrupt);
    }

    /// <summary>
    /// A modem that strips the FCS itself is trusted: the frame is accepted if
    /// it parses. The caller states this convention rather than the code
    /// guessing, because a corrupt FCS and an absent one are structurally
    /// identical in AX.25 (there is no length field to tell them apart).
    /// </summary>
    [Fact]
    public void Normalise_TrustsAModemThatStripsItsOwnFcs()
    {
        byte[] host = MakeHostFrame(out _);

        var result = Ax25Fcs.Normalise(host, modemStripsFcs: true);

        Assert.Equal(FcsState.AbsentButParseable, result.State);
        Assert.True(result.IsUsable);
        Assert.False(result.IsCorrupt);
    }

    /// <summary>
    /// The default assumption is that the FCS is present, as it is for KISS.
    /// A frame whose FCS does not verify is then unambiguously damaged.
    /// </summary>
    [Fact]
    public void Normalise_RejectsAStrippedFrameWhenTheFcsIsExpected()
    {
        byte[] host = MakeHostFrame(out _);

        var result = Ax25Fcs.Normalise(host, modemStripsFcs: false);

        Assert.Equal(FcsState.Invalid, result.State);
        Assert.False(result.IsUsable);
        Assert.True(result.IsCorrupt);
    }

    // ----------------------------------------------------------- modem params

    [Fact]
    public void ModemParameters_ConvertToKissUnits()
    {
        var p = new ModemParameters
        {
            TxDelayMs = 300,
            SlotTimeMs = 100,
            TxTailMs = 50,
            Persist = 63,
        };

        Assert.Equal(30, p.TxDelayKissUnits);
        Assert.Equal(10, p.SlotTimeKissUnits);
        Assert.Equal(5, p.TxTailKissUnits);
        Assert.Equal(63, p.PersistKissUnits);
    }

    /// <summary>
    /// KISS carries these in single bytes, so an out-of-range value must clamp
    /// rather than wrap around and produce a nonsense timing.
    /// </summary>
    [Fact]
    public void ModemParameters_ClampToTheKissByteRange()
    {
        var p = new ModemParameters { TxDelayMs = 99999, SlotTimeMs = 99999, TxTailMs = 99999, Persist = 999 };

        Assert.Equal(255, p.TxDelayKissUnits);
        Assert.Equal(255, p.SlotTimeKissUnits);
        Assert.Equal(255, p.TxTailKissUnits);
        Assert.Equal(255, p.PersistKissUnits);
    }

    [Fact]
    public void ModemParameters_ClampNegativeValuesToZero()
    {
        var p = new ModemParameters { TxDelayMs = -500, Persist = -10 };

        Assert.Equal(0, p.TxDelayKissUnits);
        Assert.Equal(0, p.PersistKissUnits);
    }
}
