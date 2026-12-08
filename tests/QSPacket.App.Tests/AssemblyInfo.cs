using Xunit;

namespace QSPacket.App.Tests;

/// <summary>
/// The tests that start a headless Avalonia session.
/// <para>
/// Avalonia's headless platform is global to the process, so one of these tests
/// must not run while anything else is running: its window ends up owned by a
/// dispatcher the other test is not on, which shows up as a cross-thread
/// ownership error only in a full run. Disabling parallelization on this
/// collection makes it exclusive; every other test in the assembly still runs
/// in parallel as before.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AvaloniaUiCollection
{
    public const string Name = "Avalonia UI";
}
