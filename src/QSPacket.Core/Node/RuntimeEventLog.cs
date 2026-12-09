using QSPacket.Core.Config;

namespace QSPacket.Core.Node;

/// <summary>
/// One thing the node did or hit while it ran: a port faulted, a forwarding run
/// finished, a service stopped or started.
/// <para>
/// This is not a configuration warning. A config warning says the file has a
/// problem before anything starts; a runtime event says what happened since.
/// They are kept apart because they answer different questions, and because a
/// fault that scrolls off the console is a fault nobody finds.
/// </para>
/// </summary>
public sealed record RuntimeEvent(
    DateTimeOffset At,
    DiagnosticSeverity Severity,
    string Category,
    string Message)
{
    /// <summary>The time as the console shows it.</summary>
    public string Time => At.LocalDateTime.ToString("HH:mm:ss");

    /// <summary>The severity as a word, for a brush and for a filter.</summary>
    public string SeverityText => Severity switch
    {
        DiagnosticSeverity.Error => "ERROR",
        DiagnosticSeverity.Warning => "WARNING",
        _ => "INFO",
    };
}

/// <summary>
/// The newest runtime events, kept in memory and bounded. A node that runs for a
/// month must not grow without limit, and the newest events are the ones worth
/// keeping: what failed an hour ago matters more than what worked on Tuesday.
/// </summary>
public sealed class RuntimeEventLog
{
    private readonly LinkedList<RuntimeEvent> _events = new();
    private readonly object _gate = new();

    public RuntimeEventLog(int capacity = 200) =>
        Capacity = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity));

    public int Capacity { get; }

    public int Count
    {
        get { lock (_gate) return _events.Count; }
    }

    /// <summary>Newest first, as a copy the caller may hold.</summary>
    public IReadOnlyList<RuntimeEvent> Snapshot()
    {
        lock (_gate) return [.. _events];
    }

    public void Add(RuntimeEvent entry)
    {
        ArgumentNullException.ThrowIfNull(entry);

        lock (_gate)
        {
            _events.AddFirst(entry);

            while (_events.Count > Capacity)
                _events.RemoveLast();
        }

        Added?.Invoke(this, entry);
    }

    public void Clear()
    {
        lock (_gate) _events.Clear();
    }

    /// <summary>Raised after the event is stored, so a handler may read it back.</summary>
    public event EventHandler<RuntimeEvent>? Added;
}
