using QSPacket.Core.Config;

namespace QSPacket.Core.Licensing;

/// <summary>
/// Decides whether a station may use a port.
/// <para>
/// This is the enforcement point for HF privilege gating. It lives in the core,
/// never in the UI and never in the LLM assistant: the assistant may translate
/// a request into a connection attempt, but it cannot influence the answer
/// here, and it has no path to grant privilege.
/// </para>
/// <para>
/// Two principles run through every decision:
/// </para>
/// <list type="number">
/// <item>
/// <b>Absence of data is not permission.</b> An unresolvable callsign fails
/// every privilege check.
/// </item>
/// <item>
/// <b>The sysop's explicit choice wins.</b> A per-port allow or deny list, and
/// the restricted-class override, are the sysop's call to make.
/// </item>
/// </list>
/// </summary>
public sealed class AccessPolicy
{
    private readonly LicenseDatabase _database;

    public AccessPolicy(LicenseDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    /// <summary>
    /// Decides whether a callsign may use a port.
    /// </summary>
    public async Task<AccessDecision> CheckAsync(
        string callsign, PortConfig port, CancellationToken cancellationToken = default)
    {
        string bare = LicenseDatabase.Bare(callsign);

        if (bare.Length == 0)
            return AccessDecision.Deny("No callsign was supplied.", AccessDenialReason.NoCallsign);

        // ------------------------------------------------ sysop deny list first
        // Deny beats everything, including the allow list and any class check.
        // A sysop who has banned a callsign means it, whatever their licence.
        if (port.DenyCallsigns.Any(d => Matches(d, bare)))
        {
            return AccessDecision.Deny(
                $"{bare} is on this port's deny list.",
                AccessDenialReason.OnDenyList);
        }

        // ------------------------------------------------------- non-RF ports
        // INTERNAL, TELNET and similar carry no RF, so no licence is required.
        if (port.Band == PortBand.NonRadio)
            return AccessDecision.Allow($"{bare}: {port.Id} is not an RF port.");

        // ------------------------------------------------- sysop allow list
        // An explicit allow bypasses the class check, because the sysop has
        // taken responsibility for this specific callsign.
        if (port.AllowCallsigns.Any(a => Matches(a, bare)))
        {
            return AccessDecision.Allow(
                $"{bare} is on this port's allow list.", LicenseClass.Unknown, privileged: true);
        }

        // ----------------------------------------------- licence class check
        var lookup = await _database.LookupWithTrusteeAsync(bare, cancellationToken);
        var licenseClass = lookup.EffectiveClass;

        if (port.Band == PortBand.VhfUhf)
        {
            if (licenseClass.CanOperateVhfUhf())
            {
                return AccessDecision.Allow(
                    $"{bare}: {licenseClass.ToDisplayName()} permits VHF/UHF operation.",
                    licenseClass);
            }

            return AccessDecision.Deny(
                ExplainRefusal(bare, lookup, licenseClass, "VHF/UHF operation requires Technician class or higher"),
                AccessDenialReason.InsufficientClass,
                licenseClass);
        }

        // HF, and an unstated band is treated as HF, which is the safe default.
        //
        // The sysop can exempt a port. This exists for 10 m, where a Technician
        // may operate FM above 28.5 MHz and CW/data in the 28.0-28.5 MHz
        // segment. Only the sysop knows the actual frequency and mode, so the
        // decision is theirs to make and is recorded as such.
        if (port.AllowRestrictedClasses)
        {
            if (licenseClass.CanOperateVhfUhf())
            {
                return AccessDecision.Allow(
                    $"{bare}: {licenseClass.ToDisplayName()} permitted on {port.Id}, which the sysop has " +
                    "marked as available to restricted classes.",
                    licenseClass,
                    privileged: true);
            }

            return AccessDecision.Deny(
                ExplainRefusal(bare, lookup, licenseClass, "this port requires Technician class or higher"),
                AccessDenialReason.InsufficientClass,
                licenseClass);
        }

        if (licenseClass.CanOperateHf())
        {
            return AccessDecision.Allow(
                $"{bare}: {licenseClass.ToDisplayName()} permits HF operation.",
                licenseClass);
        }

        return AccessDecision.Deny(
            ExplainRefusal(bare, lookup, licenseClass, "HF operation requires General class or higher"),
            AccessDenialReason.InsufficientClass,
            licenseClass);
    }

    /// <summary>
    /// Builds a refusal message that distinguishes the cases a sysop needs to
    /// tell apart.
    /// <para>
    /// "No licence record found" and "the licence is cancelled" are very
    /// different problems — the first may be a typo or a missing database, the
    /// second is a real regulatory fact — and reporting one as the other sends
    /// a sysop looking in the wrong place.
    /// </para>
    /// </summary>
    private static string ExplainRefusal(
        string bare, LicenseLookupResult lookup, LicenseClass licenseClass, string requirement)
    {
        // Nothing on file at all.
        if (!lookup.Found)
        {
            return $"No licence record found for {bare}. {Capitalise(requirement)}, and an " +
                   "unverified callsign cannot be granted access.";
        }

        var record = lookup.Record!;

        // On file, but the licence does not authorise operation.
        if (!record.IsOperable)
        {
            string status = record.Status.ToDisplayName();
            string detail = record.ExpiryDate is { } expiry && record.Status == LicenseStatus.Active
                ? $"expired on {expiry:d MMMM yyyy}"
                : $"is {status.ToLowerInvariant()}";

            return $"The licence for {bare} {detail}, so it does not authorise operation. " +
                   "A valid licence is required for this port.";
        }

        // On file and valid, but the class is too low.
        return $"{bare} holds a {licenseClass.ToDisplayName()} licence, which does not permit " +
               $"operation on this port. {Capitalise(requirement)}.";
    }

    private static string Capitalise(string value) =>
        value.Length == 0 ? value : char.ToUpperInvariant(value[0]) + value[1..];

    /// <summary>
    /// Decides access without touching the database, using only a known class.
    /// Useful for a caller that already resolved the licence.
    /// </summary>
    public AccessDecision CheckWithKnownClass(string callsign, PortConfig port, LicenseClass licenseClass)
    {
        string bare = LicenseDatabase.Bare(callsign);

        if (bare.Length == 0)
            return AccessDecision.Deny("No callsign was supplied.", AccessDenialReason.NoCallsign);

        if (port.DenyCallsigns.Any(d => Matches(d, bare)))
            return AccessDecision.Deny($"{bare} is on this port's deny list.", AccessDenialReason.OnDenyList);

        if (port.Band == PortBand.NonRadio)
            return AccessDecision.Allow($"{bare}: {port.Id} is not an RF port.");

        if (port.AllowCallsigns.Any(a => Matches(a, bare)))
            return AccessDecision.Allow($"{bare} is on this port's allow list.", licenseClass, privileged: true);

        if (port.Band == PortBand.VhfUhf)
        {
            return licenseClass.CanOperateVhfUhf()
                ? AccessDecision.Allow($"{bare}: {licenseClass.ToDisplayName()} permits VHF/UHF.", licenseClass)
                : AccessDecision.Deny(
                    $"{bare} holds a {licenseClass.ToDisplayName()} licence, which does not permit VHF/UHF.",
                    AccessDenialReason.InsufficientClass, licenseClass);
        }

        if (port.AllowRestrictedClasses)
        {
            return licenseClass.CanOperateVhfUhf()
                ? AccessDecision.Allow(
                    $"{bare} permitted on {port.Id} by the sysop's restricted-class override.",
                    licenseClass, privileged: true)
                : AccessDecision.Deny(
                    $"{bare} holds a {licenseClass.ToDisplayName()} licence, below the Technician " +
                    "class this port requires.",
                    AccessDenialReason.InsufficientClass, licenseClass);
        }

        return licenseClass.CanOperateHf()
            ? AccessDecision.Allow($"{bare}: {licenseClass.ToDisplayName()} permits HF.", licenseClass)
            : AccessDecision.Deny(
                $"{bare} holds a {licenseClass.ToDisplayName()} licence, which does not permit HF. " +
                "General class or higher is required.",
                AccessDenialReason.InsufficientClass, licenseClass);
    }

    /// <summary>
    /// Matches a configured callsign against a connecting one. Comparison is on
    /// the bare callsign, so a list entry of W1ABC also covers W1ABC-7.
    /// </summary>
    private static bool Matches(string configured, string bare) =>
        string.Equals(LicenseDatabase.Bare(configured), bare, StringComparison.OrdinalIgnoreCase);
}

/// <summary>The outcome of an access check.</summary>
public sealed class AccessDecision
{
    /// <summary>True when the station may use the port.</summary>
    public required bool IsAllowed { get; init; }

    /// <summary>
    /// The explanation, phrased for a sysop. Shown to the connecting station
    /// only in summary form, since it may reveal policy detail.
    /// </summary>
    public required string Reason { get; init; }

    /// <summary>Why access was denied, when it was.</summary>
    public AccessDenialReason DenialReason { get; init; } = AccessDenialReason.None;

    /// <summary>
    /// The licence class the decision was based on. Unknown when the decision
    /// did not depend on one, or when no record was found.
    /// </summary>
    public LicenseClass LicenseClass { get; init; } = LicenseClass.Unknown;

    /// <summary>
    /// True when the decision came from an explicit sysop list or override
    /// rather than from the licence class alone.
    /// </summary>
    public bool IsPrivileged { get; init; }

    public static AccessDecision Allow(
        string reason, LicenseClass licenseClass = LicenseClass.Unknown, bool privileged = false) =>
        new()
        {
            IsAllowed = true,
            Reason = reason,
            LicenseClass = licenseClass,
            IsPrivileged = privileged,
        };

    public static AccessDecision Deny(
        string reason,
        AccessDenialReason denialReason,
        LicenseClass licenseClass = LicenseClass.Unknown) =>
        new()
        {
            IsAllowed = false,
            Reason = reason,
            DenialReason = denialReason,
            LicenseClass = licenseClass,
        };

    public override string ToString() =>
        IsAllowed ? $"ALLOW — {Reason}" : $"DENY ({DenialReason}) — {Reason}";
}

/// <summary>Why a connection was refused.</summary>
public enum AccessDenialReason
{
    /// <summary>Not denied.</summary>
    None = 0,

    /// <summary>No callsign was supplied at all.</summary>
    NoCallsign,

    /// <summary>The callsign is on the port's deny list.</summary>
    OnDenyList,

    /// <summary>
    /// The licensee's class is below what the port requires, or no record was
    /// found and the port requires a verified licence.
    /// </summary>
    InsufficientClass,
}
