using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace QSPacket.Services;

public class AccessControlService
{
    private readonly Dictionary<string, LicenseClass> _callSignCache = new();
    private readonly string _cacheFile = "callsign_cache.json";
    
    public enum LicenseClass
    {
        Unknown = 0,
        Novice = 1,
        Technician = 2,
        General = 3,
        Advanced = 4,
        Extra = 5
    }
    
    // HF bands require General or higher (US)
    public static readonly HashSet<string> HfBands = new(StringComparer.OrdinalIgnoreCase)
    {
        "160M", "80M", "60M", "40M", "30M", "20M", "17M", "15M", "12M", "10M"
    };
    
    // VHF/UHF bands - Technician and up
    public static readonly HashSet<string> VhfUhfBands = new(StringComparer.OrdinalIgnoreCase)
    {
        "6M", "2M", "1.25M", "70CM", "33CM", "23CM"
    };
    
    public LicenseClass GetLicenseClass(string callsign)
    {
        if (_callSignCache.TryGetValue(callsign.ToUpper(), out var cached))
            return cached;
        
        // TODO: Look up from FCC database or QRZ
        // For now, return Unknown
        return LicenseClass.Unknown;
    }
    
    public bool CanAccessPort(string callsign, Models.PortConfig port)
    {
        var license = GetLicenseClass(callsign);
        
        // If unknown, allow (will be prompted)
        if (license == LicenseClass.Unknown)
            return true;
            
        // Check if port is HF or VHF/UHF based on frequency
        var isHf = IsHfPort(port);
        var isVhf = IsVhfPort(port);
        
        if (isHf)
        {
            // HF requires General or higher
            return license >= LicenseClass.General;
        }
        else if (isVhf)
        {
            // VHF/UHF requires Technician or higher
            return license >= LicenseClass.Technician;
        }
        
        return true; // Default allow
    }
    
    private bool IsHfPort(Models.PortConfig port)
    {
        // Check frequency if available, or protocol
        if (port.Protocol == "PACTOR" || port.Protocol == "WINMOR" || port.Protocol == "ARDOP" || port.Protocol == "VARA")
            return true;
        return false;
    }
    
    private bool IsVhfPort(Models.PortConfig port)
    {
        if (port.Protocol == "KISS" && (port.ComPort.Contains("VHF") || port.Id.Contains("VHF")))
            return true;
        return false;
    }
    
    public string GetAccessDeniedReason(string callsign, Models.PortConfig port)
    {
        var license = GetLicenseClass(callsign);
        var isHf = IsHfPort(port);
        
        if (isHf && license < LicenseClass.General)
        {
            return $"Access denied: {callsign} requires General class or higher for HF ports. Current: {license}";
        }
        
        return "Access denied: Insufficient license class for this port.";
    }
}
