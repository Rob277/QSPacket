namespace QSPacket.Core.Licensing;

/// <summary>
/// An amateur radio licence class, ordered from least to most privileged.
/// <para>
/// The ordering is meaningful: privilege checks compare with <c>&gt;=</c>, so
/// the sequence below is the contract. Inserting a class in the wrong place
/// would silently change who can use HF.
/// </para>
/// </summary>
public enum LicenseClass
{
    /// <summary>
    /// No licence record found, or the class could not be determined. Treated
    /// as the least privileged value, never as "probably fine".
    /// </summary>
    Unknown = 0,

    /// <summary>Novice. Legacy class, no longer issued.</summary>
    Novice = 1,

    /// <summary>Technician. Full VHF/UHF; restricted HF (10 m data/CW only).</summary>
    Technician = 2,

    /// <summary>
    /// Technician Plus. Legacy class from the code-test era, no longer issued.
    /// Carries the same privileges as Technician for our purposes.
    /// </summary>
    TechnicianPlus = 3,

    /// <summary>General. Full HF privileges.</summary>
    General = 4,

    /// <summary>Advanced. Full HF privileges.</summary>
    Advanced = 5,

    /// <summary>Amateur Extra. Full privileges.</summary>
    Extra = 6,
}

public static class LicenseClassExtensions
{
    /// <summary>
    /// The class at or above which a licensee may operate on HF. Under 47 CFR
    /// 97.301, General and above hold full HF privileges.
    /// </summary>
    public const LicenseClass HfThreshold = LicenseClass.General;

    /// <summary>True when this class may operate on HF without a sysop override.</summary>
    public static bool CanOperateHf(this LicenseClass value) => value >= HfThreshold;

    /// <summary>
    /// The class at or above which a licensee may operate on VHF/UHF.
    /// </summary>
    public const LicenseClass VhfThreshold = LicenseClass.Technician;

    /// <summary>True when this class may operate on VHF/UHF.</summary>
    public static bool CanOperateVhfUhf(this LicenseClass value) => value >= VhfThreshold;

    /// <summary>A short label for display in the node's tables.</summary>
    public static string ToDisplayName(this LicenseClass value) => value switch
    {
        LicenseClass.Extra => "Amateur Extra",
        LicenseClass.Advanced => "Advanced",
        LicenseClass.General => "General",
        LicenseClass.TechnicianPlus => "Technician Plus",
        LicenseClass.Technician => "Technician",
        LicenseClass.Novice => "Novice",
        _ => "Unknown",
    };

    /// <summary>
    /// A compact label, matching how the FCC abbreviates classes.
    /// </summary>
    public static string ToShortName(this LicenseClass value) => value switch
    {
        LicenseClass.Extra => "E",
        LicenseClass.Advanced => "A",
        LicenseClass.General => "G",
        LicenseClass.TechnicianPlus => "P",
        LicenseClass.Technician => "T",
        LicenseClass.Novice => "N",
        _ => "?",
    };

    /// <summary>
    /// Maps the FCC's single-character operator class code from the ULS
    /// amateur file. Verified against the published code definitions and the
    /// live data distribution.
    /// </summary>
    public static LicenseClass FromFccCode(char code) => char.ToUpperInvariant(code) switch
    {
        'E' => LicenseClass.Extra,
        'A' => LicenseClass.Advanced,
        'G' => LicenseClass.General,
        'P' => LicenseClass.TechnicianPlus,
        'T' => LicenseClass.Technician,
        'N' => LicenseClass.Novice,
        _ => LicenseClass.Unknown,
    };
}

/// <summary>
/// The status of a licence in the FCC database.
/// </summary>
public enum LicenseStatus
{
    /// <summary>Not stated, or the record could not be read.</summary>
    Unknown = 0,

    /// <summary>A — Active. The licensee may operate.</summary>
    Active,

    /// <summary>E — Expired.</summary>
    Expired,

    /// <summary>C — Cancelled, at the licensee's request.</summary>
    Cancelled,

    /// <summary>T — Terminated by the Commission.</summary>
    Terminated,
}

public static class LicenseStatusExtensions
{
    /// <summary>
    /// Maps the FCC's single-character licence status code. Verified against
    /// the published code definitions and the live data distribution.
    /// </summary>
    public static LicenseStatus FromFccCode(char code) => char.ToUpperInvariant(code) switch
    {
        'A' => LicenseStatus.Active,
        'E' => LicenseStatus.Expired,
        'C' => LicenseStatus.Cancelled,
        'T' => LicenseStatus.Terminated,
        _ => LicenseStatus.Unknown,
    };

    /// <summary>
    /// True when the licence authorises operation. Only Active does; a
    /// cancelled or expired licence must never pass an access check.
    /// </summary>
    public static bool IsOperable(this LicenseStatus value) => value == LicenseStatus.Active;

    public static string ToDisplayName(this LicenseStatus value) => value switch
    {
        LicenseStatus.Active => "Active",
        LicenseStatus.Expired => "Expired",
        LicenseStatus.Cancelled => "Cancelled",
        LicenseStatus.Terminated => "Terminated",
        _ => "Unknown",
    };
}
