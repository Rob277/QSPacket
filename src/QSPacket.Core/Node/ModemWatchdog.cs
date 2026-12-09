namespace QSPacket.Core.Node;

/// <summary>
/// Counts what a supervised modem is doing: how often it has been brought back,
/// what it last said when it would not, and when to stop trying.
/// <para>
/// A modem that dies and returns once a day is a nuisance. One that dies every
/// minute is a fault, and a supervisor that retries it for ever hides that fault
/// behind a log line nobody reads. So the retries are bounded and the reason is
/// kept: when the limit is reached the operator is told in plain words, and the
/// rest of the node carries on without it.
/// </para>
/// </summary>
public sealed class ModemWatchdog
{
    private readonly object _gate = new();
    private readonly TimeSpan _firstDelay;
    private readonly TimeSpan _maximumDelay;

    /// <param name="maximumReconnects">Failed attempts in a row before giving up.</param>
    /// <param name="firstDelay">The first wait before a retry.</param>
    /// <param name="maximumDelay">The longest wait between retries.</param>
    /// <param name="device">How the device is named in a message.</param>
    public ModemWatchdog(
        int maximumReconnects = 10,
        TimeSpan? firstDelay = null,
        TimeSpan? maximumDelay = null,
        string device = "the modem")
    {
        MaximumReconnects = maximumReconnects >= 1
            ? maximumReconnects
            : throw new ArgumentOutOfRangeException(nameof(maximumReconnects));

        NextDelay = firstDelay ?? TimeSpan.FromSeconds(15);

        if (NextDelay <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(firstDelay));

        _firstDelay = NextDelay;

        _maximumDelay = maximumDelay ?? TimeSpan.FromMinutes(5);
        Device = device;
    }

    /// <summary>Failed attempts in a row allowed before the supervisor gives up.</summary>
    public int MaximumReconnects { get; }

    /// <summary>How the device is named in a message.</summary>
    public string Device { get; }

    /// <summary>How many times the device has come back.</summary>
    public int RestartCount { get; private set; }

    /// <summary>Failed attempts since the last recovery.</summary>
    public int FailedReconnects { get; private set; }

    /// <summary>The last failure the device or the link reported.</summary>
    public string? LastFailure { get; private set; }

    /// <summary>
    /// Why the supervisor stopped trying, in one sentence, or null while it is
    /// still trying.
    /// </summary>
    public string? GiveUpReason { get; private set; }

    /// <summary>True when the supervisor has stopped trying.</summary>
    public bool HasGivenUp
    {
        get { lock (_gate) return GiveUpReason is not null; }
    }

    /// <summary>How long to wait before the next attempt.</summary>
    public TimeSpan NextDelay { get; private set; }

    /// <summary>
    /// Records a failed attempt. Answers true when this was the last one, and
    /// fills in <see cref="GiveUpReason"/> so the caller can say why.
    /// </summary>
    public bool Failed(string reason)
    {
        lock (_gate)
        {
            if (GiveUpReason is not null) return true;

            FailedReconnects++;
            LastFailure = reason;

            if (FailedReconnects >= MaximumReconnects)
            {
                GiveUpReason =
                    $"{Device} could not be reached after {FailedReconnects} attempts: {reason}";

                return true;
            }

            double next = Math.Min(
                NextDelay.TotalSeconds * 2, _maximumDelay.TotalSeconds);

            NextDelay = TimeSpan.FromSeconds(next);
            return false;
        }
    }

    /// <summary>Records that the device is back: the count and the wait start again.</summary>
    public void Recovered()
    {
        lock (_gate)
        {
            if (GiveUpReason is not null) return;

            RestartCount++;
            FailedReconnects = 0;
            LastFailure = null;

            // The first delay is what the next loss should use, so a modem that
            // comes back does not start with the long wait it ended on.
            NextDelay = _firstDelay;
        }
    }
}
