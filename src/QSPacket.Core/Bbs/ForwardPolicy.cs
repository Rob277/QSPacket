using System.Globalization;

namespace QSPacket.Core.Bbs;

/// <summary>
/// How one peer is scheduled and how hard the node tries before it stops.
/// <para>
/// Kept apart from the peer line in the config so the rules can be tested
/// without a file, and so the window can edit a draft before anything is
/// written.
/// </para>
/// </summary>
public sealed record ForwardPolicy(
    int IntervalMinutes = 0,
    int WindowStartHour = 0,
    int WindowEndHour = 0,
    int RetryLimit = ForwardPolicies.DefaultRetryLimit);

/// <summary>
/// The bounds and the words for a forwarding policy.
/// <para>
/// A window with the same start and end hour means all day, which is what a
/// sysop expects from two equal numbers. A window that crosses midnight is
/// allowed, because a nightly forward to a peer in another zone is the common
/// case.
/// </para>
/// </summary>
public static class ForwardPolicies
{
    public const int DefaultRetryLimit = 5;
    public const int MaxRetryLimit = 20;
    public const int MaxIntervalMinutes = 1440;

    public static ForwardPolicy Default => new();

    /// <summary>What is wrong with a policy, in the words the field shows.</summary>
    public static IReadOnlyList<string> Validate(
        string? interval, string? windowStart, string? windowEnd, string? retryLimit)
    {
        var problems = new List<string>();

        if (!TryParseInt(interval, out int minutes))
            problems.Add("Interval: use a whole number of minutes, 0 for off.");
        else if (minutes is < 0 or > MaxIntervalMinutes)
            problems.Add($"Interval: use 0 to {MaxIntervalMinutes} minutes.");

        bool startOk = TryParseInt(windowStart, out int start) && start is >= 0 and <= 23;
        bool endOk = TryParseInt(windowEnd, out int end) && end is >= 0 and <= 23;

        if (!startOk) problems.Add("Window start: use an hour from 0 to 23.");
        if (!endOk) problems.Add("Window end: use an hour from 0 to 23.");

        if (!TryParseInt(retryLimit, out int limit))
            problems.Add("Retry limit: use a whole number of tries.");
        else if (limit is < 1 or > MaxRetryLimit)
            problems.Add($"Retry limit: use 1 to {MaxRetryLimit} tries.");

        return problems;
    }

    /// <summary>Builds a policy from text that has already passed <see cref="Validate"/>.</summary>
    public static ForwardPolicy FromText(string? interval, string? windowStart, string? windowEnd, string? retryLimit)
    {
        _ = TryParseInt(interval, out int minutes);
        _ = TryParseInt(windowStart, out int start);
        _ = TryParseInt(windowEnd, out int end);
        _ = TryParseInt(retryLimit, out int limit);

        return new ForwardPolicy(
            Math.Clamp(minutes, 0, MaxIntervalMinutes),
            Math.Clamp(start, 0, 23),
            Math.Clamp(end, 0, 23),
            Math.Clamp(limit, 1, MaxRetryLimit));
    }

    /// <summary>
    /// True when a try is allowed at this hour. Both hours equal, or both zero,
    /// means no window.
    /// </summary>
    public static bool IsWindowOpen(int startHour, int endHour, TimeOnly now)
    {
        if (startHour == endHour) return true;
        if (startHour is < 0 or > 23 || endHour is < 0 or > 23) return true;

        int hour = now.Hour;

        return startHour < endHour
            ? hour >= startHour && hour < endHour
            : hour >= startHour || hour < endHour;
    }

    /// <summary>The window as one phrase, or a sentence saying there is none.</summary>
    public static string DescribeWindow(int startHour, int endHour)
    {
        if (startHour == endHour) return "any hour";
        if (startHour is < 0 or > 23 || endHour is < 0 or > 23) return "any hour";

        return string.Create(CultureInfo.InvariantCulture, $"{startHour:00}:00 to {endHour:00}:00")
            + (startHour > endHour ? " next day" : "");
    }

    private static bool TryParseInt(string? text, out int value) =>
        int.TryParse((text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);

}

/// <summary>
/// The wait after a failed try: 2, 4, 8, 16 and then 32 minutes, never more.
/// <para>
/// A cap is the point. An unbounded doubling turns a peer that was off for a
/// day into one that is not tried again for weeks, and the sysop sees a queue
/// that looks stuck for no reason they can see.
/// </para>
/// </summary>
public static class ForwardBackoff
{
    /// <summary>The wait before the next try, by number of failures so far.</summary>
    public static readonly int[] Minutes = [2, 4, 8, 16, 32];

    public const int MaxMinutes = 32;

    /// <summary>
    /// The wait after this many failures. One failure waits 2 minutes, the
    /// fifth and every one after it waits the cap.
    /// </summary>
    public static TimeSpan WaitFor(int failures)
    {
        if (failures <= 0) return TimeSpan.Zero;

        int index = Math.Min(failures, Minutes.Length) - 1;
        return TimeSpan.FromMinutes(Minutes[index]);
    }

    /// <summary>The wait in words, for the field or the peer block.</summary>
    public static string Describe(int failures) =>
        failures <= 0
            ? "no backoff"
            : string.Create(CultureInfo.InvariantCulture, $"{WaitFor(failures).TotalMinutes:0} min backoff after {failures} failure(s)");
}
