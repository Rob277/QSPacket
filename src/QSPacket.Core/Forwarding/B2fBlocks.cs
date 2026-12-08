namespace QSPacket.Core.Forwarding;

/// <summary>
/// Wire-shape fixes for the FBB blocked transfer.
/// <para>
/// Packet.Fbb renders the SOH header's offset right-justified in six characters
/// (<c>"     0"</c>), copying LinBPQ's B1 shape. The spec allows any width from
/// one to six digits, and wl2k-go (Pat) parses the field with an integer
/// conversion that does not tolerate the padding: a real Pat client accepts the
/// proposal, starts the transfer, then fails with "Offset header not parseable
/// as integer". Removing the spaces keeps the field valid for every reader and
/// makes the offset what Pat itself emits.
/// </para>
/// </summary>
public static class B2fBlocks
{
    private const byte Soh = 0x01;

    /// <summary>
    /// Strips leading spaces from the SOH header's offset field, shortening the
    /// header's length byte to match. Anything that is not a SOH frame is
    /// returned unchanged.
    /// </summary>
    public static byte[] CompactOffset(byte[] frame)
    {
        if (frame.Length < 5 || frame[0] != Soh) return frame;

        int length = frame[1];
        int headerEnd = 2 + length;

        // SOH len, at least a title NUL, an offset and its NUL.
        if (headerEnd > frame.Length || headerEnd < 5 || frame[headerEnd - 1] != 0)
            return frame;

        int offsetNul = -1;

        for (int i = headerEnd - 2; i >= 2; i--)
        {
            if (frame[i] != 0) continue;
            offsetNul = i;
            break;
        }

        if (offsetNul < 2) return frame;

        int offsetStart = offsetNul + 1;
        int offsetEnd = headerEnd - 1;
        int firstDigit = offsetStart;

        while (firstDigit < offsetEnd && frame[firstDigit] == (byte)' ') firstDigit++;

        int spaces = firstDigit - offsetStart;
        if (spaces == 0) return frame;

        int offsetLength = offsetEnd - firstDigit;
        int newLength = length - spaces;

        var compact = new byte[frame.Length - spaces];
        compact[0] = Soh;
        compact[1] = (byte)newLength;

        frame.AsSpan(2, offsetStart - 2).CopyTo(compact.AsSpan(2));
        frame.AsSpan(firstDigit, offsetLength).CopyTo(compact.AsSpan(offsetStart));
        compact[offsetStart + offsetLength] = 0;
        frame.AsSpan(headerEnd).CopyTo(compact.AsSpan(offsetStart + offsetLength + 1));

        return compact;
    }
}
