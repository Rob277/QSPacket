using System.Net;
using M0LTE.Ardop.Host;
using M0LTE.Radio.Audio;

namespace QSPacket.Core.Rms;

/// <summary>
/// An ARDOP modem inside this process, instead of a separate ardopcf.
/// <para>
/// The managed TNC in <c>M0LTE.Ardop</c> speaks the same TCP host interface as
/// ardopcf, so the gateway does not know the difference: this starts the TNC's
/// host server on loopback and disappears behind <see cref="CommandPort"/> and
/// <see cref="DataPort"/>. The radio side is supplied as three seams - capture,
/// playback and PTT - which is also what makes it testable without hardware.
/// </para>
/// <para>
/// ARDOP's waveform is native to 12 kHz, so both audio seams must be 12 kHz.
/// Resampling belongs in the audio device implementation, not here.
/// </para>
/// </summary>
public sealed class EmbeddedArdopModem : IAsyncDisposable
{
    /// <summary>ARDOP's native sample rate; the modem works in these samples.</summary>
    public const int SampleRate = 12_000;

    private readonly ArdopHostServer _server;

    private EmbeddedArdopModem(ArdopHostServer server, string description)
    {
        _server = server;
        Description = description;
    }

    /// <summary>The loopback port the host interface is listening on.</summary>
    public int CommandPort => _server.LocalCommandPort;

    /// <summary>The session-data socket, opened automatically beside the command one.</summary>
    public int DataPort => _server.LocalDataPort;

    public string Description { get; }

    /// <summary>The managed TNC, for channel lookouts and diagnostics.</summary>
    public ArdopHostTnc Tnc => _server.Tnc;

    /// <summary>
    /// Starts the modem and its host interface. The ports are free loopback
    /// ports by default; pass <paramref name="commandPort"/> to fix them.
    /// </summary>
    public static EmbeddedArdopModem Start(
        IAudioInput input,
        IAudioOutput output,
        IPttControl ptt,
        string description,
        string gridSquare = "",
        int commandPort = 0)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(ptt);

        if (input.SampleRate != SampleRate)
            throw new ArgumentException(
                $"ARDOP capture must be {SampleRate} Hz, not {input.SampleRate} Hz. " +
                "Resample in the audio device implementation.",
                nameof(input));

        if (output.SampleRate != SampleRate)
            throw new ArgumentException(
                $"ARDOP playback must be {SampleRate} Hz, not {output.SampleRate} Hz. " +
                "Resample in the audio device implementation.",
                nameof(output));

        ArdopHostServer server = ArdopHostServer.ForAudio(
            input, output, ptt, commandPort, IPAddress.Loopback);

        if (gridSquare.Length > 0) server.Tnc.Config.GridSquare = gridSquare;
        server.Tnc.Config.ArqTimeoutSeconds = 120;

        server.Start();

        return new EmbeddedArdopModem(
            server, description.Length > 0 ? description : "embedded ARDOP modem");
    }

    public async ValueTask DisposeAsync()
    {
        await _server.DisposeAsync().ConfigureAwait(false);
    }
}
