using M0LTE.Fec;

namespace QSPacket.Core.Ports;

/// <summary>
/// AX.25 frame check sequence handling.
/// <para>
/// The FCS is CRC-16/X.25 computed over the frame <i>excluding</i> the FCS
/// itself, with the two octets transmitted <b>low byte first</b>. This was
/// confirmed empirically against the AX.25 library's own output rather than
/// assumed, because getting the byte order wrong produces a frame that looks
/// structurally valid but fails on air.
/// </para>
/// <para>
/// The FCS is not part of the frame as far as <c>Ax25Frame.TryParse</c> is
/// concerned: a KISS TNC carries the FCS on the wire and the host strips it
/// before parsing. Feeding a frame that still has its FCS to the parser appears
/// to succeed but silently leaks two bytes into the information field.
/// </para>
/// </summary>
public static class Ax25Fcs
{
    /// <summary>Number of FCS octets appended to an AX.25 frame.</summary>
    public const int Length = 2;

    /// <summary>
    /// Computes the FCS for a frame that does not already carry one.
    /// </summary>
    public static ushort Compute(ReadOnlySpan<byte> frameWithoutFcs) =>
        Crc16X25.Compute(frameWithoutFcs);

    /// <summary>
    /// Appends the FCS in wire order (low byte first).
    /// </summary>
    public static byte[] Append(ReadOnlySpan<byte> frameWithoutFcs)
    {
        ushort fcs = Compute(frameWithoutFcs);
        var result = new byte[frameWithoutFcs.Length + Length];
        frameWithoutFcs.CopyTo(result);
        result[^2] = (byte)(fcs & 0xFF);
        result[^1] = (byte)(fcs >> 8);
        return result;
    }

    /// <summary>
    /// Reads the FCS from the end of a wire frame (low byte first).
    /// </summary>
    public static ushort Read(ReadOnlySpan<byte> frameWithFcs)
    {
        if (frameWithFcs.Length < Length)
            throw new ArgumentException("Frame is too short to contain an FCS.", nameof(frameWithFcs));

        return (ushort)(frameWithFcs[^2] | (frameWithFcs[^1] << 8));
    }

    /// <summary>
    /// True when the frame's trailing FCS matches its content.
    /// </summary>
    public static bool Verify(ReadOnlySpan<byte> frameWithFcs)
    {
        if (frameWithFcs.Length <= Length) return false;

        int contentLength = frameWithFcs.Length - Length;
        return Compute(frameWithFcs[..contentLength]) == Read(frameWithFcs);
    }

    /// <summary>
    /// Removes the FCS, returning the host form the parser expects.
    /// </summary>
    public static byte[] Strip(ReadOnlySpan<byte> frameWithFcs)
    {
        if (frameWithFcs.Length <= Length)
            throw new ArgumentException("Frame is too short to contain content.", nameof(frameWithFcs));

        return frameWithFcs[..^Length].ToArray();
    }

    /// <summary>
    /// Normalises a frame received from a modem into host form.
    /// <para>
    /// <b>Why this takes an explicit flag rather than detecting the format.</b>
    /// AX.25 has no length field: a frame's information field runs to whatever
    /// the frame boundary is. That means a frame carrying a corrupt FCS and a
    /// frame the modem already stripped are structurally indistinguishable —
    /// both parse, and both leave bytes in the information field. Guessing
    /// between them means silently accepting damaged frames as good ones.
    /// </para>
    /// <para>
    /// So the caller states the convention. KISS carries the FCS (Dire Wolf,
    /// NinoTNC and hardware TNCs all do), which is the default. A transport
    /// that strips the FCS itself passes <paramref name="modemStripsFcs"/>.
    /// With the convention known, a failed check means one thing: the frame
    /// was damaged in transit.
    /// </para>
    /// </summary>
    /// <param name="receivedFrame">The frame exactly as the modem handed it up.</param>
    /// <param name="modemStripsFcs">
    /// True when this modem removes the FCS before delivering frames. False
    /// (the default) when the FCS is present, as it is for KISS.
    /// </param>
    public static FcsNormalisation Normalise(
        ReadOnlySpan<byte> receivedFrame, bool modemStripsFcs = false)
    {
        // A modem that strips the FCS has already done the checking; all we can
        // do is confirm the result parses as a frame.
        if (modemStripsFcs)
        {
            if (receivedFrame.Length <= Length)
                return new FcsNormalisation(null, FcsState.TooShort);

            if (Packet.Ax25.Ax25Frame.TryParse(
                    receivedFrame, Packet.Core.Ax25ParseOptions.Lenient, out _))
                return new FcsNormalisation(receivedFrame.ToArray(), FcsState.AbsentButParseable);

            return new FcsNormalisation(null, FcsState.Invalid);
        }

        // The FCS is present: it must verify, or the frame is damaged.
        if (receivedFrame.Length <= Length)
            return new FcsNormalisation(null, FcsState.TooShort);

        if (Verify(receivedFrame))
            return new FcsNormalisation(Strip(receivedFrame), FcsState.ValidAndStripped);

        return new FcsNormalisation(null, FcsState.Invalid);
    }
}

/// <summary>What happened when a received frame's FCS was examined.</summary>
public enum FcsState
{
    /// <summary>A valid FCS was present and has been removed.</summary>
    ValidAndStripped,

    /// <summary>No FCS was present, but the frame parses as AX.25.</summary>
    AbsentButParseable,

    /// <summary>The frame's FCS did not match: the frame is corrupt.</summary>
    Invalid,

    /// <summary>Too short to be a frame at all.</summary>
    TooShort,
}

/// <summary>The result of normalising a received frame.</summary>
public readonly record struct FcsNormalisation(byte[]? Frame, FcsState State)
{
    /// <summary>True when the frame is usable.</summary>
    public bool IsUsable => Frame is not null;

    /// <summary>True when the frame was damaged in transit.</summary>
    public bool IsCorrupt => State is FcsState.Invalid or FcsState.TooShort;
}
