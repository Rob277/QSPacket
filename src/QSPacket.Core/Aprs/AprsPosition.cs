using System.Globalization;

namespace QSPacket.Core.Aprs;

/// <summary>
/// A position read from an APRS payload.
/// <para>
/// Only the uncompressed position without a timestamp is read, because that is
/// the shape almost every beacon on the air uses and it is the one that can be
/// checked character by character. Everything else - compressed, Mic-E, a
/// timestamped position - is refused, because a wrong point on a map is worse
/// than no point: a sysop would look for a station where it is not.
/// </para>
/// </summary>
public sealed record AprsPosition(string Call, double Latitude, double Longitude, DateTimeOffset At)
{
    /// <summary>
    /// Reads a position from a packet's payload. Returns false for anything this
    /// parser does not understand, including a message or a status packet.
    /// </summary>
    public static bool TryParse(AprsPacket packet, DateTimeOffset at, out AprsPosition position)
    {
        ArgumentNullException.ThrowIfNull(packet);

        position = null!;

        string payload = packet.Payload;

        // '!' and '=' carry a position with no timestamp. '=' means the station
        // has a messaging capability, which does not change the position.
        if (payload.Length < 19) return false;
        if (payload[0] is not ('!' or '=')) return false;

        // Latitude: ddmm.mmN. The decimal part is the minutes' hundredths.
        if (!TryMinutes(payload.AsSpan(1, 7), 2, out double lat)) return false;

        char ns = payload[8];
        if (ns is not ('N' or 'S')) return false;

        // The symbol table character sits between the two halves.
        char table = payload[9];
        if (table is < ' ' or > '~') return false;

        // Longitude: dddmm.mmW.
        if (!TryMinutes(payload.AsSpan(10, 8), 3, out double lon)) return false;

        char ew = payload[18];
        if (ew is not ('E' or 'W')) return false;

        double latitude = ns == 'S' ? -lat : lat;
        double longitude = ew == 'W' ? -lon : lon;

        if (latitude is < -90 or > 90 || longitude is < -180 or > 180) return false;

        // A station at 0,0 has not sent a position; it has sent a default. Do
        // not plot it in the Gulf of Guinea because a field was left blank.
        if (latitude == 0 && longitude == 0) return false;

        position = new AprsPosition(packet.Source, latitude, longitude, at);

        return true;
    }

    /// <summary>
    /// Parses "4903.50N" style degrees and minutes. <paramref name="degreeDigits"/>
    /// is 2 for latitude and 3 for longitude.
    /// </summary>
    private static bool TryMinutes(ReadOnlySpan<char> text, int degreeDigits, out double value)
    {
        value = 0;

        // ddmm.mm = degreeDigits + 5 characters, and a dot before the last two.
        if (text.Length != degreeDigits + 5) return false;
        if (text[degreeDigits + 2] != '.') return false;

        for (int i = 0; i < text.Length; i++)
        {
            if (i == degreeDigits + 2) continue;
            if (!char.IsAsciiDigit(text[i])) return false;
        }

        double degrees = int.Parse(text[..degreeDigits], CultureInfo.InvariantCulture);
        double minutes = double.Parse(text.Slice(degreeDigits, 5), CultureInfo.InvariantCulture);

        if (minutes >= 60) return false;

        value = degrees + minutes / 60;

        return true;
    }
}
