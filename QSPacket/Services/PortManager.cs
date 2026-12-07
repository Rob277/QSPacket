using System;
using System.Collections.Generic;
using System.IO.Ports;
using System.Threading.Tasks;
using QSPacket.Models;

namespace QSPacket.Services;

public class PortManager
{
    public List<PortConnection> ActivePorts { get; } = new();
    
    public async Task<bool> OpenPortAsync(PortConfig config)
    {
        try
        {
            var connection = new PortConnection
            {
                Config = config,
                SerialPort = new SerialPort
                {
                    PortName = config.ComPort,
                    BaudRate = int.TryParse(config.BaudRate, out int br) ? br : 9600,
                    DataBits = 8,
                    Parity = Parity.None,
                    StopBits = StopBits.One,
                    ReadTimeout = 1000,
                    WriteTimeout = 1000
                }
            };
            
            if (config.Protocol == "KISS" && config.Type == "ASYNC")
            {
                connection.SerialPort.Open();
                // Send KISS init parameters
                await SendKissParamsAsync(connection.SerialPort, config);
            }
            
            ActivePorts.Add(connection);
            return true;
        }
        catch (Exception)
        {
            // Log error
            return false;
        }
    }
    
    private async Task SendKissParamsAsync(SerialPort port, PortConfig config)
    {
        // KISS command format: [FEND][CMD][DATA...][FEND]
        // TXDELAY
        if (config.TxDelay.HasValue)
        {
            var cmd = new byte[] { 0xC0, 0x01, (byte)(config.TxDelay.Value & 0xFF), 0xC0 };
            port.Write(cmd, 0, cmd.Length);
            await Task.Delay(10);
        }
        
        // SLOTTIME
        if (config.SlotTime.HasValue)
        {
            var cmd = new byte[] { 0xC0, 0x02, (byte)(config.SlotTime.Value & 0xFF), 0xC0 };
            port.Write(cmd, 0, cmd.Length);
            await Task.Delay(10);
        }
        
        // PERSIST
        if (config.Persist.HasValue)
        {
            var cmd = new byte[] { 0xC0, 0x03, (byte)(config.Persist.Value & 0xFF), 0xC0 };
            port.Write(cmd, 0, cmd.Length);
            await Task.Delay(10);
        }
        
        // MAXFRAME
        if (config.MaxFrame.HasValue)
        {
            var cmd = new byte[] { 0xC0, 0x04, (byte)(config.MaxFrame.Value & 0xFF), 0xC0 };
            port.Write(cmd, 0, cmd.Length);
            await Task.Delay(10);
        }
        
        // Return to KISS mode
        var kissOn = new byte[] { 0xC0, 0x00, 0xC0 };
        port.Write(kissOn, 0, kissOn.Length);
    }
    
    public void CloseAll()
    {
        foreach (var conn in ActivePorts)
        {
            try { conn.SerialPort?.Close(); } catch { }
        }
        ActivePorts.Clear();
    }
}

public class PortConnection
{
    public Models.PortConfig Config { get; set; } = new();
    public SerialPort SerialPort { get; set; } = new();
    public DateTime OpenedAt { get; set; } = DateTime.UtcNow;
    public long FramesTx { get; set; }
    public long FramesRx { get; set; }
}
