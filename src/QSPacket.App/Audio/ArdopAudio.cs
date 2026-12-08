using System.Collections.Concurrent;
using System.IO.Ports;
using M0LTE.Radio.Audio;
using NAudio.Wave;

namespace QSPacket.App.Audio;

/// <summary>
/// The radio side of the internal ARDOP modem: a 12 kHz mono soundcard pair
/// and, if the interface needs it, a serial keying line.
/// <para>
/// The modem itself lives in Core and knows nothing about devices; this is the
/// only place that does. NAudio reaches Windows waveIn/waveOut, so the internal
/// modem runs where those exist; the external-modem path stays portable.
/// </para>
/// </summary>
internal static class ArdopAudio
{
    public const int SampleRate = 12_000;

    public static bool Supported => OperatingSystem.IsWindows();

    public static IAudioInput OpenInput(string device) =>
        new WaveInAudioInput(ResolveInput(device), SampleRate);

    public static IAudioOutput OpenOutput(string device) =>
        new WaveOutAudioOutput(ResolveOutput(device), SampleRate);

    /// <summary>
    /// VOX is the absence of keying: the transmitter follows the audio. RTS and
    /// DTR are the two lines common interfaces use.
    /// </summary>
    public static IPttControl OpenPtt(string method, string port)
    {
        string line = method.Trim().ToUpperInvariant();

        return line switch
        {
            "RTS" => new SerialPtt(RequirePort(port), rts: true),
            "DTR" => new SerialPtt(RequirePort(port), rts: false),
            _ => new NullPtt(),
        };
    }

    public static string DescribeInputs()
    {
        if (!Supported) return "soundcard capture is only available on Windows";

        var names = new List<string>();

        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
            names.Add($"{i}: {WaveInEvent.GetCapabilities(i).ProductName}");

        return names.Count == 0 ? "no capture devices" : string.Join(", ", names);
    }

    /// <summary>
    /// Playback is the WinMM device number: 0 is the system default, and the
    /// numbers match the ones Windows shows for the same devices.
    /// </summary>
    public static string DescribeOutputs() =>
        "playback takes a device number (0 is the system default)";

    private static string RequirePort(string port)
    {
        string trimmed = port.Trim();

        if (trimmed.Length == 0)
            throw new ArgumentException(
                "A serial PTT line needs a port. Set ARDOPPTTPORT to the interface's serial port, " +
                "or use VOX.");

        return trimmed;
    }

    private static int ResolveInput(string device)
    {
        string spec = device.Trim();

        if (spec.Length == 0) return 0;

        if (int.TryParse(spec, out int index) && index >= 0 && index < WaveInEvent.DeviceCount)
            return index;

        for (int i = 0; i < WaveInEvent.DeviceCount; i++)
        {
            if (WaveInEvent.GetCapabilities(i).ProductName
                .Contains(spec, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        throw new ArgumentException(
            $"No capture device matches '{spec}'. Available: {DescribeInputs()}.");
    }

    private static int ResolveOutput(string device)
    {
        string spec = device.Trim();

        if (spec.Length == 0) return 0;

        if (int.TryParse(spec, out int index) && index >= 0) return index;

        throw new ArgumentException(
            $"ARDOPPLAYBACK must be a device number, not '{spec}'. {DescribeOutputs()}.");
    }

    /// <summary>Capture in the modem's 12 kHz float blocks, blocking on read.</summary>
    private sealed class WaveInAudioInput : IAudioInput, IDisposable
    {
        private readonly WaveInEvent _device;
        private readonly BlockingCollection<float[]> _audio = new(64);

        private float[]? _block;
        private int _offset;

        public WaveInAudioInput(int deviceNumber, int sampleRate)
        {
            SampleRate = sampleRate;

            _device = new WaveInEvent
            {
                DeviceNumber = deviceNumber,
                WaveFormat = new WaveFormat(sampleRate, 16, 1),
                BufferMilliseconds = 100,
                NumberOfBuffers = 4,
            };

            _device.DataAvailable += OnDataAvailable;
            _device.StartRecording();
        }

        public int SampleRate { get; }

        public int Read(Span<float> destination)
        {
            int written = 0;

            while (written < destination.Length)
            {
                if (_block is null || _offset >= _block.Length)
                {
                    if (!_audio.TryTake(out _block, 500))
                    {
                        // A soundcard that has gone quiet still hands over
                        // silence; the demodulator expects a steady stream.
                        destination[written..].Clear();
                        return destination.Length;
                    }

                    _offset = 0;
                }

                int take = Math.Min(destination.Length - written, _block!.Length - _offset);
                _block.AsSpan(_offset, take).CopyTo(destination[written..]);
                _offset += take;
                written += take;
            }

            return destination.Length;
        }

        private void OnDataAvailable(object? sender, WaveInEventArgs e)
        {
            var block = new float[e.BytesRecorded / 2];

            for (int i = 0; i < block.Length; i++)
            {
                short sample = (short)(e.Buffer[i * 2] | (e.Buffer[i * 2 + 1] << 8));
                block[i] = sample / 32768f;
            }

            _audio.TryAdd(block);
        }

        public void Dispose()
        {
            _device.DataAvailable -= OnDataAvailable;

            try { _device.StopRecording(); }
            catch (Exception) { /* already closing */ }

            _device.Dispose();
            _audio.CompleteAdding();
        }
    }

    /// <summary>Playback of the modem's bursts, with a drain that waits for airtime.</summary>
    private sealed class WaveOutAudioOutput : IAudioOutput, IDisposable
    {
        private readonly WaveOutEvent _device;
        private readonly BlockingCollection<float[]> _audio = new(64);
        private readonly BlockingWaveProvider _provider;

        public WaveOutAudioOutput(int deviceNumber, int sampleRate)
        {
            SampleRate = sampleRate;

            _provider = new BlockingWaveProvider(_audio, sampleRate);
            _device = new WaveOutEvent
            {
                DeviceNumber = deviceNumber,
                DesiredLatency = 200,
            };

            _device.Init(_provider);
            _device.Play();
        }

        public int SampleRate { get; }

        public void Write(ReadOnlySpan<float> samples)
        {
            if (samples.Length == 0) return;

            _audio.Add(samples.ToArray());
        }

        public void Drain()
        {
            while (_audio.Count > 0) Thread.Sleep(5);

            // The queue is empty before the card is: one device latency of
            // audio is still in flight, and PTT must stay up for it.
            Thread.Sleep(_device.DesiredLatency + 20);
        }

        public void Dispose()
        {
            try { _device.Stop(); }
            catch (Exception) { /* already closing */ }

            _device.Dispose();
            _audio.CompleteAdding();
        }
    }

    /// <summary>Pulls queued bursts into waveOut, padding silence when idle.</summary>
    private sealed class BlockingWaveProvider : IWaveProvider
    {
        private readonly BlockingCollection<float[]> _audio;

        private float[]? _block;
        private int _offset;

        public BlockingWaveProvider(BlockingCollection<float[]> audio, int sampleRate)
        {
            _audio = audio;
            WaveFormat = new WaveFormat(sampleRate, 16, 1);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            int written = 0;

            while (written + 1 < count)
            {
                if (_block is null || _offset >= _block.Length)
                {
                    if (!_audio.TryTake(out _block))
                    {
                        buffer.AsSpan(offset + written, count - written).Clear();
                        return count;
                    }

                    _offset = 0;
                }

                short sample = (short)Math.Clamp(
                    (int)MathF.Round(_block[_offset] * 32767f), short.MinValue, short.MaxValue);

                buffer[offset + written] = (byte)sample;
                buffer[offset + written + 1] = (byte)(sample >> 8);

                _offset++;
                written += 2;
            }

            if (written < count) buffer.AsSpan(offset + written, count - written).Clear();

            return count;
        }
    }

    /// <summary>RTS or DTR keying through a serial control line.</summary>
    private sealed class SerialPtt : IPttControl, IDisposable
    {
        private readonly SerialPort _port;
        private readonly bool _rts;

        public SerialPtt(string portName, bool rts)
        {
            _rts = rts;

            _port = new SerialPort(portName)
            {
                Handshake = Handshake.None,
                DtrEnable = false,
                RtsEnable = false,
            };

            _port.Open();
        }

        public void Key() => Set(true);

        public void Unkey() => Set(false);

        private void Set(bool keyed)
        {
            if (_rts) _port.RtsEnable = keyed;
            else _port.DtrEnable = keyed;
        }

        public void Dispose()
        {
            try
            {
                Set(false);
                _port.Close();
            }
            catch (Exception)
            {
                // The port may already be gone; unkeying was best effort.
            }

            _port.Dispose();
        }
    }
}
