using System;
using System.Collections.Generic;

namespace QSPacket.Services;

public class Ax25Frame
{
    public byte[] DestinationCall { get; set; } = new byte[7];
    public byte[] SourceCall { get; set; } = new byte[7];
    public byte[] Digipeaters { get; set; } = Array.Empty<byte>(); // Up to 8 digipeaters * 7 bytes
    public byte Control { get; set; }
    public byte Pid { get; set; }
    public byte[] Info { get; set; } = Array.Empty<byte>();
    public ushort Fcs { get; set; }
    
    public static Ax25Frame FromBytes(byte[] data)
    {
        // TODO: Implement AX.25 frame parsing
        return new Ax25Frame();
    }
    
    public byte[] ToBytes()
    {
        // TODO: Implement AX.25 frame encoding
        return Array.Empty<byte>();
    }
    
    public static byte[] EncodeCallsign(string callsign)
    {
        // AX.25 callsign encoding: 6 chars + SSID shifted left 1
        var parts = callsign.Split('-');
        var call = parts[0].PadRight(6).ToUpper();
        var ssid = parts.Length > 1 ? int.Parse(parts[1]) : 0;
        
        var result = new byte[7];
        for (int i = 0; i < 6; i++)
        {
            result[i] = (byte)(call[i] << 1);
        }
        result[6] = (byte)((ssid << 1) | 0x60 | 0x01); // SSID + extension bit + reserved
        return result;
    }
    
    public static string DecodeCallsign(byte[] data)
    {
        if (data.Length < 7) return "";
        var call = "";
        for (int i = 0; i < 6; i++)
        {
            call += (char)(data[i] >> 1);
        }
        var ssid = (data[6] >> 1) & 0x0F;
        if (ssid > 0)
            call += $"-{ssid}";
        return call.Trim();
    }
}
