using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The tests that run the real modulator, demodulator and ARQ engine over an
/// in-memory audio channel.
/// <para>
/// They depend on audio threads and timers keeping up, which they do not when
/// a dozen other tests are saturating a two-core CI runner. Marking this
/// collection exclusive costs a few seconds and removes a whole class of
/// "works alone, fails in CI" failures.
/// </para>
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EmbeddedModemCollection
{
    public const string Name = "Embedded modem";
}
