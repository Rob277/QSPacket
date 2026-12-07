using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace QSPacket.Services;

public class QspacketConfigParser
{
    public Models.QspacketConfig Parse(string filePath)
    {
        var config = new Models.QspacketConfig();
        if (!File.Exists(filePath))
        {
            config.Warnings.Add($"Config file not found: {filePath}");
            return config;
        }

        var lines = File.ReadAllLines(filePath);
        string currentSection = "";
        bool inBlockComment = false;

        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line)) continue;

            if (inBlockComment)
            {
                if (line.Contains("*/"))
                {
                    inBlockComment = false;
                    line = line.Substring(line.IndexOf("*/") + 2).Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                }
                else continue;
            }
            if (line.StartsWith("/*"))
            {
                if (line.Contains("*/"))
                {
                    line = line.Substring(line.IndexOf("*/") + 2).Trim();
                    if (string.IsNullOrEmpty(line)) continue;
                }
                else
                {
                    inBlockComment = true;
                    continue;
                }
            }

            var semicolonIndex = line.IndexOf(';');
            if (semicolonIndex >= 0)
            {
                line = line.Substring(0, semicolonIndex).Trim();
                if (string.IsNullOrEmpty(line)) continue;
            }

            if (line == "PORT")
            {
                currentSection = "PORT";
                config.Ports.Add(new Models.PortConfig());
                continue;
            }
            if (line == "ENDPORT")
            {
                currentSection = "";
                continue;
            }
            if (line.StartsWith("APPLICATION"))
            {
                currentSection = "APPLICATION";
                var rest = line.Substring("APPLICATION".Length).Trim();
                var parts = rest.Split(',', StringSplitOptions.RemoveEmptyEntries);
                var app = new Models.ApplicationConfig();
                if (parts.Length >= 1 && int.TryParse(parts[0].Trim(), out int applNum))
                {
                    app.ApplNum = applNum;
                }
                else
                {
                    config.Warnings.Add($"Invalid APPLICATION number: {rest}");
                }
                if (parts.Length > 1) app.Callsign = parts[1].Trim();
                if (parts.Length > 2) app.Alias = parts[2].Trim();
                config.Applications.Add(app);
                currentSection = "";
                continue;
            }

            var equalsIndex = line.IndexOf('=');
            if (equalsIndex > 0)
            {
                var key = line.Substring(0, equalsIndex).Trim();
                var value = line.Substring(equalsIndex + 1).Trim();

                if (currentSection == "PORT" && config.Ports.Count > 0)
                {
                    var port = config.Ports.Last();
                    if (!TrySetPortValue(port, key, value))
                    {
                        port.UnmappedDirectives.Add($"{key}={value}");
                    }
                }
                else
                {
                    switch (key.ToUpper())
                    {
                        case "NODECALL": config.NodeCall = value; break;
                        case "NODEALIAS": config.NodeAlias = value; break;
                        case "LOCATOR": config.Locator = value; break;
                        case "MAPCOMMENT": config.MapComment = value; break;
                        case "APRSISGATE": config.AprsIsGateEnabled = value == "1" || value.ToLower() == "true"; break;
                        case "INTERNETGATEWAY": config.InternetGatewayEnabled = value == "1" || value.ToLower() == "true"; break;
                        case "WINLINKRMS": config.WinlinkRmsEnabled = value == "1" || value.ToLower() == "true"; break;
                        case "DXCLUSTER": config.DxClusterEnabled = value == "1" || value.ToLower() == "true"; break;
                        case "NODEMAP": config.NodeMapEnabled = value == "1" || value.ToLower() == "true"; break;
                        case "SNMP": config.SnmpEnabled = value == "1" || value.ToLower() == "true"; break;
                        case "AXIPUDP": config.AxipUdpEnabled = value == "1" || value.ToLower() == "true"; break;
                        default:
                            config.GlobalSettings[key] = value;
                            break;
                    }
                }
            }
            else
            {
                config.UnmappedDirectives.Add(line);
            }
        }
        return config;
    }

    public string Serialize(Models.QspacketConfig config)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; QSPacket configuration");
        sb.AppendLine($"NODECALL={config.NodeCall}");
        sb.AppendLine($"NODEALIAS={config.NodeAlias}");
        sb.AppendLine($"LOCATOR={config.Locator}");
        sb.AppendLine($"MAPCOMMENT={config.MapComment}");
        sb.AppendLine($"APRSISGATE={config.AprsIsGateEnabled}");
        sb.AppendLine($"INTERNETGATEWAY={config.InternetGatewayEnabled}");
        sb.AppendLine($"WINLINKRMS={config.WinlinkRmsEnabled}");
        sb.AppendLine($"DXCLUSTER={config.DxClusterEnabled}");
        sb.AppendLine($"NODEMAP={config.NodeMapEnabled}");
        sb.AppendLine($"SNMP={config.SnmpEnabled}");
        sb.AppendLine($"AXIPUDP={config.AxipUdpEnabled}");
        sb.AppendLine();

        foreach (var port in config.Ports)
        {
            sb.AppendLine("PORT");
            sb.AppendLine($"PORTNUM={port.PortNum}");
            sb.AppendLine($"ID={port.Id}");
            sb.AppendLine($"TYPE={port.Type}");
            sb.AppendLine($"PROTOCOL={port.Protocol}");
            sb.AppendLine($"COMPORT={port.ComPort}");
            if (port.TcpPort.HasValue) sb.AppendLine($"TCPPORT={port.TcpPort.Value}");
            sb.AppendLine($"QUALITY={port.Quality ?? 0}");
            sb.AppendLine($"MAXFRAME={port.MaxFrame ?? 0}");
            sb.AppendLine($"TXDELAY={port.TxDelay ?? 0}");
            sb.AppendLine($"SLOTTIME={port.SlotTime ?? 0}");
            sb.AppendLine($"PERSIST={port.Persist ?? 0}");
            sb.AppendLine("ENDPORT");
            sb.AppendLine();
        }

        foreach (var app in config.Applications)
        {
            sb.AppendLine($"APPLICATION {app.ApplNum},{app.Callsign},{app.Alias}");
        }

        return sb.ToString();
    }

    private bool TrySetPortValue(Models.PortConfig port, string key, string value)
    {
        switch (key.ToUpper())
        {
            case "PORTNUM":
                if (int.TryParse(value, out int pn)) { port.PortNum = pn; return true; }
                port.Warnings.Add($"Invalid PORTNUM: {value}");
                return false;
            case "ID": port.Id = value; return true;
            case "TYPE": port.Type = value; return true;
            case "PROTOCOL": port.Protocol = value; return true;
            case "COMPORT": port.ComPort = value; return true;
            case "IPADDR": port.IpAddr = value; return true;
            case "TCPPORT":
                if (int.TryParse(value, out int tcp)) { port.TcpPort = tcp; return true; }
                port.Warnings.Add($"Invalid TCPPORT: {value}");
                return false;
            case "UDPPORT":
                if (int.TryParse(value, out int udp)) { port.UdpPort = udp; return true; }
                port.Warnings.Add($"Invalid UDPPORT: {value}");
                return false;
            case "QUALITY":
                if (int.TryParse(value, out int qual)) { port.Quality = qual; return true; }
                port.Warnings.Add($"Invalid QUALITY: {value}");
                return false;
            case "MAXFRAME":
                if (int.TryParse(value, out int maxf)) { port.MaxFrame = maxf; return true; }
                port.Warnings.Add($"Invalid MAXFRAME: {value}");
                return false;
            case "TXDELAY":
                if (int.TryParse(value, out int txd)) { port.TxDelay = txd; return true; }
                port.Warnings.Add($"Invalid TXDELAY: {value}");
                return false;
            case "SLOTTIME":
                if (int.TryParse(value, out int slot)) { port.SlotTime = slot; return true; }
                port.Warnings.Add($"Invalid SLOTTIME: {value}");
                return false;
            case "PERSIST":
                if (int.TryParse(value, out int pers)) { port.Persist = pers; return true; }
                port.Warnings.Add($"Invalid PERSIST: {value}");
                return false;
            case "DRIVER": port.Driver = value; return true;
            default: return false;
        }
    }

    private string currentSection = "";
}
