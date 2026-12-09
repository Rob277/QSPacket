using M0LTE.Radio.Audio;
using QSPacket.Core.Node;
using QSPacket.Core.Rms;

namespace QSPacket.App.Audio;

/// <summary>
/// The internal modem together with the soundcard and keying line it owns.
/// <para>
/// The gateway only needs the two loopback ports; the devices live and die with
/// this object so stopping the HF gateway releases the soundcard and unkeys the
/// transmitter instead of leaving them to the process exit.
/// </para>
/// </summary>
internal sealed class ArdopSoundcardStation : ISoundcardModem
{
    private readonly EmbeddedArdopModem _modem;
    private readonly List<IDisposable> _devices;

    private ArdopSoundcardStation(EmbeddedArdopModem modem, List<IDisposable> devices)
    {
        _modem = modem;
        _devices = devices;
    }

    public int CommandPort => _modem.CommandPort;

    public int DataPort => _modem.DataPort;

    public static ArdopSoundcardStation Start(
        string description,
        string gridSquare,
        string captureDevice,
        string playbackDevice,
        string pttMethod,
        string pttPort)
    {
        IAudioInput input = ArdopAudio.OpenInput(captureDevice);
        IAudioOutput output;

        try
        {
            output = ArdopAudio.OpenOutput(playbackDevice);
        }
        catch
        {
            (input as IDisposable)?.Dispose();
            throw;
        }

        IPttControl ptt;

        try
        {
            ptt = ArdopAudio.OpenPtt(pttMethod, pttPort);
        }
        catch
        {
            (input as IDisposable)?.Dispose();
            (output as IDisposable)?.Dispose();
            throw;
        }

        var devices = new List<IDisposable>();

        if (input is IDisposable disposableInput) devices.Add(disposableInput);
        if (output is IDisposable disposableOutput) devices.Add(disposableOutput);
        if (ptt is IDisposable disposablePtt) devices.Add(disposablePtt);

        try
        {
            EmbeddedArdopModem modem = EmbeddedArdopModem.Start(
                input, output, ptt, description, gridSquare);

            return new ArdopSoundcardStation(modem, devices);
        }
        catch
        {
            foreach (IDisposable device in devices) device.Dispose();
            throw;
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _modem.DisposeAsync().ConfigureAwait(false);

        foreach (IDisposable device in _devices) device.Dispose();
    }
}
