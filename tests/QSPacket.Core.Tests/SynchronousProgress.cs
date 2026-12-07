namespace QSPacket.Core.Tests;

/// <summary>
/// An <see cref="IProgress{T}"/> that invokes its callback on the calling
/// thread.
/// <para>
/// <see cref="Progress{T}"/> posts callbacks asynchronously to whatever
/// synchronisation context is current, so a test that asserts on a collected
/// list immediately after an await can find it still empty. That is a race, and
/// it showed up as an intermittent failure that passed four runs in five.
/// </para>
/// <para>
/// This collector removes the race, so the test asserts on what it actually
/// means rather than on how the runtime happens to schedule.
/// </para>
/// </summary>
public sealed class SynchronousProgress<T> : IProgress<T>
{
    private readonly List<T> _items = [];

    public IReadOnlyList<T> Items => _items;

    public void Report(T value) => _items.Add(value);
}
