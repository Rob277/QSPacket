using System.IO.Ports;

namespace QSPacket.Core.Ports;

/// <summary>
/// Keys a transmitter through a serial handshake line, for the Setup window's
/// PTT test.
/// <para>
/// Only RTS and DTR can be driven this way. VOX keys on audio and CM108 or GPIO
/// are driven by Dire Wolf itself, so those methods can only be checked by
/// starting the modem, which is what the port test does.
/// </para>
/// <para>
/// The line is released in a <c>finally</c>, including when the wait is
/// cancelled: a transmitter left keyed is worse than a failed test.
/// </para>
/// </summary>
public static class PttLine
{
    /// <summary>True when a method can be keyed from here.</summary>
    public static bool IsTestable(string method) => method is "RTS" or "DTR";

    /// <summary>
    /// Raises the named line on <paramref name="portName"/>, holds it for
    /// <paramref name="hold"/>, then drops it. Throws when the port cannot be
    /// opened, so the caller can show why.
    /// </summary>
    public static async Task KeyAsync(
        string portName,
        string method,
        TimeSpan hold,
        CancellationToken cancellationToken = default)
    {
        if (!IsTestable(method))
            throw new ArgumentException($"PTT method '{method}' cannot be keyed from here.", nameof(method));

        using var line = new SerialPort(portName, 9600) { Handshake = Handshake.None };

        line.Open();

        try
        {
            if (method == "RTS") line.RtsEnable = true;
            else line.DtrEnable = true;

            await Task.Delay(hold, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // The port may already be gone if the cable was pulled; that must
            // not hide the reason the test failed.
            try
            {
                line.RtsEnable = false;
                line.DtrEnable = false;
            }
            catch (IOException)
            {
            }
            catch (InvalidOperationException)
            {
            }
        }
    }
}
