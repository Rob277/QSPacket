namespace QSPacket.Core.Bbs;

/// <summary>
/// The expiry numbers a sysop has chosen: a default in days, and per-area
/// overrides.
/// <para>
/// Zero days means off, which is where a mailbox starts. Deleting mail is not a
/// setting a new sysop should meet by accident.
/// </para>
/// </summary>
public sealed class MailHousekeepingSettings
{
    public int Days { get; set; }

    /// <summary>Per-area overrides, keyed by area name, case-insensitively.</summary>
    public Dictionary<string, int> AreaDays { get; } = new(StringComparer.OrdinalIgnoreCase);

    public bool IsOff => Days <= 0;

    public int DaysFor(string area) => MailHousekeeping.DaysFor(area, Days, AreaDays);

    /// <summary>Sets or clears one area's number. Zero or less clears it.</summary>
    public void SetAreaDays(string area, int days)
    {
        string key = area.Trim().ToUpperInvariant();
        if (key.Length == 0) return;

        if (days <= 0) AreaDays.Remove(key);
        else AreaDays[key] = days;
    }

    public MailHousekeepingSettings Copy()
    {
        var copy = new MailHousekeepingSettings { Days = Days };
        foreach (var (area, days) in AreaDays) copy.AreaDays[area] = days;
        return copy;
    }
}
