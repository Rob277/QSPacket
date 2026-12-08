namespace QSPacket.Core.Aprs;

/// <summary>
/// The APRS-IS passcode: a 15-bit hash of the station's own callsign.
/// <para>
/// The servers use it to tell a station that may inject packets from one that
/// may only read the feed. It is not a secret and not a security control: the
/// algorithm is published, and anyone can compute it for any callsign. Its only
/// purpose is to stop a mistyped callsign from pushing traffic onto the network,
/// so it is calculated here rather than asked for.
/// </para>
/// <para>
/// The SSID is not part of the hash. APRS-IS validates the base callsign, so
/// G8BPQ-7 and G8BPQ produce the same code, and logging in with either is the
/// same login.
/// </para>
/// </summary>
public static class AprsPasscode
{
    /// <summary>The seed every implementation starts from.</summary>
    private const int Seed = 0x73e2;

    /// <summary>
    /// The code for a callsign, or 0 for something that is not a callsign.
    /// <para>
    /// Zero is also a real code for a few callsigns, so callers must not read it
    /// as "invalid" on its own; passcode checking on the server side compares
    /// the computed value, never a truthiness test.
    /// </para>
    /// </summary>
    public static int Of(string? callsign)
    {
        string baseCall = BaseCall(callsign);

        if (baseCall.Length == 0) return 0;

        int hash = Seed;

        // Characters are consumed in pairs: the first of a pair goes into the
        // high byte, the second into the low byte. An odd-length callsign ends
        // with a single character in the high byte, which is what the original
        // APRS-IS server code does, so the last pair is not padded.
        for (int i = 0; i < baseCall.Length; i += 2)
        {
            hash ^= baseCall[i] << 8;

            if (i + 1 < baseCall.Length) hash ^= baseCall[i + 1];
        }

        return hash & 0x7fff;
    }

    /// <summary>
    /// The part of a callsign the hash covers: upper case, without an SSID, and
    /// never more than the eight characters the AX.25 address allows.
    /// </summary>
    public static string BaseCall(string? callsign)
    {
        string trimmed = (callsign ?? "").Trim().ToUpperInvariant();

        int dash = trimmed.IndexOf('-');
        if (dash >= 0) trimmed = trimmed[..dash];

        // APRS-IS hashes at most eight characters even though AX.25 addresses
        // are six: the server implementation reads a fixed buffer, and a longer
        // value hashed here would never match what the server computed.
        return trimmed.Length > 8 ? trimmed[..8] : trimmed;
    }
}
