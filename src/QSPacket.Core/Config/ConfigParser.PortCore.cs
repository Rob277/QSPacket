using System;
using System.Collections.Generic;
using System.Globalization;

namespace QSPacket.Core.Config;

/// <summary>
/// Ports and links inside a PORT block: the transport, the timers and the soundcard settings.
/// <para>
/// This is a move, not a change: the entries are the same text as before, so
/// every diagnostic and its wording, and every warning and default, is
/// unchanged. It lives here so the file that reads a directive is the file
/// that names it.
/// </para>
/// </summary>
public sealed partial class ConfigParser
{
    private static Dictionary<string, Action<PortConfig, string, int>> PortCoreHandlers() =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["PORTNUM"] = (p, v, line) =>
            {
                if (int.TryParse(v, out int n)) p.PortNum = n;
                else p.Diagnostics.Add(new ConfigDiagnostic(
                    DiagnosticSeverity.Error, $"Invalid PORTNUM: {v}", line, v));
            },
            ["ID"] = (p, v, _) => p.Id = v,
            ["TYPE"] = (p, v, _) => p.Type = v.ToUpperInvariant(),
            ["PROTOCOL"] = (p, v, _) => p.Protocol = v.ToUpperInvariant(),
            ["COMPORT"] = (p, v, _) => p.ComPort = v,
            ["IPADDR"] = (p, v, _) => p.IpAddr = v,
            // BPQ spells this SPEED; some configs use BAUDRATE. Accept both.
            ["SPEED"] = (p, v, line) => SetInt(v, line, n => p.BaudRate = n, p, "SPEED"),
            ["BAUDRATE"] = (p, v, line) => SetInt(v, line, n => p.BaudRate = n, p, "BAUDRATE"),
            ["TCPPORT"] = (p, v, line) => SetInt(v, line, n => p.TcpPort = n, p, "TCPPORT"),
            ["UDPPORT"] = (p, v, line) => SetInt(v, line, n => p.UdpPort = n, p, "UDPPORT"),
            ["QUALITY"] = (p, v, line) => SetInt(v, line, n => p.Quality = n, p, "QUALITY"),
            ["MAXFRAME"] = (p, v, line) => SetInt(v, line, n => p.MaxFrame = n, p, "MAXFRAME"),
            ["TXDELAY"] = (p, v, line) => SetInt(v, line, n => p.TxDelay = n, p, "TXDELAY"),
            ["SLOTTIME"] = (p, v, line) => SetInt(v, line, n => p.SlotTime = n, p, "SLOTTIME"),
            ["PERSIST"] = (p, v, line) => SetInt(v, line, n => p.Persist = n, p, "PERSIST"),
            ["TXTAIL"] = (p, v, line) => SetInt(v, line, n => p.TxTail = n, p, "TXTAIL"),
            ["FULLDUP"] = (p, v, _) => p.FullDuplex = ParseBool(v),
            ["FX25TX"] = (p, v, line) => SetInt(v, line, n => p.Fx25Tx = n, p, "FX25TX"),
            ["IL2PTX"] = (p, v, line) => SetInt(v, line, n => p.Il2pTx = n, p, "IL2PTX"),
            // Soundcard port settings. Without these the editor's choices never
            // survived a save, so the generated Dire Wolf file could never carry
            // the device, PTT or FX.25 the sysop had set.
            ["AUDIODEVICE"] = (p, v, _) => p.AudioDevice = v,
            ["MODEMSPEED"] = (p, v, line) => SetInt(v, line, n => p.ModemSpeed = n, p, "MODEMSPEED"),
            // VARA channels: a point-to-point HF link run by Mercury or Data2G.
            // A typo here starts the wrong modem, or none, so it is an error.
            ["VARAPROGRAM"] = (p, v, line) =>
            {
                string program = v.Trim().ToUpperInvariant();

                if (program is "MERCURY" or "DATA2G") p.VaraProgram = program;
                else
                    p.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Error,
                        $"Invalid VARAPROGRAM: {v}. Use MERCURY or DATA2G.", line, v));
            },
            ["VARADATAPORT"] = (p, v, line) =>
            {
                if (int.TryParse(v, out int port) && port is > 0 and <= 65535)
                    p.VaraDataPort = port;
                else
                    p.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Error,
                        $"Invalid VARADATAPORT: {v}. Use the modem's data socket, usually " +
                        "one above its control socket.", line, v));
            },
            ["VARAROLE"] = (p, v, line) =>
            {
                string role = v.Trim().ToUpperInvariant();

                if (role is "ACTIVE" or "STANDBY") p.VaraRole = role;
                else
                    p.Diagnostics.Add(new ConfigDiagnostic(
                        DiagnosticSeverity.Error,
                        $"Invalid VARAROLE: {v}. Use ACTIVE or STANDBY.", line, v));
            },
            ["PTTMETHOD"] = (p, v, _) => p.PttMethod = v.ToUpperInvariant(),
            ["PTTGPIO"] = (p, v, line) => SetInt(v, line, n => p.PttGpioPin = n, p, "PTTGPIO"),
            ["PTTPORT"] = (p, v, _) => p.PttPort = v,
        };
}
