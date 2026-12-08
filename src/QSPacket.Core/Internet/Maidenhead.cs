namespace QSPacket.Core.Internet;

/// <summary>
/// Maidenhead grid squares, read back to a latitude and longitude.
/// <para>
/// The node stores its position as a locator because that is what packet
/// operators exchange, while the weather service wants coordinates. Only the
/// parse direction is needed: the node's locator is never derived from a
/// position, so there is nothing here that could quietly move a node.
/// </para>
/// </summary>
public static class Maidenhead
{
    /// <summary>
    /// Reads a 4, 6 or 8 character locator and returns the centre of the square,
    /// which is the honest answer for a square that is kilometres across.
    /// </summary>
    public static bool TryParse(string? grid, out double latitude, out double longitude)
    {
        latitude = 0;
        longitude = 0;

        string g = (grid ?? "").Trim().ToUpperInvariant();

        if (g.Length is not (4 or 6 or 8)) return false;
        if (g[0] is < 'A' or > 'R' || g[1] is < 'A' or > 'R') return false;
        if (!char.IsDigit(g[2]) || !char.IsDigit(g[3])) return false;

        double lon = (g[0] - 'A') * 20 - 180;
        double lat = (g[1] - 'A') * 10 - 90;

        lon += (g[2] - '0') * 2;
        lat += g[3] - '0';

        double lonSize = 2;
        double latSize = 1;

        if (g.Length >= 6)
        {
            if (!char.IsLetter(g[4]) || !char.IsLetter(g[5])) return false;

            lonSize = 2.0 / 24;
            latSize = 1.0 / 24;

            lon += (g[4] - 'A') * lonSize;
            lat += (g[5] - 'A') * latSize;
        }

        if (g.Length == 8)
        {
            if (!char.IsDigit(g[6]) || !char.IsDigit(g[7])) return false;

            lonSize /= 10;
            latSize /= 10;

            lon += (g[6] - '0') * lonSize;
            lat += (g[7] - '0') * latSize;
        }

        latitude = lat + latSize / 2;
        longitude = lon + lonSize / 2;

        return latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180;
    }

    /// <summary>
    /// A position as a four-character locator, for labelling a report the
    /// station asked about by coordinates rather than by square.
    /// </summary>
    public static string FromPosition(double latitude, double longitude)
    {
        double lon = Math.Clamp(longitude, -180, 179.99) + 180;
        double lat = Math.Clamp(latitude, -90, 89.99) + 90;

        char[] field = [(char)('A' + (int)(lon / 20)), (char)('A' + (int)(lat / 10))];
        char[] square = [(char)('0' + (int)(lon % 20 / 2)), (char)('0' + (int)(lat % 10))];

        return new string([field[0], field[1], square[0], square[1]]);
    }
}
