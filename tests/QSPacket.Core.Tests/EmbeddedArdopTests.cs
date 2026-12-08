using System.Collections.Concurrent;
using System.Diagnostics;
using M0LTE.Radio.Audio;
using QSPacket.Core.Bbs;
using QSPacket.Core.Rms;
using Xunit;

namespace QSPacket.Core.Tests;

/// <summary>
/// The in-process modem, off air.
/// <para>
/// Two managed ARDOP TNCs are connected audio-to-audio through an in-memory
/// 12 kHz channel: what one transmits is what the other hears, with no radio,
/// soundcard or ardopcf. This is the closest thing to an on-air test that can
/// run unattended, and it exercises the real modulator, demodulator and ARQ
/// engine rather than a fake host protocol.
/// </para>
/// </summary>
/// <summary>
/// Audio and modem work is timing-sensitive and does not share a machine well,
/// so these run one at a time instead of competing with the rest of the suite.
/// </summary>
[Collection(EmbeddedModemCollection.Name)]
public class EmbeddedArdopTests : IAsyncLifetime
{
    private readonly string _dir = Path.Combine(
        Path.GetTempPath(), "qspacket-embedded-ardop-" + Guid.NewGuid().ToString("N"));

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_dir);
        return Task.CompletedTask;
    }

    public Task DisposeAsync()
    {
        try { Directory.Delete(_dir, recursive: true); }
        catch (IOException) { }
        return Task.CompletedTask;
    }

    [Fact]
    public async Task ModemStartsWithTheARdopHostProtocol()
    {
        await using LoopbackAudio a = new();
        await using LoopbackAudio b = new();
        LoopbackAudio.Connect(a, b);

        await using EmbeddedArdopModem modem = EmbeddedArdopModem.Start(
            a, a, new NullPtt(), "simulated modem");

        Assert.True(modem.CommandPort > 0);
        Assert.True(modem.DataPort > 0);

        await using var host = new ArdopTnc("127.0.0.1", modem.CommandPort, modem.DataPort);
        await host.OpenAsync();

        await host.SendCommandAsync("INITIALIZE");
        await host.SendCommandAsync("PROTOCOLMODE ARQ");
        await host.SendCommandAsync("MYCALL GB7TST-10");
        await host.SendCommandAsync("ARQBW 2000MAX");
        await host.SendCommandAsync("LISTEN TRUE");

        await Task.Delay(200);

        Assert.True(host.IsOpen);
    }

    [Fact]
    public async Task HostDataReachesTheModemEngine()
    {
        await using LoopbackAudio a = new();
        await using LoopbackAudio b = new();
        LoopbackAudio.Connect(a, b);

        await using EmbeddedArdopModem modem = EmbeddedArdopModem.Start(
            a, a, new NullPtt(), "engine probe");

        await using var host = new ArdopTnc("127.0.0.1", modem.CommandPort, modem.DataPort);
        await host.OpenAsync();
        await host.SendCommandAsync("INITIALIZE");
        await host.SendCommandAsync("MYCALL GB7TST-10");

        // The TNC may still be processing INITIALIZE when the first write
        // arrives, and a write it drops is not retried for us. Send again on
        // each pass until the engine has taken a payload, so a slow runner
        // costs time rather than producing a false failure.
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);

        while (modem.Tnc.Engine.OutboundCount < 4 && DateTime.UtcNow < deadline)
        {
            await host.WriteDataAsync(new byte[] { 1, 2, 3, 4 });
            await Task.Delay(200);
        }

        Assert.True(modem.Tnc.Engine.OutboundCount >= 4,
            $"the engine took {modem.Tnc.Engine.OutboundCount} bytes of host data");
    }

    [Fact]
    public async Task TwoModemsExchangeMailThroughSimulatedAudio()
    {
        await using LoopbackAudio a = new();
        await using LoopbackAudio b = new();
        LoopbackAudio.Connect(a, b);

        await using EmbeddedArdopModem modemA = EmbeddedArdopModem.Start(
            a, a, new NullPtt(), "station A");

        await using EmbeddedArdopModem modemB = EmbeddedArdopModem.Start(
            b, b, new NullPtt(), "station B");

        var storeA = new BbsStore(Path.Combine(_dir, "a.json"), "GB7TST-1");
        var storeB = new BbsStore(Path.Combine(_dir, "b.json"), "GB7TST-10");

        await storeA.StoreAsync(new BbsMessage
        {
            Type = Packet.Fbb.B2MessageType.Private,
            From = "M0ABC",
            To = ["GB7TST-10"],
            AtBbs = "GB7TST-10",
            Subject = "Audio path",
            Body = "through the modem",
        });

        var log = new List<string>();
        Action<string> record = message => { lock (log) log.Add(message); };

        var serviceA = new RmsService(storeA, "GB7TST-1", () => ["A"], record);
        var serviceB = new RmsService(storeB, "GB7TST-10", () => ["B"], record);

        await using var gatewayA = new ArdopGateway(
            serviceA, "GB7TST-1", "127.0.0.1", modemA.CommandPort, modemA.DataPort,
            2000, busyBlock: false, log: record, sessionIdle: TimeSpan.FromMinutes(1),
            connectTimeout: TimeSpan.FromMinutes(3));

        await using var gatewayB = new ArdopGateway(
            serviceB, "GB7TST-10", "127.0.0.1", modemB.CommandPort, modemB.DataPort,
            2000, busyBlock: false, log: record, sessionIdle: TimeSpan.FromMinutes(1),
            connectTimeout: TimeSpan.FromMinutes(3));

        modemA.Tnc.FrameTransmitted += frame => record($"A> {frame.Name} to {frame.Target}");
        modemA.Tnc.FrameDecoded += frame => record($"A< {frame.Name} ok={frame.Ok} from {frame.Caller}");
        modemB.Tnc.FrameTransmitted += frame => record($"B> {frame.Name} to {frame.Target}");
        modemB.Tnc.FrameDecoded += frame => record($"B< {frame.Name} ok={frame.Ok} from {frame.Caller}");

        await gatewayA.StartAsync();
        await gatewayB.StartAsync();

        var client = new ArdopClient(
            gatewayA, new BbsForwardingService(storeA, "GB7TST-1"), record);

        var poll = client.PollAsync("GB7TST-10")
            .WaitAsync(TimeSpan.FromSeconds(180));

        BbsForwardResult result = await poll;

        int queued = new BbsForwardingService(storeA, "GB7TST-1")
            .QueueLength("GB7TST-10", directStation: true);

        string details =
            $"Sent={result.Sent} Received={result.Received} Graceful={result.Graceful} " +
            $"Failure={result.Failure}; B holds {storeB.All.Count}; A queue {queued}; " +
            $"A wrote {a.SamplesWritten} read {a.SamplesRead} peak {a.PeakWritten:F2}; " +
            $"B wrote {b.SamplesWritten} read {b.SamplesRead} peak {b.PeakWritten:F2}; " +
            string.Join(" | ", log.TakeLast(40));

        Assert.True(result.Failure is null && result.Sent == 1, details);

        BbsMessage stored = Assert.Single(storeB.All);
        Assert.Equal("Audio path", stored.Subject);
        Assert.Equal("through the modem", stored.Body);
    }

    /// <summary>
    /// A 12 kHz audio path that carries samples between two modems. Reads block
    /// until audio arrives (or briefly, in silence, as a soundcard would), so
    /// each modem's receive loop runs the way it does against hardware.
    /// </summary>
    private sealed class LoopbackAudio : IAudioInput, IAudioOutput, IAsyncDisposable
    {
        private readonly BlockingCollection<float[]> _inbound =
            new(new ConcurrentQueue<float[]>(), 256);

        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private double _playUntilMs;

        private float[]? _current;
        private int _offset;

        public long SamplesWritten { get; private set; }
        public long SamplesRead { get; private set; }
        public float PeakWritten { get; private set; }

        public int SampleRate => EmbeddedArdopModem.SampleRate;

        public static void Connect(LoopbackAudio a, LoopbackAudio b)
        {
            a._peer = b;
            b._peer = a;
        }

        private LoopbackAudio? _peer;

        public int Read(Span<float> destination)
        {
            int written = 0;

            if (_current is null || _offset >= _current.Length)
            {
                _current = null;

                // Behave like a soundcard: hand over one block per block time.
                // Returning silence instantly would run the demodulator far
                // faster than real time and break the ARQ engine's timing.
                if (!_inbound.TryTake(out _current, 50))
                {
                    destination.Clear();
                    Thread.Sleep((int)Math.Ceiling(
                        destination.Length * 1000.0 / SampleRate));
                    return destination.Length;
                }

                _offset = 0;
            }

            while (written < destination.Length)
            {
                if (_current is null || _offset >= _current.Length)
                {
                    _current = null;
                    break;
                }

                int take = Math.Min(destination.Length - written, _current!.Length - _offset);
                _current.AsSpan(_offset, take).CopyTo(destination[written..]);
                _offset += take;
                written += take;
                SamplesRead += take;
            }

            return destination.Length;
        }

        /// <summary>
        /// Plays a burst in real time, as a soundcard would. Compressing a
        /// burst to zero time breaks the ARQ engine: its timers expect the
        /// other station to hear the transmission over its actual airtime.
        /// </summary>
        public void Write(ReadOnlySpan<float> samples)
        {
            if (_peer is null) return;

            _peer._inbound.TryAdd(samples.ToArray());

            SamplesWritten += samples.Length;

            foreach (float sample in samples)
                PeakWritten = Math.Max(PeakWritten, Math.Abs(sample));

            double durationMs = samples.Length * 1000.0 / SampleRate;
            double now = _clock.Elapsed.TotalMilliseconds;
            _playUntilMs = Math.Max(_playUntilMs, now) + durationMs;

            double wait = _playUntilMs - _clock.Elapsed.TotalMilliseconds;
            if (wait > 0) Thread.Sleep((int)Math.Ceiling(wait));
        }

        public void Drain()
        {
            double wait = _playUntilMs - _clock.Elapsed.TotalMilliseconds;
            if (wait > 0) Thread.Sleep((int)Math.Ceiling(wait));
        }

        public ValueTask DisposeAsync()
        {
            _inbound.CompleteAdding();
            _peer = null;
            return ValueTask.CompletedTask;
        }
    }
}
