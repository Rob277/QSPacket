namespace QSPacket.Core.Node;

/// <summary>
/// Turns a finished forwarding run into day counters.
/// <para>
/// Kept here rather than inline in the scheduler so the arithmetic has a test:
/// a peer that took three messages is three good forwards, while a run that
/// failed is one failure however many messages it had queued.
/// </para>
/// </summary>
public static class StatisticsWiring
{
    public static void ForwardFinished(StatisticsStore? statistics, int sent, bool ok, DateTimeOffset now)
    {
        if (statistics is null) return;

        if (!ok)
        {
            statistics.RecordForward(ok: false, now);
            return;
        }

        for (int i = 0; i < sent; i++)
            statistics.RecordForward(ok: true, now);
    }
}
