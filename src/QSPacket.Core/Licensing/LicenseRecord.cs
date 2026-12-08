namespace QSPacket.Core.Licensing;

using System.Text.Json.Serialization;

/// <summary>
/// One amateur licence record, reduced to what a packet node needs.
/// <para>
/// Deliberately narrow. The FCC's entity file contains full mailing addresses,
/// and there is no reason for a packet node to hold that. Storing only the
/// callsign, class, status and an optional first name keeps the node's data
/// minimal and its lookups fast, and avoids replicating personal data that the
/// node has no use for.
/// </para>
/// </summary>
public sealed class LicenseRecord
{
    /// <summary>The callsign, upper-case, without SSID.</summary>
    public required string Callsign { get; init; }

    /// <summary>The operator class.</summary>
    public LicenseClass Class { get; init; } = LicenseClass.Unknown;

    /// <summary>The licence's status.</summary>
    public LicenseStatus Status { get; init; } = LicenseStatus.Unknown;

    /// <summary>
    /// The licensee's first name, when the record is for an individual. Used to
    /// greet the operator ("Hello, Carl"). Never populated for club or
    /// organisation licences, where a first name would be meaningless.
    /// </summary>
    public string? FirstName { get; init; }

    /// <summary>
    /// The city from the licence address, for a coarse location in lookup
    /// replies.
    /// <para>
    /// <b>The street address is deliberately not stored.</b> City and state
    /// answer the question a packet operator actually has — is this station
    /// plausibly local? — without the node propagating a home address it has no
    /// use for. The FCC file contains the street; QSPacket does not read it.
    /// </para>
    /// </summary>
    public string? City { get; init; }

    /// <summary>
    /// The two-letter state or territory code from the licence address.
    /// </summary>
    public string? State { get; init; }

    /// <summary>
    /// True when the licence is held by a club, military recreation or RACES
    /// station rather than an individual.
    /// </summary>
    public bool IsClub { get; init; }

    /// <summary>
    /// The callsign of the trustee, for club stations. A club station's
    /// privileges are exercised under a control operator's licence, so the
    /// trustee's class is the one that matters.
    /// </summary>
    public string? TrusteeCallsign { get; init; }

    /// <summary>When the licence was granted.</summary>
    public DateOnly? GrantDate { get; init; }

    /// <summary>When the licence expires.</summary>
    public DateOnly? ExpiryDate { get; init; }

    /// <summary>
    /// True when the licence is active and unexpired. A record that is present
    /// but expired must not pass an access check.
    /// <para>
    /// Computed rather than stored, and never persisted: a saved
    /// <c>IsOperable: true</c> would still read true after the licence expired,
    /// which is exactly the wrong kind of staleness for a field that decides
    /// who may transmit.
    /// </para>
    /// </summary>
    [JsonIgnore]
    public bool IsOperable => IsOperableOn(DateOnly.FromDateTime(DateTime.UtcNow));

    /// <summary>
    /// Whether the licence would be operable on a given date.
    /// <para>
    /// The expiry comparison lives here so a test can ask about a date it
    /// names. A test that checks <see cref="IsOperable"/> at midnight on the
    /// expiry day itself is asserting against the wall clock, and only one held
    /// on the wrong side of the date line would fail.
    /// </para>
    /// </summary>
    public bool IsOperableOn(DateOnly today) =>
        Status.IsOperable() && (ExpiryDate is null || ExpiryDate >= today);

    /// <summary>
    /// The class to use for a privilege decision. For a club station this is
    /// the trustee's class when known, because the club has no class of its own.
    /// Computed, never persisted.
    /// </summary>
    [JsonIgnore]
    public LicenseClass EffectiveClass => Class;

    public override string ToString() =>
        $"{Callsign}: {Class.ToDisplayName()} ({Status.ToDisplayName()})" +
        (FirstName is not null ? $" — {FirstName}" : "") +
        (IsClub ? " [club]" : "");
}

/// <summary>
/// How a licence record was obtained. Recorded with every answer so a sysop can
/// tell a real lookup from a cache hit, and can see when data is getting stale.
/// </summary>
public enum LicenseLookupSource
{
    /// <summary>Not found anywhere.</summary>
    None = 0,

    /// <summary>From the local database built from FCC data.</summary>
    LocalDatabase,

    /// <summary>From the local cache of previously resolved callsigns.</summary>
    Cache,

    /// <summary>From an on-demand network lookup.</summary>
    NetworkLookup,

    /// <summary>Provided by the sysop as an explicit override.</summary>
    SysopOverride,
}

/// <summary>
/// The answer to a licence lookup. Always carries provenance, because "we don't
/// know" and "we know they're a Technician" are very different answers and the
/// node must never confuse them.
/// </summary>
public sealed class LicenseLookupResult
{
    /// <summary>The bare callsign that was looked up, upper-case.</summary>
    public required string Callsign { get; init; }

    /// <summary>The record, when one was found.</summary>
    public LicenseRecord? Record { get; init; }

    /// <summary>Where the answer came from.</summary>
    public LicenseLookupSource Source { get; init; } = LicenseLookupSource.None;

    /// <summary>
    /// When the underlying data was current. Lets the node report stale data
    /// rather than presenting it as authoritative.
    /// </summary>
    public DateTimeOffset? DataAsOf { get; init; }

    /// <summary>
    /// A human-readable explanation when no record was found, suitable for
    /// showing a sysop. Null on success.
    /// </summary>
    public string? FailureReason { get; init; }

    /// <summary>True when a record was found.</summary>
    public bool Found => Record is not null;

    /// <summary>
    /// The class to use for access decisions. An unknown or non-operable
    /// licence yields <see cref="LicenseClass.Unknown"/>, which fails every
    /// privilege check — the safe answer.
    /// </summary>
    public LicenseClass EffectiveClass =>
        Record is { } r && r.IsOperable ? r.EffectiveClass : LicenseClass.Unknown;

    public static LicenseLookupResult NotFound(string callsign, string reason) =>
        new() { Callsign = callsign, FailureReason = reason };

    public static LicenseLookupResult ForRecord(
        string callsign, LicenseRecord record, LicenseLookupSource source, DateTimeOffset? dataAsOf = null) =>
        new() { Callsign = callsign, Record = record, Source = source, DataAsOf = dataAsOf };

    public override string ToString() =>
        Found ? $"{Callsign} -> {Record} via {Source}" : $"{Callsign} -> not found ({FailureReason})";
}
