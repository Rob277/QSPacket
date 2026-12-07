namespace QSPacket.Core.Licensing;

/// <summary>
/// Formats licence data for display to a station.
/// <para>
/// Two decisions are encoded here, both deliberate.
/// </para>
/// <para>
/// <b>Only coarse location is shown.</b> City and state answer the question a
/// packet operator actually has — "is this station plausibly local, or is it
/// three thousand miles away?" — without exposing a home address. The street
/// address is public record in the FCC data, but there is no reason for a
/// packet node to be the thing that propagates it, so it is never stored and
/// never shown.
/// </para>
/// <para>
/// <b>It is the licence address, not the operator's location.</b> The wording
/// below says so, because a station could be operating from anywhere. Reporting
/// a licence address as though it were the operator's current position would be
/// a lie the node has no business telling.
/// </para>
/// </summary>
public static class LicenseDisplay
{
    /// <summary>
    /// Formats a location as "City, ST", degrading gracefully when either part
    /// is missing.
    /// </summary>
    public static string FormatLocation(string? city, string? state)
    {
        string? normalisedCity = NormaliseCity(city);
        string? normalisedState = NormaliseState(state);

        if (normalisedCity is null && normalisedState is null) return "";
        if (normalisedCity is null) return normalisedState!;
        if (normalisedState is null) return normalisedCity;

        return $"{normalisedCity}, {normalisedState}";
    }

    /// <summary>
    /// A one-line summary of a station for a lookup reply, e.g.
    /// <c>W1AW — Amateur Extra, Newington, CT</c>.
    /// </summary>
    public static string FormatSummary(LicenseRecord record)
    {
        var parts = new List<string> { record.Class.ToDisplayName() };

        string location = FormatLocation(record.City, record.State);
        if (location.Length > 0) parts.Add(location);

        if (record.IsClub) parts.Add("club station");

        return $"{record.Callsign} — {string.Join(", ", parts)}";
    }

    /// <summary>
    /// A fuller reply for a user who asked for a lookup, with the caveat that
    /// this is licence data rather than the operator's current position.
    /// </summary>
    public static string FormatLookupReply(LicenseRecord record)
    {
        var lines = new List<string>
        {
            $"{record.Callsign}: {record.Class.ToDisplayName()} ({record.Status.ToDisplayName()})",
        };

        string location = FormatLocation(record.City, record.State);
        if (location.Length > 0)
            lines.Add($"Licence address: {location}");

        if (record.IsClub && record.TrusteeCallsign is { Length: > 0 } trustee)
            lines.Add($"Club station, trustee {trustee}");

        if (record.FirstName is { Length: > 0 } name)
            lines.Add($"Licensee: {name}");

        if (record.ExpiryDate is { } expiry)
            lines.Add($"Expires: {expiry:d MMMM yyyy}");

        if (location.Length > 0)
            lines.Add("(The address is from the licence record, not the operator's current location.)");

        return string.Join(Environment.NewLine, lines);
    }

    /// <summary>
    /// Normalises a city for display.
    /// <para>
    /// The FCC data is inconsistent: roughly half the cities are upper case
    /// ("BEACON") and half are already properly cased ("Oswego"). Some are
    /// deliberately mixed ("COEUR d'ALENE"), so blanket title-casing would
    /// damage them.
    /// </para>
    /// <para>
    /// The rule is therefore conservative: an all-upper value is title-cased,
    /// because it is almost certainly just shouting, and anything already mixed
    /// is left exactly as the licensee entered it.
    /// </para>
    /// </summary>
    public static string? NormaliseCity(string? city)
    {
        if (string.IsNullOrWhiteSpace(city)) return null;

        string trimmed = city.Trim();

        // Already mixed case: the licensee's own spelling wins.
        if (trimmed != trimmed.ToUpperInvariant()) return trimmed;

        return TitleCase(trimmed);
    }

    /// <summary>
    /// Normalises a two-letter state code to upper case.
    /// <para>
    /// The same inconsistency applies here: both <c>NY</c> and <c>Ny</c> appear
    /// in the live data, across 135 distinct raw spellings of about 59 real
    /// values.
    /// </para>
    /// </summary>
    public static string? NormaliseState(string? state)
    {
        if (string.IsNullOrWhiteSpace(state)) return null;

        return state.Trim().ToUpperInvariant();
    }

    /// <summary>
    /// Title-cases a value, capitalising after spaces, hyphens and apostrophes.
    /// <para>
    /// Deliberately simple and predictable. It handles the shapes that actually
    /// occur — "BATESBURG-LEESVILLE" becomes "Batesburg-Leesville" and
    /// "COEUR D'ALENE" becomes "Coeur D'Alene" — without attempting the
    /// guesswork of rules like "Mc" handling, which would be wrong as often as
    /// it was right.
    /// </para>
    /// </summary>
    private static string TitleCase(string value)
    {
        var chars = value.ToLowerInvariant().ToCharArray();
        bool atWordStart = true;

        for (int i = 0; i < chars.Length; i++)
        {
            char c = chars[i];

            if (char.IsWhiteSpace(c) || c is '-' or '\'' or '.')
            {
                atWordStart = true;
            }
            else if (atWordStart)
            {
                chars[i] = char.ToUpperInvariant(c);
                atWordStart = false;
            }
        }

        return new string(chars);
    }
}
