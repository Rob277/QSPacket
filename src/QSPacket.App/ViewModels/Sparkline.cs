namespace QSPacket.App.ViewModels;

/// <summary>
/// One port's traffic over the last minute, as a line of block marks.
/// <para>
/// The buckets are one second each, and two seconds share one mark: thirty marks
/// fit on a port card where sixty would not, and a two second step is still fine
/// enough to show bursty traffic. A port with no traffic is a flat line of the
/// lowest mark rather than an empty box, so the row does not jump, and a port
/// that goes down fades to a flat line as the old frames age out.
/// </para>
/// <para>
/// The mark heights are scaled to the busiest mark in the same minute, because
/// the question is the shape of the traffic, not its absolute size; the card
/// already shows the totals.
/// </para>
/// </summary>
public sealed class PortSparkline
{
    /// <summary>One-second buckets kept: one minute.</summary>
    public const int Buckets = 60;

    /// <summary>Marks drawn: two seconds each.</summary>
    public const int Marks = 30;

    /// <summary>Lowest to highest. The lowest is the flat line.</summary>
    private static readonly char[] Glyphs = ['▁', '▂', '▃', '▄', '▅', '▆', '▇', '█'];

    private readonly long[] _in = new long[Buckets];
    private readonly long[] _out = new long[Buckets];

    private DateTime _newest;
    private long _lastIn;
    private long _lastOut;

    /// <summary>True once a first sample has been taken.</summary>
    public bool HasSample => _newest != default;

    /// <summary>
    /// Adds the frames since the last sample to the newest bucket, after moving
    /// the window on for the seconds that passed. Counters that go backwards,
    /// as they do when a port is restarted, count as no traffic rather than a
    /// negative burst.
    /// </summary>
    public void Sample(DateTime now, long framesIn, long framesOut)
    {
        long inDelta = Math.Max(0, framesIn - _lastIn);
        long outDelta = Math.Max(0, framesOut - _lastOut);

        _lastIn = framesIn;
        _lastOut = framesOut;

        DateTime second = new(now.Year, now.Month, now.Day, now.Hour, now.Minute, now.Second);

        if (_newest == default)
        {
            _newest = second;
            return;
        }

        int shift = (int)Math.Min(Buckets, Math.Max(0, (second - _newest).TotalSeconds));

        if (shift > 0)
        {
            Shift(shift);
            _newest = second;
        }

        _in[^1] += inDelta;
        _out[^1] += outDelta;
    }

    /// <summary>The line: <see cref="Marks"/> glyphs, oldest first. Empty before a sample.</summary>
    public string Render()
    {
        if (!HasSample) return "";

        var totals = new long[Marks];
        long peak = 0;

        for (int mark = 0; mark < Marks; mark++)
        {
            totals[mark] = _in[mark * 2] + _in[mark * 2 + 1] + _out[mark * 2] + _out[mark * 2 + 1];
            peak = Math.Max(peak, totals[mark]);
        }

        var text = new char[Marks];

        for (int mark = 0; mark < Marks; mark++)
        {
            text[mark] = peak == 0
                ? Glyphs[0]
                : Glyphs[(int)Math.Round(totals[mark] * (Glyphs.Length - 1) / (double)peak)];
        }

        return new string(text);
    }

    /// <summary>The marks as counts, for a test that checks the window roll.</summary>
    public IReadOnlyList<long> Totals()
    {
        var totals = new long[Marks];

        for (int mark = 0; mark < Marks; mark++)
            totals[mark] = _in[mark * 2] + _in[mark * 2 + 1] + _out[mark * 2] + _out[mark * 2 + 1];

        return totals;
    }

    /// <summary>Drops the oldest <paramref name="count"/> buckets and blanks the rest.</summary>
    private void Shift(int count)
    {
        if (count >= Buckets)
        {
            Array.Clear(_in);
            Array.Clear(_out);
            return;
        }

        Array.Copy(_in, count, _in, 0, Buckets - count);
        Array.Clear(_in, Buckets - count, count);

        Array.Copy(_out, count, _out, 0, Buckets - count);
        Array.Clear(_out, Buckets - count, count);
    }
}
